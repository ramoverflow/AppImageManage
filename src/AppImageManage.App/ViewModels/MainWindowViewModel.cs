using Avalonia.Media.Imaging;
using Avalonia.Platform;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core;
using AppImageManage.Core.Models;
using AppImageManage.Core.Services;

namespace AppImageManage.App.ViewModels;

public enum NavSection
{
    Installed,
    Updates,
    Settings,
}

public partial class MainWindowViewModel : ObservableObject
{
    public CoreContext Context { get; }
    public UpdateCoordinator Coordinator { get; }
    public AppItemViewModel? LastDetailsItem { get; private set; }

    [ObservableProperty] private PageViewModel? _currentPage;
    [ObservableProperty] private NavSection _activeSection = NavSection.Installed;
    [ObservableProperty] private bool _isMinimalChrome;
    [ObservableProperty] private string _statusMessage = "就绪";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _windowTitle = "AppImageManage";

    public InstalledViewModel Installed { get; }
    public UpdateQueueViewModel UpdateQueue { get; }
    public SettingsViewModel Settings { get; }

    public Bitmap? AppLogo { get; }

    public bool IsInstalledActive => ActiveSection == NavSection.Installed;
    public bool IsUpdatesActive => ActiveSection == NavSection.Updates;
    public bool IsSettingsActive => ActiveSection == NavSection.Settings;

    partial void OnActiveSectionChanged(NavSection value)
    {
        OnPropertyChanged(nameof(IsInstalledActive));
        OnPropertyChanged(nameof(IsUpdatesActive));
        OnPropertyChanged(nameof(IsSettingsActive));
    }

    public MainWindowViewModel(CoreContext context)
    {
        Context = context;
        try
        {
            AppLogo = new Bitmap(AssetLoader.Open(new Uri("avares://AppImageManage/Assets/appimagemanage-64.png")));
        }
        catch
        {
            AppLogo = null;
        }

        Coordinator = new UpdateCoordinator(context);
        Installed = new InstalledViewModel(this);
        UpdateQueue = new UpdateQueueViewModel(this);
        Settings = new SettingsViewModel(this);
        NavigateInstalled();
    }

    public void SetStatus(string message)
    {
        StatusMessage = message;
    }

    public void NavigateInstalled()
    {
        IsMinimalChrome = false;
        ActiveSection = NavSection.Installed;
        Installed.Refresh();
        CurrentPage = Installed;
        _ = Installed.RefreshAsync();
    }

    public void NavigateUpdates()
    {
        IsMinimalChrome = false;
        ActiveSection = NavSection.Updates;
        CurrentPage = UpdateQueue;
    }

    public void OpenUpdateQueueView()
    {
        NavigateUpdates();
    }

    public void NavigateSettings()
    {
        IsMinimalChrome = false;
        ActiveSection = NavSection.Settings;
        Settings.Reload();
        CurrentPage = Settings;
    }

    public void OpenDetails(AppImageElement element, bool minimal = false, PageViewModel? backTo = null)
    {
        IsMinimalChrome = minimal;
        var vm = new AppDetailsViewModel(this, element, minimal, backTo);
        CurrentPage = vm;
        _ = vm.LoadAsync();
    }

    public void OpenItemDetails(AppItemViewModel item)
    {
        LastDetailsItem = item;
        OpenDetails(item.Element, false, Installed);
    }

    public void OpenUpdateQueue(IReadOnlyList<AppImageElement> elements)
    {
        IsMinimalChrome = false;
        ActiveSection = NavSection.Updates;
        UpdateQueue.Prepare(elements);
        CurrentPage = UpdateQueue;
    }

    public void OpenLocalFile(string path)
    {
        try
        {
            var element = Context.Provider.CreateListElementFromFile(path);
            if (element.InstalledStatus == InstalledStatus.Installed)
            {
                OpenDetails(element, false, Installed);
                return;
            }
            OpenDetails(element, Context.Settings.Current.PreviewMinimalUi, Installed);
        }
        catch (Exception ex)
        {
            Dialogs.ShowMessage("无法打开文件", ex is InternalError ie ? ie.UserMessage : ex.Message);
        }
    }

    public void OpenLocalFiles(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        if (files.Count == 1)
        {
            OpenLocalFile(files[0]);
            return;
        }
        IsMinimalChrome = false;
        var vm = new MultiInstallViewModel(this, files);
        CurrentPage = vm;
        _ = vm.LoadAsync();
    }

    public void GoBack(PageViewModel? backTo)
    {
        if (backTo is AppDetailsViewModel details)
        {
            CurrentPage = details;
            IsMinimalChrome = details.Minimal;
            return;
        }
        if (backTo is MultiInstallViewModel multi)
        {
            CurrentPage = multi;
            IsMinimalChrome = false;
            return;
        }
        NavigateInstalled();
    }
}
