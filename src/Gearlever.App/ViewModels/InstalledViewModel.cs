using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gearlever.Core.Models;
using Gearlever.Core.Services;
using Gearlever.Core.Update;

namespace Gearlever.App.ViewModels;

public partial class InstalledViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private readonly List<AppItemViewModel> _all = new();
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
        var candidates = _all.Where(a => a.UpdateAvailable).Select(a => a.Element).ToList();
        if (candidates.Count == 0)
        {
            _shell.SetStatus("没有可更新的应用");
            return;
        }

        var context = _shell.Context;
        _shell.SetStatus("正在准备更新...");
        var items = await Task.Run(() =>
        {
            var result = new List<BatchUpdateItem>();
            foreach (var el in candidates)
            {
                var manager = UpdateManagerChecker.CheckUrlForApp(context, el);
                if (manager is null) continue;
                if (context.Provider.IsAppRunning(el)) continue;
                result.Add(new BatchUpdateItem(el, manager));
            }
            return result;
        });

        if (items.Count == 0)
        {
            _shell.SetStatus("没有可更新的应用（正在运行的应用已跳过）");
            return;
        }
        _shell.OpenUpdateQueue(items);
    }
}
