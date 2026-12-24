using Avalonia.Controls;
using Avalonia.Interactivity;
using AppImageManage.App.ViewModels;

namespace AppImageManage.App.Views;

public partial class InstalledView : UserControl
{
    private bool _handlingSelection;

    public InstalledView()
    {
        InitializeComponent();
    }

    private InstalledViewModel? Vm => DataContext as InstalledViewModel;

    private void OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_handlingSelection) return;
        if (sender is not ListBox list || Vm is null) return;
        if (list.SelectedItem is not AppItemViewModel item) return;

        _handlingSelection = true;
        try
        {
            list.SelectedItem = null;
            Vm.OpenItem(item);
        }
        finally
        {
            _handlingSelection = false;
        }
    }

    private async void OnCheckUpdatesClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.CheckUpdatesAsync();
    }

    private async void OnUpdateAllClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) await Vm.UpdateAllAsync();
    }
}
