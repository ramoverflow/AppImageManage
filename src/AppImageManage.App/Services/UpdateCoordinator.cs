using Avalonia.Threading;
using AppImageManage.Core;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;

namespace AppImageManage.App.Services;

public enum CheckPhase
{
    Idle,
    Checking,
    Completed,
    Offline,
    Failed,
}

/// <summary>
/// One running or finished update batch. Owned by <see cref="UpdateCoordinator"/> so that page
/// navigation never cancels or forgets an update task.
/// </summary>
public sealed class ActiveBatch
{
    public Guid Id { get; } = Guid.NewGuid();
    public IReadOnlyList<AppImageElement> Elements { get; init; } = Array.Empty<AppImageElement>();
    public List<UpdateItemProgress> ProgressItems { get; init; } = new();
    public ProxyConfig Proxy { get; init; } = new("system", "");
    public int Concurrency { get; init; } = 1;
    public AppSettings SettingsSnapshot { get; init; } = new();
    public CoreContext Context { get; init; } = null!;
    public BatchUpdateRunner Runner { get; init; } = null!;
    public CancellationTokenSource Cts { get; init; } = new();
    public bool IsRunning { get; set; }
    public bool IsFinished { get; set; }
    public string? Error { get; set; }

    public UpdateItemProgress? FindProgress(AppImageElement element) =>
        ProgressItems.FirstOrDefault(p => ReferenceEquals(p.Element, element));
}

/// <summary>
/// Application-level coordinator for update checks and update batches. It survives page switches:
/// navigation only changes the visible view, while check results and running downloads continue here.
/// </summary>
public sealed class UpdateCoordinator
{
    private readonly CoreContext _ctx;
    private readonly object _checkLock = new();
    private readonly Dictionary<string, bool> _results = new();
    private CancellationTokenSource? _checkCts;
    private ActiveBatch? _activeBatch;

    public UpdateCoordinator(CoreContext context)
    {
        _ctx = context;
    }

    public ActiveBatch? ActiveBatch => _activeBatch;

    // ------------------------------------------------------------------
    // Check state
    // ------------------------------------------------------------------

    public bool IsChecking { get; private set; }
    public CheckPhase CheckPhase { get; private set; } = CheckPhase.Idle;
    public string? CheckError { get; private set; }

    public int AvailableCount
    {
        get
        {
            lock (_checkLock) return _results.Count;
        }
    }

    public bool HasUpdates => AvailableCount > 0;

    public string CheckButtonText => CheckPhase switch
    {
        CheckPhase.Checking => "正在检查更新...",
        CheckPhase.Offline => "无网络连接",
        CheckPhase.Completed when AvailableCount > 0 => $"发现 {AvailableCount} 个更新",
        CheckPhase.Completed => "未发现更新",
        CheckPhase.Failed => "检查更新",
        _ => "检查更新",
    };

    public event Action? CheckStateChanged;

    /// <summary>Stable identity for a check result (path, desktop path, file metadata and update source config).</summary>
    public string Fingerprint(AppImageElement el)
    {
        string configSig = "";
        try
        {
            var config = _ctx.Config.GetAppUpdateConfig(el.FilePath);
            configSig = string.Join(';', config
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Select(kv => $"{kv.Key.ToLowerInvariant()}={kv.Value}"));
        }
        catch
        {
            // ignore config read failure, metadata still identifies the app
        }

        long size = 0;
        long ticks = 0;
        try
        {
            var info = new FileInfo(el.FilePath);
            if (info.Exists)
            {
                size = info.Length;
                ticks = info.LastWriteTimeUtc.Ticks;
            }
        }
        catch
        {
            // ignore
        }

        return $"{el.FilePath}|{el.DesktopFilePath}|{size}|{ticks}|{configSig}";
    }

    public bool IsUpdateAvailable(AppImageElement el)
    {
        var fp = Fingerprint(el);
        lock (_checkLock) return _results.TryGetValue(fp, out var available) && available;
    }

