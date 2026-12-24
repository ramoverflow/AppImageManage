using Avalonia.Controls;
using Avalonia.Interactivity;
using Gearlever.App.ViewModels;

namespace Gearlever.App.Views;

public partial class MultiInstallView : UserControl
{
    public MultiInstallView()
    {
        InitializeComponent();
    }

    private MultiInstallViewModel? Vm => DataContext as MultiInstallViewModel;

    private void OnBackClick(object? sender, RoutedEventArgs e) => Vm?.GoBack();

    private void OnDetailsClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null || sender is not Control control || control.DataContext is not AppItemViewModel item) return;
        Vm.ShowDetails(item);
    }

    private async void OnInstallAllClick(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        var confirmed = await Dialogs.TrustConfirmAsync(
            "移动到应用菜单",
            "即将把选中的 AppImage 加入应用菜单。\nAppImage 会按原版 Gear Lever 的规则复制到默认目录并创建桌面入口。请确认这些应用来自可信来源。");
        if (!confirmed) return;
        await vm.InstallAllAsync();
    }
}
