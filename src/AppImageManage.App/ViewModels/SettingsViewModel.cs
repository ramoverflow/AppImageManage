using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.Core.Services;

namespace AppImageManage.App.ViewModels;

public partial class SettingsViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;

    public ObservableCollection<string> ProxyModes { get; } = new() { "跟随系统 / 环境变量", "不使用代理", "自定义代理" };
    public ObservableCollection<int> ConcurrencyOptions { get; } = new() { 1, 2, 3, 4, 6, 8 };

    [ObservableProperty] private string _defaultFolder = "~/AppImages";
    [ObservableProperty] private string _defaultFolderHint = "";
    [ObservableProperty] private bool _moveOnIntegration = true;
    [ObservableProperty] private bool _manageOutside = true;
    [ObservableProperty] private bool _execAsNameTerminal;
    [ObservableProperty] private bool _previewMinimalUi = true;
    [ObservableProperty] private bool _blockUnsafeExtractor = true;
    [ObservableProperty] private bool _fetchUpdatesBackground;
    [ObservableProperty] private bool _debugLogs;
    [ObservableProperty] private bool _showDownloadSpeed = true;
    [ObservableProperty] private int _proxyModeIndex;
    [ObservableProperty] private string _proxyUrl = "";
    [ObservableProperty] private bool _isProxyCustom;
    [ObservableProperty] private int _selectedConcurrency = 3;
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _errorText = "";
    [ObservableProperty] private string _proxyExample = "支持 http://、https://、socks4://、socks5://，例如 http://127.0.0.1:7890";

    public SettingsViewModel(MainWindowViewModel shell)
    {
        _shell = shell;
        Reload();
    }

    partial void OnProxyModeIndexChanged(int value) => IsProxyCustom = value == 2;

    public void Reload()
    {
        try
        {
            var s = _shell.Context.Settings.Current;
            DefaultFolder = s.AppImagesDefaultFolder;
            MoveOnIntegration = s.MoveAppImageOnIntegration;
            ManageOutside = s.ManageFilesOutsideDefaultFolder;
            ExecAsNameTerminal = s.ExecAsNameForTerminalApps;
            PreviewMinimalUi = s.PreviewMinimalUi;
            BlockUnsafeExtractor = s.BlockUnsafeExtractor;
            FetchUpdatesBackground = s.FetchUpdatesInBackground;
            DebugLogs = s.DebugLogs;
            ShowDownloadSpeed = s.ShowDownloadSpeed;
            ProxyModeIndex = s.ProxyMode switch
            {
                "none" => 1,
                "custom" => 2,
                _ => 0,
            };
            ProxyUrl = s.ProxyUrl;
            IsProxyCustom = ProxyModeIndex == 2;
            var concurrency = Math.Clamp(s.DownloadConcurrency, 1, 8);
            if (!ConcurrencyOptions.Contains(concurrency)) ConcurrencyOptions.Add(concurrency);
            SelectedConcurrency = concurrency;
            DefaultFolderHint = "当前生效路径：" + _shell.Context.Paths.ExpandHome(DefaultFolder);
            StatusText = "";
            ErrorText = "";
        }
        catch
        {
            // keep previous values
        }
    }

    public void SetDefaultFolderFromPicker(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            ErrorText = "未选择文件夹";
            return;
        }
        if (!Directory.Exists(path))
        {
            ErrorText = "选择的文件夹不存在";
            return;
        }
        try
        {
            var probe = Path.Combine(path, ".appimagemanage_write_test_" + AppPaths.RandomString(4));
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex)
        {
            ErrorText = "该文件夹不可写: " + ex.Message;
            return;
        }
        DefaultFolder = path;
        DefaultFolderHint = "当前生效路径：" + path;
        ErrorText = "";
        StatusText = "已选择新目录，点击“保存设置”生效";
    }

    public void Save()
    {
        ErrorText = "";
        var folder = (DefaultFolder ?? "").Trim();
        if (string.IsNullOrEmpty(folder))
        {
            ErrorText = "默认目录不能为空";
            return;
        }
        var expanded = _shell.Context.Paths.ExpandHome(folder);
        try
        {
            Directory.CreateDirectory(expanded);
        }
        catch (Exception ex)
        {
            ErrorText = "无法创建默认目录: " + ex.Message;
            return;
        }

        var proxyMode = ProxyModeIndex switch { 1 => "none", 2 => "custom", _ => "system" };
        var proxyUrl = (ProxyUrl ?? "").Trim();
        if (proxyMode == "custom" && !HttpNetwork.IsValidProxyUrl(proxyUrl))
        {
            ErrorText = "代理地址无效。支持 http/https/socks4/socks5，例如 http://127.0.0.1:7890";
            return;
        }

        var previousBackground = _shell.Context.Settings.Current.FetchUpdatesInBackground;
        var concurrency = Math.Clamp(SelectedConcurrency, 1, 8);

        _shell.Context.Settings.Update(s =>
        {
            s.AppImagesDefaultFolder = folder;
            s.MoveAppImageOnIntegration = MoveOnIntegration;
            s.ManageFilesOutsideDefaultFolder = ManageOutside;
            s.ExecAsNameForTerminalApps = ExecAsNameTerminal;
            s.PreviewMinimalUi = PreviewMinimalUi;
            s.BlockUnsafeExtractor = BlockUnsafeExtractor;
            s.FetchUpdatesInBackground = FetchUpdatesBackground;
            s.DebugLogs = DebugLogs;
            s.ShowDownloadSpeed = ShowDownloadSpeed;
            s.ProxyMode = proxyMode;
            s.ProxyUrl = proxyUrl;
            s.DownloadConcurrency = concurrency;
        });
        _shell.Context.Config.SetDefault("fetch-updates-in-background", FetchUpdatesBackground ? "yes" : "no");
        Log.Initialize(_shell.Context.Paths.LogFile, DebugLogs);
        DefaultFolderHint = "当前生效路径：" + expanded;
        StatusText = "设置已保存";
        _shell.SetStatus("设置已保存");

        if (previousBackground != FetchUpdatesBackground)
            PortalBackground.Request(FetchUpdatesBackground);
    }
}
