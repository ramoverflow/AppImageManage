using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;

namespace AppImageManage.App.ViewModels;

public partial class MultiInstallViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private readonly List<string> _files;

    public ObservableCollection<AppItemViewModel> Apps { get; } = new();

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _canInstallAll;
    [ObservableProperty] private bool _showAlreadyInstalledWarning;
    [ObservableProperty] private string _statusText = "正在读取 AppImage 信息...";
    [ObservableProperty] private string _headerText = "";
    [ObservableProperty] private bool _hasApps;

    public MultiInstallViewModel(MainWindowViewModel shell, IReadOnlyList<string> files)
    {
        _shell = shell;
        _files = files.ToList();
        HeaderText = $"已选择 {_files.Count} 个 AppImage 文件";
    }

    public async Task LoadAsync()
    {
        IsBusy = true;
        var provider = _shell.Context.Provider;
        var loaded = await Task.Run(() =>
        {
            var list = new List<AppImageElement>();
            foreach (var file in _files)
            {
                try
                {
                    var el = provider.CreateListElementFromFile(file);
                    el.UpdateLogic = AppImageUpdateLogic.Keep;
                    list.Add(el);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Skipping {file}: {ex.Message}");
                }
            }
            return list;
        });

        Apps.Clear();
        foreach (var el in loaded)
        {
            var vm = new AppItemViewModel(el);
            Apps.Add(vm);
            vm.LoadIcon(provider);
        }
        HasApps = Apps.Count > 0;
        var notInstalled = Apps.Count(a => a.Element.InstalledStatus != InstalledStatus.Installed);
        CanInstallAll = notInstalled > 0;
        ShowAlreadyInstalledWarning = notInstalled != Apps.Count;
        StatusText = notInstalled > 0 ? $"其中 {notInstalled} 个可移动到应用菜单" : "所选应用均已安装";
        _shell.SetStatus(StatusText);
        IsBusy = false;
    }

    public void GoBack()
    {
        if (IsBusy) return;
        _shell.NavigateInstalled();
    }

    public void ShowDetails(AppItemViewModel item)
    {
        if (IsBusy) return;
        _shell.OpenDetails(item.Element, false, this);
    }

    public async Task InstallAllAsync()
    {
        if (IsBusy || !CanInstallAll) return;
        IsBusy = true;
        CanInstallAll = false;
        StatusText = "正在移动到应用菜单...";
        var provider = _shell.Context.Provider;
        var errors = new List<string>();
        var count = 0;
        try
        {
            foreach (var item in Apps)
            {
                if (item.Element.InstalledStatus == InstalledStatus.Installed) continue;
                try
                {
                    StatusText = $"正在安装 {item.Name}...";
                    var el = item.Element;
                    el.UpdateLogic = AppImageUpdateLogic.Keep;
                    await Task.Run(() => provider.InstallFile(el));
                    count++;
                }
                catch (Exception ex)
                {
                    Log.Error("Multi install failed", ex);
                    errors.Add($"{item.Name}: {(ex is InternalError ie ? ie.UserMessage : ex.Message)}");
                }
            }
        }
        finally
        {
            IsBusy = false;
        }

        if (errors.Count > 0)
        {
            Dialogs.ShowMessage("部分应用安装失败", string.Join("\n", errors));
        }
        _shell.SetStatus($"已安装 {count} 个应用");
        _shell.NavigateInstalled();
    }
}
