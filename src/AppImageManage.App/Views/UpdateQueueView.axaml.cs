using Avalonia.Controls;
using Avalonia.Interactivity;
using AppImageManage.App.ViewModels;

namespace AppImageManage.App.Views;

public partial class UpdateQueueView : UserControl
{
    public UpdateQueueView()
    {
        InitializeComponent();
    }

    private UpdateQueueViewModel? Vm => DataContext as UpdateQueueViewModel;

    private async void OnStartClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.StartAsync();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    private void OnDoneClick(object? sender, RoutedEventArgs e) => Vm?.ReturnToList();

    private async void OnRetryClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.RetryFailedAsync();
    }
}
