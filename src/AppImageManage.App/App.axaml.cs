using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using AppImageManage.App.ViewModels;
using AppImageManage.App.Views;
using AppImageManage.Core.Services;

namespace AppImageManage.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var vm = new MainWindowViewModel(Program.Context);
            var window = new MainWindow { DataContext = vm };
            desktop.MainWindow = window;
            desktop.Exit += (_, _) =>
            {
                try
                {
                    Program.Context.Provider.ExtractionFolderCleanup();
                    Program.Context.CleanupTmp();
                }
                catch (Exception ex)
                {
                    Log.Debug("Shutdown cleanup failed: " + ex.Message);
                }
            };

            window.Opened += (_, _) =>
            {
                if (Program.StartupFiles.Length == 1)
                    vm.OpenLocalFile(Program.StartupFiles[0]);
                else if (Program.StartupFiles.Length > 1)
                    vm.OpenLocalFiles(Program.StartupFiles);
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