    public void StartCheck(IReadOnlyList<AppImageElement> elements)
    {
        if (IsChecking || elements.Count == 0) return;

        _checkCts?.Cancel();
        _checkCts?.Dispose();
        var cts = new CancellationTokenSource();
        _checkCts = cts;

        lock (_checkLock) _results.Clear();
        IsChecking = true;
        CheckPhase = CheckPhase.Checking;
        CheckError = null;
        NotifyCheckChanged();

        var fingerprints = new Dictionary<AppImageElement, string>();
        foreach (var el in elements)
            fingerprints[el] = Fingerprint(el);

        var context = _ctx;
        _ = Task.Run(async () =>
        {
            try
            {
                var online = await HttpNetwork.CheckInternetAsync(context.EffectiveProxy, cts.Token);
                if (!IsCurrentCheck(cts)) return;
                if (!online)
                {
                    OnUi(() =>
                    {
                        if (!IsCurrentCheck(cts)) return;
                        CompleteCheck(cts, CheckPhase.Offline, null);
                    });
                    return;
                }

                await UpdateCheckerService.CheckUpdatesAsync(context, elements, result =>
                {
                    if (result.UpdateAvailable != true || !IsCurrentCheck(cts)) return;
                    if (!fingerprints.TryGetValue(result.Element, out var fp)) return;
                    lock (_checkLock)
                    {
                        if (!_results.ContainsKey(fp))
                            _results[fp] = true;
                    }
                    OnUi(() =>
                    {
                        if (!IsCurrentCheck(cts)) return;
                        NotifyCheckChanged();
                    });
                }, 4, cts.Token);

                OnUi(() =>
                {
                    if (!IsCurrentCheck(cts)) return;
                    CompleteCheck(cts, CheckPhase.Completed, null);
                });
            }
            catch (OperationCanceledException)
            {
                // cancellation is reflected by CancelAll / a new check
            }
            catch (Exception ex)
            {
                Log.Error("Check updates failed", ex);
                OnUi(() =>
                {
                    if (!IsCurrentCheck(cts)) return;
                    CompleteCheck(cts, CheckPhase.Failed, ex.Message);
                });
            }
        }, CancellationToken.None);
    }

    private bool IsCurrentCheck(CancellationTokenSource cts) =>
        ReferenceEquals(_checkCts, cts) && !cts.IsCancellationRequested;

    private void CompleteCheck(CancellationTokenSource cts, CheckPhase phase, string? error)
    {
        if (!ReferenceEquals(_checkCts, cts)) return;
        IsChecking = false;
        CheckPhase = phase;
        CheckError = error;
        _checkCts = null;
        try { cts.Dispose(); } catch { /* ignore */ }
        NotifyCheckChanged();
    }

    private void NotifyCheckChanged()
    {
        if (Dispatcher.UIThread.CheckAccess()) CheckStateChanged?.Invoke();
        else Dispatcher.UIThread.Post(() => CheckStateChanged?.Invoke());
    }

    /// <summary>Removes cached results that no longer belong to any installed app.</summary>
    public void PruneResults(IReadOnlyList<AppImageElement> installedElements)
    {
        var keep = new HashSet<string>(installedElements.Select(Fingerprint), StringComparer.Ordinal);
        lock (_checkLock)
        {
            foreach (var key in _results.Keys.Where(k => !keep.Contains(k)).ToList())
                _results.Remove(key);
        }
    }

    /// <summary>Invalidates cached results for an app whose file or update config changed.</summary>
    public void Invalidate(AppImageElement el)
    {
        if (RemoveResultsForPath(el.FilePath))
            NotifyCheckChanged();
    }

    private bool RemoveResultsForPath(string path)
    {
        var prefix = path + "|";
        lock (_checkLock)
        {
            var keys = _results.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            foreach (var key in keys) _results.Remove(key);
            return keys.Count > 0;
        }
    }

    // ------------------------------------------------------------------
    // Batch state
    // ------------------------------------------------------------------

    public bool IsBatchRunning => _activeBatch is { IsRunning: true };
    public bool HasActiveWork => IsChecking || IsBatchRunning;

    public event Action<ActiveBatch>? BatchStarted;
    public event Action<UpdateItemProgress>? BatchItemProgressChanged;
    public event Action<ActiveBatch>? BatchCompleted;

    /// <summary>Starts updating a single app with the current settings and proxy (used by details page).</summary>
    public bool TryStartSingle(AppImageElement element)
    {
        if (IsBatchRunning) return false;
        return TryStartBatch([element], _ctx.EffectiveProxy, 1);
    }

    /// <summary>
    /// Starts a batch with a frozen settings snapshot and explicit proxy configuration.
    /// Returns false if another batch is already running.
    /// </summary>
    public bool TryStartBatch(IReadOnlyList<AppImageElement> elements, ProxyConfig proxy, int concurrency)
    {
        if (elements.Count == 0 || IsBatchRunning) return false;

        var snapshot = _ctx.Settings.Current.Clone();
        var batchCtx = _ctx.ForkForOperation(proxy, snapshot);
        var progressItems = elements.Select(e => new UpdateItemProgress
        {
            Element = e,
            State = UpdateItemState.Queued,
        }).ToList();

        var runnable = new List<BatchUpdateItem>();
        for (var i = 0; i < elements.Count; i++)
        {
            var manager = UpdateManagerChecker.CheckUrlForApp(batchCtx, elements[i]);
            if (manager is null)
            {
                progressItems[i].State = UpdateItemState.Failed;
                progressItems[i].ErrorMessage = "没有可用的更新管理器配置";
                continue;
            }
            runnable.Add(new BatchUpdateItem(elements[i], manager));
        }

        var cts = new CancellationTokenSource();
        var batch = new ActiveBatch
        {
            Elements = elements.ToList(),
            ProgressItems = progressItems,
            Proxy = proxy,
            Concurrency = Math.Clamp(concurrency, 1, 16),
            SettingsSnapshot = snapshot,
            Context = batchCtx,
            Runner = new BatchUpdateRunner(batchCtx, batchCtx.Provider),
            Cts = cts,
            IsRunning = true,
            IsFinished = false,
        };
        _activeBatch = batch;
        Log.Info($"Update batch started: items={elements.Count}, runnable={runnable.Count}, concurrency={batch.Concurrency}, proxy={proxy.DisplayText}");

        OnUi(() => BatchStarted?.Invoke(batch));
        _ = RunBatchAsync(batch, runnable);
        return true;
    }

