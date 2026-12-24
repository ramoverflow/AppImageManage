using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;

namespace AppImageManage.App.ViewModels;

public partial class UpdateQueueItemViewModel : ObservableObject
{
    public AppItemViewModel App { get; }
    public AppImageElement Element => App.Element;

    [ObservableProperty] private UpdateItemState _state = UpdateItemState.Queued;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private bool _isIndeterminate;
    [ObservableProperty] private string _stateText = "排队中";
    [ObservableProperty] private string _detailText = "";
    [ObservableProperty] private string _stateBadge = "等待";

    public UpdateQueueItemViewModel(AppItemViewModel app)
    {
        App = app;
    }

    public void Apply(UpdateItemProgress progress)
    {
        State = progress.State;
        IsIndeterminate = progress.State == UpdateItemState.Installing;
        switch (progress.State)
        {
            case UpdateItemState.Queued:
                Progress = 0;
                StateText = "排队中";
                DetailText = "";
                StateBadge = "等待";
                break;
            case UpdateItemState.Downloading:
                Progress = progress.Fraction;
                StateText = $"下载中 {progress.Fraction * 100:0}%";
                var parts = new List<string>();
                if (progress.TotalBytes > 0)
                    parts.Add($"{UiFormat.Size(progress.BytesReceived)} / {UiFormat.Size(progress.TotalBytes)}");
                else
                    parts.Add($"已下载 {UiFormat.Size(progress.BytesReceived)}");
                if (progress.BytesPerSecond > 0)
                    parts.Add(UiFormat.Speed(progress.BytesPerSecond));
                DetailText = string.Join(" · ", parts);
                StateBadge = "下载中";
                break;
            case UpdateItemState.Installing:
                Progress = 1;
                StateText = "正在安装更新...";
                DetailText = "替换 AppImage 并更新桌面入口";
                StateBadge = "安装中";
                break;
            case UpdateItemState.Done:
                Progress = 1;
                StateText = "更新完成";
                DetailText = "已更新到最新版本";
                StateBadge = "完成";
                break;
            case UpdateItemState.Failed:
                StateText = "更新失败";
                DetailText = progress.ErrorMessage ?? "未知错误";
                StateBadge = "失败";
                break;
            case UpdateItemState.Cancelled:
                StateText = "已取消";
                DetailText = "下载已取消";
                StateBadge = "取消";
                break;
        }
    }

    public void Reset()
    {
        Apply(new UpdateItemProgress { Element = Element, State = UpdateItemState.Queued });
    }
}

