using AppImageManage.Core.Models;
using AppImageManage.Core.Update;

namespace AppImageManage.Core.Services;

public sealed record BatchUpdateItem(AppImageElement Element, UpdateManager Manager);

/// <summary>
/// Concurrent download + serialized install orchestrator used by the "Update all" UI and CLI.
/// Downloads run up to N in parallel (configurable), installs are serialized because they mutate
/// the shared config file and desktop database.
/// </summary>
public sealed class BatchUpdateRunner
{
    private readonly CoreContext _ctx;
    private readonly Provider.AppImageProvider _provider;
    private readonly SemaphoreSlim _installLock = new(1, 1);
    private readonly List<UpdateManager> _managers = new();

    public BatchUpdateRunner(CoreContext ctx, Provider.AppImageProvider provider)
    {
        _ctx = ctx;
        _provider = provider;
    }

    public async Task RunAsync(
        IReadOnlyList<BatchUpdateItem> items,
        int concurrency,
        Action<UpdateItemProgress>? onUpdate,
        Func<AppImageElement, CancellationToken, Task<bool>>? confirmNotRunning,
        CancellationToken ct)
    {
        if (items.Count == 0) return;
        concurrency = Math.Clamp(concurrency, 1, 16);
        using var gate = new SemaphoreSlim(concurrency, concurrency);
        var states = new UpdateItemProgress[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            states[i] = new UpdateItemProgress
            {
                Element = items[i].Element,
                State = UpdateItemState.Queued,
            };
        }

        var tasks = new List<Task>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var i = index;
            tasks.Add(Task.Run(async () =>
            {
                var item = items[i];
                var state = states[i];
                var entered = false;
                try
                {
                    await gate.WaitAsync(ct);
                    entered = true;
                    if (ct.IsCancellationRequested)
                    {
                        state.State = UpdateItemState.Cancelled;
                        onUpdate?.Invoke(state);
                        return;
                    }

                    if (_provider.IsAppRunning(item.Element))
                    {
                        state.ErrorMessage = "应用正在运行，请关闭后重试";
                        state.State = UpdateItemState.Failed;
                        lock (state) onUpdate?.Invoke(state);
                        return;
                    }

                    lock (_managers) _managers.Add(item.Manager);
                    state.State = UpdateItemState.Downloading;
                    onUpdate?.Invoke(state);

                    var progress = new Action<DownloadProgress>(p =>
                    {
                        state.BytesReceived = p.BytesReceived;
                        state.TotalBytes = p.TotalBytes;
                        state.BytesPerSecond = p.BytesPerSecond;
                        state.Fraction = p.TotalBytes > 0 ? p.Fraction : state.Fraction;
                        lock (state) onUpdate?.Invoke(state);
                    });

                    var downloaded = await item.Manager.DownloadAsync(progress, ct);

                    state.Fraction = 1;
                    state.BytesPerSecond = 0;
                    if (_provider.IsAppRunning(item.Element))
                    {
                        if (confirmNotRunning is null)
                        {
                            item.Manager.Cleanup();
                            state.ErrorMessage = "应用正在运行，请关闭后重试";
                            state.State = UpdateItemState.Failed;
                            lock (state) onUpdate?.Invoke(state);
                            return;
                        }

                        state.State = UpdateItemState.WaitingForUser;
                        lock (state) onUpdate?.Invoke(state);
                        bool proceed = false;
                        try
                        {
                            proceed = await confirmNotRunning(item.Element, ct);
                        }
                        catch (OperationCanceledException)
                        {
                            proceed = false;
                        }

                        if (ct.IsCancellationRequested)
                        {
                            item.Manager.Cleanup();
                            state.State = UpdateItemState.Cancelled;
                            lock (state) onUpdate?.Invoke(state);
                            return;
                        }
                        if (!proceed)
                        {
                            item.Manager.Cleanup();
                            state.State = UpdateItemState.Cancelled;
                            lock (state) onUpdate?.Invoke(state);
                            return;
                        }
                        if (_provider.IsAppRunning(item.Element))
                        {
                            item.Manager.Cleanup();
                            state.ErrorMessage = "应用仍在运行，更新未安装";
                            state.State = UpdateItemState.Failed;
                            lock (state) onUpdate?.Invoke(state);
                            return;
                        }
                    }

                    state.State = UpdateItemState.Installing;
                    lock (state) onUpdate?.Invoke(state);

                    await _installLock.WaitAsync(ct);
                    try
                    {
                        var result = _provider.InstallDownloadedUpdate(item.Element, downloaded.FilePath);
                        item.Manager.Cleanup();
                        state.Result = result;
                        state.State = UpdateItemState.Done;
                        lock (state) onUpdate?.Invoke(state);
                    }
                    finally
                    {
                        _installLock.Release();
                    }
                }
                catch (DownloadInterruptedException)
                {
                    item.Manager.Cleanup();
                    state.State = UpdateItemState.Cancelled;
                    lock (state) onUpdate?.Invoke(state);
                }
                catch (OperationCanceledException)
                {
                    item.Manager.Cleanup();
                    state.State = UpdateItemState.Cancelled;
                    lock (state) onUpdate?.Invoke(state);
                }
                catch (Exception ex)
                {
                    item.Manager.Cleanup();
                    state.ErrorMessage = ex is InternalError ie ? ie.UserMessage : ex.Message;
                    state.State = UpdateItemState.Failed;
                    lock (state) onUpdate?.Invoke(state);
                }
                finally
                {
                    if (entered) gate.Release();
                }
            }, CancellationToken.None));
        }

        await Task.WhenAll(tasks);
    }

    public void CancelAll()
    {
        List<UpdateManager> snapshot;
        lock (_managers) snapshot = _managers.ToList();
        foreach (var manager in snapshot)
        {
            try { manager.CancelDownload(); } catch { /* ignore */ }
        }
    }
}

public static class UpdateCheckerService
{
    public static async Task<List<UpdateCheckResult>> CheckUpdatesAsync(
        CoreContext ctx,
        IReadOnlyList<AppImageElement> elements,
        Action<UpdateCheckResult>? onResult,
        int concurrency = 4,
        CancellationToken ct = default)
    {
        concurrency = Math.Clamp(concurrency, 1, 16);
        using var gate = new SemaphoreSlim(concurrency, concurrency);
        var results = new List<UpdateCheckResult>();
        var lockObj = new object();
        var tasks = new List<Task>();

        foreach (var el in elements)
        {
            tasks.Add(Task.Run(async () =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    if (ct.IsCancellationRequested) return;
                    var manager = UpdateManagerChecker.CheckUrlForApp(ctx, el);
                    if (manager is null) return;

                    UpdateCheckResult result;
                    try
                    {
                        var available = await manager.IsUpdateAvailableAsync(ct);
                        result = new UpdateCheckResult(el, available, null);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        Log.Error($"Update check failed for {el.Name}", ex);
                        result = new UpdateCheckResult(el, null, ex.Message);
                    }
                    lock (lockObj)
                    {
                        results.Add(result);
                        onResult?.Invoke(result);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }, CancellationToken.None));
        }

        await Task.WhenAll(tasks);
        return results;
    }
}
