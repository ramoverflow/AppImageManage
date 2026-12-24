using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;

namespace AppImageManage.App.ViewModels;

public partial class InstalledViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private readonly List<AppItemViewModel> _all = new();
    private readonly HashSet<AppImageElement> _updateAvailable = new();
    private CancellationTokenSource? _checkCts;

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
    }

    partial void OnFilterTextChanged(string value) => ApplyFilter();

    public void OpenItem(AppItemViewModel item)
    {
        _shell.OpenItemDetails(item);
    }

    public void Refresh()
    {
        _checkCts?.Cancel();
        IsChecking = false;
        CheckButtonText = "检查更新";
        UpdateAllVisible = false;
        _updateAvailable.Clear();
    }

    public async Task RefreshAsync()
    {
        if (IsRefreshing) return;
        IsRefreshing = true;
        _checkCts?.Cancel();
        IsChecking = false;
        CheckButtonText = "检查更新";
        UpdateAllVisible = false;

        try
        {
            var provider = _shell.Context.Provider;
            var installed = await Task.Run(() => provider.ListInstalled());
            installed.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));

            _all.Clear();
            _updateAvailable.Clear();
            foreach (var el in installed)
            {
                var vm = new AppItemViewModel(el);
                _all.Add(vm);
                vm.LoadIcon(provider);
            }

            ApplyFilter();
            UpdateSummary();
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
        var updates = _all.Count(a => a.UpdateAvailable);
        SummaryText = updates > 0
            ? $"共 {_all.Count} 个应用 · {updates} 个可更新"
            : $"共 {_all.Count} 个应用";
    }

    public async Task CheckUpdatesAsync()
    {
        if (IsChecking) return;
        if (_all.Count == 0) return;

        _checkCts?.Cancel();
        var cts = new CancellationTokenSource();
        _checkCts = cts;

        IsChecking = true;
        CheckButtonText = "正在检查更新...";
        UpdateAllVisible = false;
        _updateAvailable.Clear();
        foreach (var item in _all) item.SetUpdateAvailable(false);
        UpdateSummary();
        _shell.SetStatus("正在检查更新...");

        var context = _shell.Context;
        var elements = _all.Select(a => a.Element).ToList();
        var availableCount = 0;

        _ = Task.Run(async () =>
        {
            try
            {
                var online = await HttpNetwork.CheckInternetAsync(context.EffectiveProxy, cts.Token);
                if (!online)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        IsChecking = false;
                        CheckButtonText = "无网络连接";
                        _shell.SetStatus("无网络连接，无法检查更新");
                    });
                    return;
                }

                await UpdateCheckerService.CheckUpdatesAsync(context, elements, result =>
                {
                    if (result.UpdateAvailable != true) return;
                    var count = Interlocked.Increment(ref availableCount);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (cts.IsCancellationRequested) return;
                        var item = _all.FirstOrDefault(a => ReferenceEquals(a.Element, result.Element));
                        item?.SetUpdateAvailable(true);
                        _updateAvailable.Add(result.Element);
                        UpdateAllVisible = true;
                        UpdateSummary();
                    });
                }, 4, cts.Token);

                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    IsChecking = false;
                    if (availableCount > 0)
                    {
                        CheckButtonText = $"发现 {availableCount} 个更新";
                        UpdateAllVisible = true;
                        UpdateAllText = $"更新全部 ({availableCount})";
                        _shell.SetStatus($"发现 {availableCount} 个可用更新");
                    }
                    else
                    {
                        CheckButtonText = "未发现更新";
                        UpdateAllVisible = false;
                        _shell.SetStatus("所有应用均为最新版本");
                    }
                    UpdateSummary();
                });
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Log.Error("Check updates failed", ex);
                Dispatcher.UIThread.Post(() =>
                {
                    if (cts.IsCancellationRequested) return;
                    IsChecking = false;
                    CheckButtonText = "检查更新";
                    _shell.SetStatus("检查更新失败: " + ex.Message);
                });
            }
        }, CancellationToken.None);
    }

    public async Task UpdateAllAsync()
    {
        // Use both the item badge and the element set recorded during the last update check.
        // This keeps "Update all" consistent with the "N updates available" count even if the
        // visible list was rebuilt or filtered in the meantime.
        var candidates = _all
            .Where(a => a.UpdateAvailable || _updateAvailable.Contains(a.Element))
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
        List<BatchUpdateItem> items;
        List<string> running;
        List<string> invalid;
        try
        {
            (items, running, invalid) = await Task.Run(() =>
        {
            var ready = new List<BatchUpdateItem>();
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
                ready.Add(new BatchUpdateItem(el, manager));
            }
            return (ready, skippedRunning, invalidApps);
        });
        }
        catch (Exception ex)
        {
            Log.Error("Preparing update all failed", ex);
            _shell.SetStatus("准备更新失败: " + ex.Message);
            Dialogs.ShowMessage("准备更新失败", ex.Message);
            return;
        }

        Log.Info($"Update all: candidates={candidates.Count}, ready={items.Count}, running={running.Count}, invalid={invalid.Count}");

        if (items.Count == 0)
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

        _shell.OpenUpdateQueue(items);
        if (running.Count > 0)
        {
            var names = string.Join("、", running);
            _shell.SetStatus($"已加入 {items.Count} 个更新；以下应用正在运行，已跳过：{names}");
            Dialogs.ShowMessage("部分应用正在运行",
                $"以下正在运行的应用本次已跳过，请关闭后重新点击“更新全部”：\n\n{string.Join("\n", running.Select(n => "• " + n))}");
        }
    }
}
