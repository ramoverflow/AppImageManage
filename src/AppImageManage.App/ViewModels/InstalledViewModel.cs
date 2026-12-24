using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;

namespace AppImageManage.App.ViewModels;

public partial class InstalledViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private readonly List<AppItemViewModel> _all = new();
    private bool _refreshPending;

    public ObservableCollection<AppItemViewModel> Apps { get; } = new();

    [ObservableProperty] private string _filterText = "";
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private bool _isRefreshing;
    [ObservableProperty] private string _checkButtonText = "检查更新";
    [ObservableProperty] private string _summaryText = "";
    [ObservableProperty] private bool _updateAllVisible;
    [ObservableProperty] private string _updateAllText = "更新全部";
    [ObservableProperty] private bool _showEmpty;
    [ObservableProperty] private string _emptyTitle = "还没有已安装的 AppImage";
    [ObservableProperty] private string _emptySubtitle = "点击右上角“打开”或把 AppImage 拖到窗口中，即可加入应用菜单。";

    public InstalledViewModel(MainWindowViewModel shell)
    {
        _shell = shell;
        _shell.Coordinator.CheckStateChanged += OnCheckStateChanged;
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    public void OpenItem(AppItemViewModel item)
    {
        _shell.OpenItemDetails(item);
    }

    /// <summary>Re-applies coordinator state without cancelling checks or dropping results.</summary>
    public void Refresh()
    {
        SyncFromCoordinator();
    }

    private void OnCheckStateChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SyncFromCoordinator();
            var coordinator = _shell.Coordinator;
            if (coordinator.IsBatchRunning) return;
            switch (coordinator.CheckPhase)
            {
                case CheckPhase.Checking:
                    _shell.SetStatus("正在检查更新...");
                    break;
                case CheckPhase.Completed:
                    _shell.SetStatus(coordinator.HasUpdates
                        ? $"发现 {coordinator.AvailableCount} 个可用更新"
                        : "所有应用均为最新版本");
                    break;
                case CheckPhase.Offline:
                    _shell.SetStatus("无网络连接，无法检查更新");
                    break;
                case CheckPhase.Failed:
                    _shell.SetStatus("检查更新失败: " + (coordinator.CheckError ?? "未知错误"));
                    break;
            }
        });
    }

    public void SyncFromCoordinator()
    {
        var coordinator = _shell.Coordinator;
        if (_all.Count > 0)
            coordinator.PruneResults(_all.Select(a => a.Element).ToList());
        foreach (var item in _all)
            item.SetUpdateAvailable(coordinator.IsUpdateAvailable(item.Element));

        IsChecking = coordinator.IsChecking && _all.Count > 0;
        CheckButtonText = coordinator.CheckButtonText;
        UpdateAllVisible = coordinator.HasUpdates && _all.Count > 0;
        UpdateAllText = coordinator.HasUpdates && _all.Count > 0
            ? $"更新全部 ({ItemsAvailableCount()})"
            : "更新全部";
        UpdateSummary();
    }

    private int ItemsAvailableCount()
    {
        var coordinator = _shell.Coordinator;
        return _all.Count(a => coordinator.IsUpdateAvailable(a.Element));
    }

    public async Task RefreshAsync()
    {
        if (IsRefreshing)
        {
            _refreshPending = true;
            return;
        }

        IsRefreshing = true;
        try
        {
            var provider = _shell.Context.Provider;
            var installed = await Task.Run(() => provider.ListInstalled());
            installed.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            _all.Clear();
            foreach (var el in installed)
            {
                var vm = new AppItemViewModel(el);
                _all.Add(vm);
                vm.LoadIcon(provider);
            }

            _shell.Coordinator.PruneResults(installed);
            ApplyFilter();
            SyncFromCoordinator();
            if (!_shell.Coordinator.IsBatchRunning)
                _shell.SetStatus($"已加载 {_all.Count} 个已安装应用");
        }
        catch (Exception ex)
        {
            Log.Error("Refresh installed failed", ex);
            _shell.SetStatus("读取已安装应用失败: " + ex.Message);
        }
        finally
        {
            IsRefreshing = false;
            if (_refreshPending)
            {
                _refreshPending = false;
                _ = RefreshAsync();
            }
        }
    }

    private void ApplyFilter()
    {
        var query = (FilterText ?? "").Trim().ToLowerInvariant();
        Apps.Clear();
        foreach (var item in _all)
        {
            if (query.Length > 0)
            {
                var haystack = (item.Name + " " + item.Description + " " + item.PathText).ToLowerInvariant();
                if (!haystack.Contains(query, StringComparison.Ordinal)) continue;
            }
            Apps.Add(item);
        }

        ShowEmpty = Apps.Count == 0;
        if (_all.Count == 0)
        {
            EmptyTitle = "还没有已安装的 AppImage";
            EmptySubtitle = "点击右上角“打开”或把 AppImage 拖到窗口中，即可加入应用菜单。";
        }
        else
        {
            EmptyTitle = "没有匹配的应用";
            EmptySubtitle = "尝试更改筛选关键字。";
        }
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        if (_all.Count == 0)
        {
            SummaryText = "尚无已安装应用";
            return;
        }
        var updates = ItemsAvailableCount();
        SummaryText = updates > 0
            ? $"共 {_all.Count} 个应用 · {updates} 个可更新"
            : $"共 {_all.Count} 个应用";
    }

    public void CheckUpdatesAsync()
    {
        if (_all.Count == 0 || _shell.Coordinator.IsChecking) return;
        var elements = _all.Select(a => a.Element).ToList();
        _shell.Coordinator.StartCheck(elements);
    }

    public async Task UpdateAllAsync()
    {
        var coordinator = _shell.Coordinator;
        if (coordinator.IsBatchRunning)
        {
            _shell.OpenUpdateQueueView();
            Dialogs.ShowMessage("更新任务正在进行", "已有更新任务正在后台执行，请在“更新中心”查看进度或取消当前任务。");
            return;
        }

        var candidates = _all
            .Where(a => a.UpdateAvailable || coordinator.IsUpdateAvailable(a.Element))
            .Select(a => a.Element)
            .Distinct()
            .ToList();
        if (candidates.Count == 0)
        {
            _shell.SetStatus("没有可更新的应用，请先点击“检查更新”");
            return;
        }

        var context = _shell.Context;
        _shell.SetStatus("正在准备更新...");
        List<AppImageElement> ready;
        List<string> running;
        List<string> invalid;
        try
        {
            (ready, running, invalid) = await Task.Run(() =>
            {
                var readyElements = new List<AppImageElement>();
                var skippedRunning = new List<string>();
                var invalidApps = new List<string>();
                foreach (var el in candidates)
                {
                    var manager = UpdateManagerChecker.CheckUrlForApp(context, el);
                    if (manager is null)
                    {
                        invalidApps.Add(el.Name);
                        continue;
                    }
                    if (context.Provider.IsAppRunning(el))
                    {
                        skippedRunning.Add(el.Name);
                        continue;
                    }
                    readyElements.Add(el);
                }
                return (readyElements, skippedRunning, invalidApps);
            });
        }
        catch (Exception ex)
        {
            Log.Error("Preparing update all failed", ex);
            _shell.SetStatus("准备更新失败: " + ex.Message);
            Dialogs.ShowMessage("准备更新失败", ex.Message);
            return;
        }

        Log.Info($"Update all: candidates={candidates.Count}, ready={ready.Count}, running={running.Count}, invalid={invalid.Count}");

        if (ready.Count == 0)
        {
            if (running.Count > 0)
            {
                var names = string.Join("\n", running.Select(n => "• " + n));
                _shell.SetStatus($"以下应用正在运行，已跳过：{string.Join("、", running)}");
                Dialogs.ShowMessage("应用正在运行",
                    $"检测到以下应用需要更新，但它们当前正在运行：\n\n{names}\n\n请先关闭这些应用，然后重新点击“更新全部”。");
                return;
            }
            if (invalid.Count > 0)
            {
                var names = string.Join("\n", invalid.Select(n => "• " + n));
                _shell.SetStatus("无法为以下应用创建更新管理器：" + string.Join("、", invalid));
                Dialogs.ShowMessage("无法更新", $"以下应用没有可用的更新管理器配置：\n\n{names}");
                return;
            }
            _shell.SetStatus("没有可更新的应用");
            return;
        }

        _shell.OpenUpdateQueue(ready);
        if (running.Count > 0)
        {
            var names = string.Join("、", running);
            _shell.SetStatus($"已加入 {ready.Count} 个更新；以下应用正在运行，已跳过：{names}");
            Dialogs.ShowMessage("部分应用正在运行",
                $"以下正在运行的应用本次已跳过，请关闭后重新点击“更新全部”：\n\n{string.Join("\n", running.Select(n => "• " + n))}");
        }
    }
}