    private async Task RunBatchAsync(ActiveBatch batch, List<BatchUpdateItem> runnable)
    {
        try
        {
            if (runnable.Count > 0)
            {
                await batch.Runner.RunAsync(runnable, batch.Concurrency, progress =>
                {
                    var target = batch.FindProgress(progress.Element);
                    UpdateItemProgress eventProgress;
                    if (target is not null)
                    {
                        target.State = progress.State;
                        target.Fraction = progress.Fraction;
                        target.BytesReceived = progress.BytesReceived;
                        target.TotalBytes = progress.TotalBytes;
                        target.BytesPerSecond = progress.BytesPerSecond;
                        target.ErrorMessage = progress.ErrorMessage;
                        target.Result = progress.Result;
                        eventProgress = new UpdateItemProgress
                        {
                            Element = target.Element,
                            State = target.State,
                            Fraction = target.Fraction,
                            BytesReceived = target.BytesReceived,
                            TotalBytes = target.TotalBytes,
                            BytesPerSecond = target.BytesPerSecond,
                            ErrorMessage = target.ErrorMessage,
                            Result = target.Result,
                        };
                    }
                    else
                    {
                        eventProgress = progress;
                    }
                    OnUi(() => BatchItemProgressChanged?.Invoke(eventProgress));
                }, (element, token) => ConfirmRunningAppAsync(batch, element, token), batch.Cts.Token);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Batch update failed", ex);
            batch.Error = ex.Message;
        }
        finally
        {
            batch.IsRunning = false;
            batch.IsFinished = true;
            try { batch.Cts.Dispose(); } catch { /* ignore */ }

            // Updated apps have new content/config; cached "update available" results are stale.
            foreach (var progress in batch.ProgressItems)
            {
                if (progress.State == UpdateItemState.Done || progress.Result is not null)
                    RemoveResultsForPath(progress.Element.FilePath);
            }
            NotifyCheckChanged();
            OnUi(() => BatchCompleted?.Invoke(batch));
        }
    }

    private Task<bool> ConfirmRunningAppAsync(ActiveBatch batch, AppImageElement element, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var provider = batch.Context.Provider;
                string? hint = null;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!provider.IsAppRunning(element))
                    {
                        tcs.TrySetResult(true);
                        return;
                    }

                    var choice = await Dialogs.RunningAppChoiceAsync(element.Name, hint, ct);
                    if (ct.IsCancellationRequested || choice == RunningAppChoice.Cancel)
                    {
                        tcs.TrySetResult(false);
                        return;
                    }

                    if (choice == RunningAppChoice.CloseByApp)
                    {
                        bool closed;
                        try
                        {
                            closed = await Task.Run(async () => await provider.CloseRunningAppAsync(element, ct), ct);
                        }
                        catch (OperationCanceledException)
                        {
                            tcs.TrySetResult(false);
                            return;
                        }
                        if (!provider.IsAppRunning(element))
                        {
                            tcs.TrySetResult(true);
                            return;
                        }
                        hint = closed
                            ? "自动关闭后应用仍在运行，请手动关闭后再试。"
                            : "无法自动关闭该应用，请手动关闭后再试。";
                    }
                    else
                    {
                        await Task.Delay(150, ct);
                        if (!provider.IsAppRunning(element))
                        {
                            tcs.TrySetResult(true);
                            return;
                        }
                        hint = "应用仍在运行，请完全退出该应用后再继续。";
                    }
                }
            }
            catch (OperationCanceledException)
            {
                tcs.TrySetResult(false);
            }
            catch (Exception ex)
            {
                Log.Error("Confirm running app failed", ex);
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    public void CancelBatch()
    {
        var batch = _activeBatch;
        if (batch is null || !batch.IsRunning) return;
        try
        {
            batch.Cts.Cancel();
            batch.Runner.CancelAll();
        }
        catch (Exception ex)
        {
            Log.Debug("Cancel batch failed: " + ex.Message);
        }
    }

    /// <summary>Cancels all background work (used when the window is explicitly closed).</summary>
    public void CancelAll()
    {
        var cts = _checkCts;
        _checkCts = null;
        try { cts?.Cancel(); } catch { /* ignore */ }
        if (IsChecking)
        {
            IsChecking = false;
            CheckPhase = CheckPhase.Idle;
            CheckError = null;
            NotifyCheckChanged();
        }
        CancelBatch();
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }
}
