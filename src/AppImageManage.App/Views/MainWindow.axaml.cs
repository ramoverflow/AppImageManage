using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using AppImageManage.App.ViewModels;

namespace AppImageManage.App.Views;

public partial class MainWindow : Window
{
    private bool _appliedMinimal;

    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AddHandler(KeyDownEvent, OnWindowKeyDown);
    }

    private MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (Vm is not null)
        {
            Vm.PropertyChanged += OnVmPropertyChanged;
            ApplyChrome(Vm.IsMinimalChrome, force: true);
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Vm is null) return;
        if (e.PropertyName == nameof(MainWindowViewModel.IsMinimalChrome))
            ApplyChrome(Vm.IsMinimalChrome, force: false);
    }

    private void ApplyChrome(bool minimal, bool force)
    {
        if (!force && _appliedMinimal == minimal) return;
        _appliedMinimal = minimal;
        if (minimal)
        {
            CanResize = false;
            MinWidth = 420;
            MinHeight = 420;
            Width = 480;
            Height = 600;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            CanResize = true;
            MinWidth = 860;
            MinHeight = 560;
            Width = 1080;
            Height = 740;
        }
    }

    private void OnWindowKeyDown(object? sender, Avalonia.Input.KeyEventArgs e)
    {
        if (Vm is null) return;
        if (e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control) && e.Key == Avalonia.Input.Key.O)
        {
            _ = OpenFilesAsync();
            e.Handled = true;
        }
        else if (e.Key == Avalonia.Input.Key.Escape && Vm.CurrentPage is AppDetailsViewModel details && details.BackTo is not null)
        {
            Vm.GoBack(details.BackTo);
            e.Handled = true;
        }
    }

    private void OnNavInstalled(object? sender, RoutedEventArgs e) => Vm?.NavigateInstalled();
    private void OnNavUpdates(object? sender, RoutedEventArgs e) => Vm?.NavigateUpdates();
    private void OnNavSettings(object? sender, RoutedEventArgs e) => Vm?.NavigateSettings();

    private async void OnOpenClick(object? sender, RoutedEventArgs e)
    {
        await OpenFilesAsync();
    }

    private async Task OpenFilesAsync()
    {
        var vm = Vm;
        if (vm is null) return;
        try
        {
            var storage = StorageProvider;
            var start = await storage.TryGetFolderFromPathAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "打开 AppImage",
                AllowMultiple = true,
                SuggestedStartLocation = start,
                FileTypeFilter = new[]
                {
                    new FilePickerFileType("AppImage")
                    {
                        Patterns = new[] { "*.AppImage", "*.appimage" },
                        MimeTypes = new[] { "application/vnd.appimage", "application/x-appimage", "application/x-iso9660-appimage" },
                    },
                    FilePickerFileTypes.All,
                },
            });
            var paths = new List<string>();
            foreach (var file in files)
            {
                var path = file.TryGetLocalPath();
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            if (paths.Count == 0) return;
            vm.OpenLocalFiles(paths);
        }
        catch (Exception ex)
        {
            Dialogs.ShowMessage("打开文件失败", ex.Message);
        }
    }

    private async void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        var vm = Vm;
        if (vm is null) return;
        switch (vm.CurrentPage)
        {
            case InstalledViewModel installed:
                await installed.RefreshAsync();
                break;
            case AppDetailsViewModel details:
                await details.RefreshMetadataAsync();
                break;
            default:
                vm.NavigateInstalled();
                break;
        }
    }
}
