using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AppImageManage.App.ViewModels;

namespace AppImageManage.App.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private SettingsViewModel? Vm => DataContext as SettingsViewModel;

    private async void OnPickFolderClick(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) return;
            var start = await storage.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "选择 AppImage 默认目录",
                AllowMultiple = false,
                SuggestedStartLocation = start,
            });
            if (folders.Count == 0) return;
            var path = folders[0].TryGetLocalPath();
            if (!string.IsNullOrEmpty(path)) vm.SetDefaultFolderFromPicker(path);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Folder picker failed: " + ex.Message);
        }
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Vm?.Save();
}
