using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;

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
            case UpdateItemState.WaitingForUser:
                Progress = 1;
                StateText = "等待关闭应用";
                DetailText = "更新已下载，应用正在运行，等待关闭后安装";
                StateBadge = "等待关闭";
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
    private List<AppImageElement> _pendingElements = new();
    private readonly Dictionary<AppImageElement, UpdateItemProgress> _latest = new();
    private ActiveBatch? _currentBatch;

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
        _shell.Coordinator.BatchStarted += OnBatchStarted;
        _shell.Coordinator.BatchItemProgressChanged += OnBatchItemProgressChanged;
        _shell.Coordinator.BatchCompleted += OnBatchCompleted;
    }

    partial void OnSelectedProxyIndexChanged(int value)
    {
        ShowCustomProxy = value == 2;
        ProxyModeHint = value >= 0 && value < ProxyModeHints.Count ? ProxyModeHints[value] : "";
    }

    public void Prepare(IReadOnlyList<AppImageElement> elements)
    {
        if (_shell.Coordinator.IsBatchRunning) return;

        _pendingElements = elements.ToList();
        _latest.Clear();
        _currentBatch = null;
        Items.Clear();
        var provider = _shell.Context.Provider;
        foreach (var element in elements)
        {
            var app = new AppItemViewModel(element);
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
            // Remember the last chosen concurrency; the active batch keeps its own snapshot.
            _shell.Context.Settings.Update(s => s.DownloadConcurrency = value);
        }
    }

    public Task StartAsync()
    {
        if (IsRunning || _pendingElements.Count == 0 || _shell.Coordinator.IsBatchRunning) return Task.CompletedTask;
        ErrorText = "";

        ProxyConfig proxy;
        if (SelectedProxyIndex == 0)
        {
            proxy = _shell.Context.Settings.GetProxyConfig();
        }
        else if (SelectedProxyIndex == 1)
        {
            proxy = new ProxyConfig("none", "");
        }
        else
        {
            var url = (CustomProxyUrl ?? "").Trim();
            if (!HttpNetwork.IsValidProxyUrl(url))
            {
                ErrorText = "请输入有效的代理地址，例如 http://127.0.0.1:7890 或 socks5://127.0.0.1:1080";
                return Task.CompletedTask;
            }
            proxy = new ProxyConfig("custom", url);
        }

        if (!_shell.Coordinator.TryStartBatch(_pendingElements, proxy, SelectedConcurrency))
        {
            ErrorText = "已有更新任务正在进行，请先等待完成或取消";
        }
        return Task.CompletedTask;
    }

    private static UpdateItemProgress Snapshot(UpdateItemProgress p) => new()
    {
        Element = p.Element,
        State = p.State,
        Fraction = p.Fraction,
        BytesReceived = p.BytesReceived,
        TotalBytes = p.TotalBytes,
        BytesPerSecond = p.BytesPerSecond,
        ErrorMessage = p.ErrorMessage,
        Result = p.Result,
    };

    private static void RunOnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    private void OnBatchStarted(ActiveBatch batch)
    {
        RunOnUi(() => ApplyBatchStarted(batch));
    }

    private void ApplyBatchStarted(ActiveBatch batch)
    {
        _currentBatch = batch;
        var sameElements = Items.Count == batch.Elements.Count &&
                           batch.Elements.All(el => Items.Any(i => ReferenceEquals(i.Element, el)));
        if (!sameElements)
        {
            Items.Clear();
            var provider = _shell.Context.Provider;
            foreach (var element in batch.Elements)
            {
                var app = new AppItemViewModel(element);
                app.LoadIcon(provider);
                Items.Add(new UpdateQueueItemViewModel(app));
            }
        }

        _latest.Clear();
        foreach (var progress in batch.ProgressItems)
        {
            var snapshot = Snapshot(progress);
            var item = Items.FirstOrDefault(i => ReferenceEquals(i.Element, snapshot.Element));
            item?.Apply(snapshot);
            _latest[snapshot.Element] = snapshot;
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
        DoneSummary = "";
        ErrorText = batch.Error ?? "";
        HasItems = Items.Count > 0;
        HeaderText = $"正在更新 {Items.Count} 个应用";
        CountsText = AwardCounts();
        SpeedText = "";
        BytesText = "";
        _shell.SetStatus("正在更新应用...");
        Recalculate();
    }

    private void OnBatchItemProgressChanged(UpdateItemProgress progress)
    {
        RunOnUi(() =>
        {
            var item = Items.FirstOrDefault(i => ReferenceEquals(i.Element, progress.Element));
            item?.Apply(progress);
            _latest[progress.Element] = progress;
            Recalculate();
        });
    }

    private void OnBatchCompleted(ActiveBatch batch)
    {
        RunOnUi(() =>
        {
            if (!ReferenceEquals(batch, _currentBatch)) return;
            FinishBatch(batch);
        });
    }

    private string AwardCounts()
    {
        var done = Items.Count(i => i.State == UpdateItemState.Done);
        var failed = Items.Count(i => i.State == UpdateItemState.Failed);
        var downloading = Items.Count(i => i.State == UpdateItemState.Downloading);
        var installing = Items.Count(i => i.State == UpdateItemState.Installing);
        var waiting = Items.Count(i => i.State == UpdateItemState.WaitingForUser);
        var queued = Items.Count(i => i.State == UpdateItemState.Queued);
        var cancelled = Items.Count(i => i.State == UpdateItemState.Cancelled);
        var parts = new List<string> { $"已完成 {done}/{Items.Count}" };
        if (downloading > 0) parts.Add($"下载中 {downloading}");
        if (waiting > 0) parts.Add($"等待关闭 {waiting}");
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
            if (!_latest.TryGetValue(item.Element, out var progress))
            {
                sum += 0;
                continue;
            }
            sum += progress.State switch
            {
                UpdateItemState.Done or UpdateItemState.Failed => 1,
                UpdateItemState.Downloading => progress.Fraction,
                UpdateItemState.WaitingForUser => 1,
                UpdateItemState.Installing => 1,
                _ => 0,
            };
            received += progress.BytesReceived;
            total += progress.TotalBytes;
            if (progress.State == UpdateItemState.Downloading) speed += progress.BytesPerSecond;
        }

        TotalProgress = Math.Clamp(sum / Items.Count, 0, 1);
        CountsText = AwardCounts();
        SpeedText = speed > 0 ? "总速度 " + UiFormat.Speed(speed) : "";
        BytesText = total > 0 ? $"{UiFormat.Size(received)} / {UiFormat.Size(total)}" : (received > 0 ? UiFormat.Size(received) : "");
    }

    private void FinishBatch(ActiveBatch batch)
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
        if (!string.IsNullOrEmpty(batch.Error)) ErrorText = batch.Error;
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
        _shell.Coordinator.CancelBatch();
        HeaderText = "正在取消更新...";
    }

    public Task RetryFailedAsync()
    {
        if (IsRunning || _shell.Coordinator.IsBatchRunning) return Task.CompletedTask;
        var failedElements = Items.Where(i => i.State == UpdateItemState.Failed).Select(i => i.Element).ToList();
        if (failedElements.Count == 0) return Task.CompletedTask;
        var last = _shell.Coordinator.ActiveBatch;
        var proxy = last?.Proxy ?? _shell.Context.EffectiveProxy;
        var concurrency = last?.Concurrency ?? SelectedConcurrency;
        _pendingElements = failedElements;
        if (!_shell.Coordinator.TryStartBatch(failedElements, proxy, concurrency))
            ErrorText = "已有更新任务正在进行，请先等待完成或取消";
        return Task.CompletedTask;
    }
}