public partial class UpdateQueueViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private List<BatchUpdateItem> _batchItems = new();
    private BatchUpdateRunner? _runner;
    private CancellationTokenSource? _cts;
    private ProxyConfig? _previousProxy;

    public ObservableCollection<UpdateQueueItemViewModel> Items { get; } = new();
    public ObservableCollection<int> ConcurrencyOptions { get; } = new() { 1, 2, 3, 4, 6, 8 };
    public ObservableCollection<string> ProxyModeOptions { get; } = new() { "跟随设置", "不使用代理", "自定义代理" };
    public ObservableCollection<string> ProxyModeHints { get; } = new()
    {
        "使用设置中的代理配置（默认）",
        "本次更新直连，不使用任何代理",
        "为本次更新指定 HTTP/HTTPS/SOCKS5 代理",
    };

    [ObservableProperty] private bool _isPrepared = true;
    [ObservableProperty] private bool _hasItems;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isFinished;
    [ObservableProperty] private bool _canCancel;
    [ObservableProperty] private double _totalProgress;
    [ObservableProperty] private string _headerText = "更新队列";
    [ObservableProperty] private string _countsText = "";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private string _bytesText = "";
    [ObservableProperty] private string _doneSummary = "";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private string _proxyHint = "";
    [ObservableProperty] private string _proxyModeHint = "";
    [ObservableProperty] private int _selectedProxyIndex;
    [ObservableProperty] private string _customProxyUrl = "";
    [ObservableProperty] private int _selectedConcurrency = 3;
    [ObservableProperty] private bool _showCustomProxy;
    [ObservableProperty] private bool _showStartPanel = true;
    [ObservableProperty] private bool _showCancelButton;
    [ObservableProperty] private bool _showDoneButton;
    [ObservableProperty] private bool _showRetryButton;
    [ObservableProperty] private string _concurrencySummary = "";

    public UpdateQueueViewModel(MainWindowViewModel shell)
    {
        _shell = shell;
        SelectedConcurrency = 3;
    }

    partial void OnSelectedProxyIndexChanged(int value)
    {
        ShowCustomProxy = value == 2;
        ProxyModeHint = value >= 0 && value < ProxyModeHints.Count ? ProxyModeHints[value] : "";
    }

    public void Prepare(IReadOnlyList<BatchUpdateItem> items)
    {
        _cts?.Cancel();
        _batchItems = items.ToList();
        _latest.Clear();
        Items.Clear();
        var provider = _shell.Context.Provider;
        foreach (var item in items)
        {
            var app = new AppItemViewModel(item.Element);
            app.LoadIcon(provider);
            Items.Add(new UpdateQueueItemViewModel(app));
        }

        var settings = _shell.Context.Settings.Current;
        var defaultConcurrency = Math.Clamp(settings.DownloadConcurrency, 1, 8);
        if (!ConcurrencyOptions.Contains(defaultConcurrency)) ConcurrencyOptions.Add(defaultConcurrency);
        SelectedConcurrency = defaultConcurrency;
        SelectedProxyIndex = 0;
        ShowCustomProxy = false;
        ProxyModeHint = ProxyModeHints[0];
        CustomProxyUrl = "";
        ProxyHint = "设置中的当前代理：" + _shell.Context.EffectiveProxy.DisplayText;
        ErrorText = "";
        DoneSummary = "";
        IsPrepared = true;
        IsRunning = false;
        IsFinished = false;
        CanCancel = false;
        TotalProgress = 0;
        HasItems = Items.Count > 0;
        HeaderText = $"准备更新 {Items.Count} 个应用";
        CountsText = $"{Items.Count} 个应用等待更新";
        SpeedText = "";
        BytesText = "";
        ShowStartPanel = true;
        ShowCancelButton = false;
        ShowDoneButton = false;
        ShowRetryButton = false;
        ConcurrencySummary = $"最多同时下载 {SelectedConcurrency} 个文件";
    }

    partial void OnSelectedConcurrencyChanged(int value)
    {
        ConcurrencySummary = $"最多同时下载 {value} 个文件";
        if (_shell.Context.Settings.Current.DownloadConcurrency != value)
        {
            // Remember the last chosen concurrency; the queue itself still uses the selected value.
            _shell.Context.Settings.Update(s => s.DownloadConcurrency = value);
        }
    }

    public async Task StartAsync()
    {
        if (IsRunning || _batchItems.Count == 0) return;
        ErrorText = "";

        ProxyConfig? overrideConfig;
        if (SelectedProxyIndex == 0)
        {
            overrideConfig = null;
        }
        else if (SelectedProxyIndex == 1)
        {
            overrideConfig = new ProxyConfig("none", "");
        }
        else
        {
            var url = (CustomProxyUrl ?? "").Trim();
            if (!HttpNetwork.IsValidProxyUrl(url))
            {
                ErrorText = "请输入有效的代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:1080";
                return;
            }
            overrideConfig = new ProxyConfig("custom", url);
        }

        _previousProxy = _shell.Context.ProxyOverride;
        _shell.Context.ProxyOverride = overrideConfig;

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        foreach (var item in Items)
        {
            if (_batchItems.Any(b => ReferenceEquals(b.Element, item.Element))) item.Reset();
        }
        IsPrepared = false;
        IsRunning = true;
        IsFinished = false;
        CanCancel = true;
        ShowStartPanel = false;
        ShowCancelButton = true;
        ShowDoneButton = false;
        ShowRetryButton = false;
        TotalProgress = 0;
        HeaderText = $"正在更新 {Items.Count} 个应用";
        CountsText = AwardCounts();
        SpeedText = "";
        BytesText = "";
        _runner = new BatchUpdateRunner(_shell.Context, _shell.Context.Provider);
        var runner = _runner;
        var concurrency = SelectedConcurrency;
        _shell.SetStatus("正在更新应用...");

        try
        {
            await runner.RunAsync(_batchItems, concurrency, OnItemUpdateWithCache, token);
        }
        catch (Exception ex)
        {
            Log.Error("Batch update failed", ex);
            ErrorText = ex.Message;
        }
        finally
        {
            Dispatcher.UIThread.Post(FinishBatch);
        }
    }

    private void OnItemUpdate(UpdateItemProgress progress)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var item = Items.FirstOrDefault(i => ReferenceEquals(i.Element, progress.Element));
            item?.Apply(progress);
            Recalculate();
        });
    }

    private string AwardCounts()
    {
        var done = Items.Count(i => i.State == UpdateItemState.Done);
        var failed = Items.Count(i => i.State == UpdateItemState.Failed);
        var downloading = Items.Count(i => i.State == UpdateItemState.Downloading);
        var installing = Items.Count(i => i.State == UpdateItemState.Installing);
        var queued = Items.Count(i => i.State == UpdateItemState.Queued);
        var cancelled = Items.Count(i => i.State == UpdateItemState.Cancelled);
        var parts = new List<string> { $"已完成 {done}/{Items.Count}" };
        if (downloading > 0) parts.Add($"下载中 {downloading}");
        if (installing > 0) parts.Add($"安装中 {installing}");
        if (queued > 0) parts.Add($"排队 {queued}");
        if (failed > 0) parts.Add($"失败 {failed}");
        if (cancelled > 0) parts.Add($"取消 {cancelled}");
        return string.Join(" · ", parts);
    }

    private void Recalculate()
    {
        if (Items.Count == 0) return;
        double sum = 0;
        long received = 0, total = 0;
        double speed = 0;
        foreach (var item in Items)
        {
            var progress = _latest.TryGetValue(item.Element, out var p) ? p : null;
            double fraction;
            if (progress is not null)
            {
                fraction = progress.State switch
                {
                    UpdateItemState.Done or UpdateItemState.Failed => 1,
                    UpdateItemState.Downloading => progress.Fraction,
                    UpdateItemState.Installing => 1,
                    _ => 0,
                };
                received += progress.BytesReceived;
                total += progress.TotalBytes;
                if (progress.State == UpdateItemState.Downloading) speed += progress.BytesPerSecond;
            }
            else
            {
                fraction = 0;
            }
            sum += fraction;
        }

        TotalProgress = Math.Clamp(sum / Items.Count, 0, 1);
        CountsText = AwardCounts();
        SpeedText = speed > 0 ? "总速度 " + UiFormat.Speed(speed) : "";
        BytesText = total > 0 ? $"{UiFormat.Size(received)} / {UiFormat.Size(total)}" : (received > 0 ? UiFormat.Size(received) : "");
    }

    private readonly Dictionary<AppImageElement, UpdateItemProgress> _latest = new();

    private void OnItemUpdateWithCache(UpdateItemProgress progress)
    {
        _latest[progress.Element] = progress;
        OnItemUpdate(progress);
    }

    private void FinishBatch()
    {
        IsRunning = false;
        CanCancel = false;
        IsFinished = true;
        ShowCancelButton = false;
        ShowDoneButton = true;
        var failed = Items.Count(i => i.State == UpdateItemState.Failed);
        var done = Items.Count(i => i.State == UpdateItemState.Done);
        var cancelled = Items.Count(i => i.State == UpdateItemState.Cancelled);
        ShowRetryButton = failed > 0;
        TotalProgress = done + failed == Items.Count ? 1 : TotalProgress;
        HeaderText = failed > 0 ? "更新完成（部分失败）" : (cancelled > 0 && done == 0 ? "更新已取消" : "全部更新完成");
        DoneSummary = $"成功 {done} 个，失败 {failed} 个，取消 {cancelled} 个";
        CountsText = AwardCounts();
        SpeedText = "";
        _shell.Context.ProxyOverride = _previousProxy;
        _shell.SetStatus(DoneSummary);
        _ = _shell.Installed.RefreshAsync();
    }

    public void ReturnToList()
    {
        if (IsRunning) return;
        _shell.NavigateInstalled();
    }

    public void Cancel()
    {
        if (!IsRunning) return;
        CanCancel = false;
        ErrorText = "";
        _cts?.Cancel();
        try { _runner?.CancelAll(); } catch { /* ignore */ }
        HeaderText = "正在取消更新...";
    }

    public async Task RetryFailedAsync()
    {
        if (IsRunning) return;
        var failedElements = Items.Where(i => i.State == UpdateItemState.Failed).Select(i => i.Element).ToHashSet();
        if (failedElements.Count == 0) return;
        var retryItems = new List<BatchUpdateItem>();
        foreach (var old in _batchItems)
        {
            if (!failedElements.Contains(old.Element)) continue;
            var manager = UpdateManagerChecker.CheckUrlForApp(_shell.Context, old.Element);
            if (manager is not null) retryItems.Add(new BatchUpdateItem(old.Element, manager));
        }
        if (retryItems.Count == 0) return;
        foreach (var item in Items)
            if (item.State == UpdateItemState.Failed) item.Reset();
        foreach (var old in _batchItems) _latest.Remove(old.Element);
        _batchItems = retryItems;
        await StartAsync();
    }
}
