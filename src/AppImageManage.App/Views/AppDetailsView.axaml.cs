using Avalonia.Controls;
using Avalonia.Interactivity;
using AppImageManage.App.ViewModels;
using AppImageManage.Core.Models;

namespace AppImageManage.App.Views;

public partial class AppDetailsView : UserControl
{
    public AppDetailsView()
    {
        InitializeComponent();
    }

    private AppDetailsViewModel? Vm => DataContext as AppDetailsViewModel;

    private void OnBackClick(object? sender, RoutedEventArgs e) => Vm?.GoBack();

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        if (vm.Element.InstalledStatus == InstalledStatus.Installed)
        {
            var ok = await Dialogs.ConfirmAsync(
                "卸载应用",
                $"确定要移除“{vm.Name}”吗？\nAppImage 文件将被移动到回收站，其桌面入口和图标也会被删除。",
                "卸载", "取消", destructive: true);
            if (ok) await vm.UninstallAsync();
            return;
        }

        if (vm.Element.UpdateLogic is null && vm.HasConflict())
        {
            var choice = await Dialogs.ConflictAsync(vm.Name);
            if (choice is null) return;
            if (choice == "replace")
            {
                var old = await Task.Run(() => Program.Context.Provider.FindInstalledByName(vm.Element));
                vm.Element.UpdateLogic = AppImageUpdateLogic.Replace;
                vm.Element.UpdatingFrom = old;
            }
            else
            {
                vm.Element.UpdateLogic = AppImageUpdateLogic.Keep;
            }
        }
        else if (vm.Element.UpdateLogic is null)
        {
            vm.Element.UpdateLogic = AppImageUpdateLogic.Keep;
        }

        await vm.IntegrateAsync();
    }

    private async void OnSecondaryClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SecondaryActionAsync();
    }

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e) => Vm?.OpenFolder();

    private async void OnUpdateClick(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        if (vm.UpdateStatusText.StartsWith("检查更新失败", StringComparison.Ordinal))
            await vm.CheckUpdatesAsync();
        else
            await vm.StartUpdateAsync();
    }

    private void OnCancelUpdateClick(object? sender, RoutedEventArgs e) => Vm?.CancelUpdate();

    private async void OnSaveSourceClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SaveUpdateSourceAsync();
    }

    private async void OnSaveExecArgsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SaveExecArgsAsync();
    }

    private async void OnSaveWebsiteClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SaveWebsiteAsync();
    }

    private void OnOpenWebsiteClick(object? sender, RoutedEventArgs e) => Vm?.OpenWebsite();

    private async void OnReloadMetadataClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.RefreshMetadataAsync();
    }

    private void OnAddEnvClick(object? sender, RoutedEventArgs e) => Vm?.AddEnvVar();

    private async void OnDeleteEnvClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Control control || control.DataContext is not EnvVarViewModel item) return;
        await Vm.DeleteEnvVarAsync(item);
    }

    private async void OnSaveEnvClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.SaveEnvVarsAsync();
    }
}
