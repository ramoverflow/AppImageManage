using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using AppImageManage.App.Services;
using AppImageManage.Core.Config;
using AppImageManage.Core.Models;
using AppImageManage.Core.Provider;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;
using AppImageManage.Core.Util;

namespace AppImageManage.App.ViewModels;

public partial class AppDetailsViewModel : PageViewModel
{
    private readonly MainWindowViewModel _shell;
    private readonly bool _minimal;
    private readonly PageViewModel? _backTo;
    private bool _suppressManagerChange;
    private bool _initializing;
    private UpdateManager? _updateManager;
    private CancellationTokenSource? _checkCts;
    private AppImageElement? _updatingElement;
    private string? _embeddedUrl;

    public AppImageElement Element { get; private set; }
    public bool Minimal => _minimal;
    public PageViewModel? BackTo => _backTo;
    public ObservableCollection<FormFieldViewModel> Fields { get; } = new();
    public ObservableCollection<EnvVarViewModel> EnvVars { get; } = new();
    public ObservableCollection<ManagerOption> Managers { get; } = new();

    [ObservableProperty] private Bitmap? _icon;
    [ObservableProperty] private string _letter = "?";
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _description = "";
    [ObservableProperty] private string _versionPill = "";
    [ObservableProperty] private bool _hasVersionPill;
    [ObservableProperty] private string _sizePill = "";
    [ObservableProperty] private string _typePill = "";
    [ObservableProperty] private string _archPill = "";
    [ObservableProperty] private string _pathText = "";
    [ObservableProperty] private string _desktopIdText = "";
    [ObservableProperty] private string _statusLine = "";
    [ObservableProperty] private string _primaryButtonText = "移动到应用菜单";
    [ObservableProperty] private string _secondaryButtonText = "启动";
    [ObservableProperty] private bool _primaryEnabled = true;
    [ObservableProperty] private bool _secondaryEnabled = true;
    [ObservableProperty] private bool _isWorking;
    [ObservableProperty] private bool _showDetails = true;
    [ObservableProperty] private bool _showUpdateSection;
    [ObservableProperty] private bool _showEnvSection;
    [ObservableProperty] private bool _showUpdateButton;
    [ObservableProperty] private string _updateButtonText = "更新";
    [ObservableProperty] private bool _updateButtonEnabled;
    [ObservableProperty] private bool _isUpdating;
    [ObservableProperty] private bool _showUpdateProgress;
    [ObservableProperty] private double _updateProgress;
    [ObservableProperty] private string _updateProgressText = "";
    [ObservableProperty] private bool _isEmbedded;
    [ObservableProperty] private bool _showSaveButton;
    [ObservableProperty] private string _updateSourceDescription = "";
    [ObservableProperty] private string _updateStatusText = "";
    [ObservableProperty] private string _execArgs = "";
    [ObservableProperty] private string _website = "";
    [ObservableProperty] private string _envStatus = "";
    [ObservableProperty] private string _websiteStatus = "";
    [ObservableProperty] private ManagerOption? _selectedManager;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _showUpdateSourceSection;

    public bool HasIcon => Icon is not null;
    public bool NoIcon => Icon is null;
    public bool ShowBack => _backTo is not null && !_minimal;
    public bool IsMinimal => _minimal;
    public bool IsInstalled => Element.InstalledStatus == InstalledStatus.Installed;

    public void GoBack()
    {
        _shell.GoBack(_backTo);
    }

    partial void OnIconChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasIcon));
        OnPropertyChanged(nameof(NoIcon));
    }

    public AppDetailsViewModel(MainWindowViewModel shell, AppImageElement element, bool minimal, PageViewModel? backTo)
    {
        _shell = shell;
        Element = element;
        _minimal = minimal;
        _backTo = backTo;

        Managers.Add(new ManagerOption { Key = "", Label = "无自定义更新源", ManagerType = null });
        foreach (var type in UpdateManagerChecker.GetModelTypes())
        {
            var probe = UpdateManagerChecker.Create(type, new UpdateManagerOptions { Context = shell.Context });
            Managers.Add(new ManagerOption { Key = probe.Name, Label = $"{probe.Label} · {probe.Name}", ManagerType = type });
        }

        UpdateUiFromElement(preservePills: false);
    }

    public async Task LoadAsync()
    {
        IsLoading = true;
        StatusLine = "正在读取元数据...";
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            string? iconPath = null;
            string appType = "0";
            Exception? failure = null;

            await Task.Run(() =>
            {
                try
                {
                    if (element.InstalledStatus != InstalledStatus.Installed)
                        provider.RefreshData(element);
                    provider.RefreshArch(element);
                    appType = provider.GetAppImageType(element);
                    iconPath = provider.GetIconPath(element);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });

            if (failure is not null)
            {
                Log.Error("Details load error", failure);
                StatusLine = failure is InternalError ie ? ie.UserMessage : failure.Message;
                Dialogs.ShowMessage("无法读取 AppImage", failure is InternalError ie2 ? ie2.UserMessage : failure.Message);
                if (_backTo is not null) _shell.GoBack(_backTo);
                return;
            }

            if (!string.IsNullOrEmpty(iconPath))
                Icon = IconService.Load(iconPath);
            UpdateUiFromElement(preservePills: false, appType: appType);
            BuildEnvVars();
            Website = _shell.Context.Config.GetAppConfig(Element.FilePath).GetValueOrDefault("website") ?? "";
            StatusLine = "";
            InitManagerSelection();
        }
        finally
        {
            IsLoading = false;
            IsWorking = false;
        }
    }

    private void UpdateUiFromElement(bool preservePills, string? appType = null)
    {
        var el = Element;
        Name = string.IsNullOrEmpty(el.Name) ? Path.GetFileNameWithoutExtension(el.FilePath) : el.Name;
        Description = string.IsNullOrEmpty(el.Description) ? "未提供描述" : el.Description;
        Letter = UiFormat.Initial(Name);
        SizePill = UiFormat.Size(el.Size);
        ArchPill = el.Architecture switch
        {
            AppImageArchitecture.X86_64 => "x86_64",
            AppImageArchitecture.Arm64 => "aarch64",
            AppImageArchitecture.Unknown => "未知架构",
            _ => "",
        };
        PathText = el.FilePath;
        DesktopIdText = string.IsNullOrEmpty(el.DesktopFilePath) ? "尚未集成" : Path.GetFileName(el.DesktopFilePath);

        if (!preservePills)
        {
            VersionPill = el.Version ?? "";
            HasVersionPill = !string.IsNullOrEmpty(el.Version);
            TypePill = appType is not null ? $"AppImage Type {appType}" : "";
        }

        var installed = el.InstalledStatus == InstalledStatus.Installed;
        var terminal = el.DesktopEntry?.Terminal == true;
        PrimaryButtonText = installed ? "卸载" : "移动到应用菜单";
        SecondaryButtonText = terminal ? "此应用在终端中运行" : "启动";
        SecondaryEnabled = !terminal;
        PrimaryEnabled = true;

        ShowDetails = !_minimal;
        ShowUpdateSection = installed && !_minimal;
        ShowUpdateSourceSection = installed && !_minimal;
        ShowEnvSection = installed && !_minimal;
        ShowUpdateProgress = false;
        OnPropertyChanged(nameof(IsInstalled));
    }

    private void BuildEnvVars()
    {
        EnvVars.Clear();
        foreach (var raw in Element.EnvVariables)
        {
            var idx = raw.IndexOf('=');
            var key = idx > 0 ? raw[..idx] : raw;
            var value = idx > 0 ? raw[(idx + 1)..] : "";
            EnvVars.Add(new EnvVarViewModel { Key = key, Value = Unquote(value) });
        }
        ExecArgs = Element.ExecArguments;
        EnvStatus = "";
    }

    private static string Unquote(string value)
    {
        try
        {
            var tokens = ShellWords.Split(value);
            if (tokens.Count == 1) return tokens[0];
        }
        catch
        {
            // keep raw
        }
        return value;
    }

    // ------------------------------------------------------------------
    // Update source configuration
    // ------------------------------------------------------------------

    private ManagerOption? FindManagerOption(string? name) =>
        Managers.FirstOrDefault(m => m.Key == name);

    private UpdateManager? CreateManager(ManagerOption? option, string? embedded = null)
    {
        if (option?.ManagerType is null) return null;
        return UpdateManagerChecker.Create(option.ManagerType, new UpdateManagerOptions
        {
            Context = _shell.Context,
            El = Element,
            Embedded = embedded,
        });
    }

    private void InitManagerSelection()
    {
        _suppressManagerChange = true;
        _initializing = true;
        try
        {
            var ctx = _shell.Context;
            _embeddedUrl = UpdateManagerChecker.CheckAppEmbeddedUrl(Element);
            var customConfig = ctx.Config.GetAppUpdateConfig(Element.FilePath);
            var customName = customConfig.GetValueOrDefault("manager");
            string? selectedName = null;
            if (!string.IsNullOrEmpty(customName)) selectedName = customName;
            else if (!string.IsNullOrEmpty(_embeddedUrl))
            {
                foreach (var type in UpdateManagerChecker.GetModelTypes())
                {
                    var probe = UpdateManagerChecker.Create(type, new UpdateManagerOptions { Context = ctx });
                    if (!string.IsNullOrEmpty(probe.HandlesEmbedded) &&
                        _embeddedUrl.StartsWith(probe.HandlesEmbedded, StringComparison.Ordinal))
                    {
                        selectedName = probe.Name;
                        break;
                    }
                }
            }
            SelectedManager = FindManagerOption(selectedName) ?? Managers[0];
        }
        finally
        {
            _suppressManagerChange = false;
            _initializing = false;
        }
        RebuildManagerForm();
        if (Element.InstalledStatus == InstalledStatus.Installed && !_minimal)
            _ = CheckUpdatesAsync();
    }

    private async Task RebuildManagerFormAsync(bool triggerCheck)
    {
        RebuildManagerForm();
        if (triggerCheck && Element.InstalledStatus == InstalledStatus.Installed && !_minimal)
            await CheckUpdatesAsync();
    }

    private void RebuildManagerForm()
    {
        _checkCts?.Cancel();
        Fields.Clear();
        var option = SelectedManager;

        if (option?.ManagerType is null)
        {
            _updateManager = null;
            IsEmbedded = false;
            ShowSaveButton = false;
            UpdateSourceDescription = "未配置更新源：可在上方选择一个更新管理器后保存。";
            ShowUpdateButton = false;
            UpdateStatusText = "";
            UpdateSourceDescription = "此应用未配置更新源。内置更新信息会自动识别，也可以手动选择更新管理器。";
            return;
        }

        var customManager = GetConfigSafe().GetValueOrDefault("manager");
        var embedded = !string.IsNullOrEmpty(_embeddedUrl) &&
                       MatchesEmbedded(option, _embeddedUrl!) &&
                       customManager != option.Key ? _embeddedUrl : null;
        IsEmbedded = embedded is not null;
        var manager = CreateManager(option, embedded);
        _updateManager = manager;
        if (manager is null) return;

        var values = manager.GetCurrentFieldValues();
        foreach (var field in manager.Fields)
        {
            values.TryGetValue(field.Key, out var raw);
            Fields.Add(new FormFieldViewModel(field.Key, field.Label, field.Placeholder, field.IsBool, IsEmbedded, raw ?? ""));
        }

        ShowSaveButton = !IsEmbedded;
        UpdateSourceDescription = IsEmbedded
            ? $"此应用内置了开发者提供的更新信息（{manager.Label}），字段为只读。"
            : "设置此应用的更新来源。保存后会立即检查可用更新。";
        ShowUpdateButton = false;
        UpdateButtonEnabled = false;
        UpdateStatusText = "";
    }

    private Dictionary<string, string> GetConfigSafe() =>
        Element?.FilePath is { Length: > 0 } path
            ? _shell.Context.Config.GetAppUpdateConfig(path)
            : new Dictionary<string, string>();

    private bool MatchesEmbedded(ManagerOption option, string embeddedUrl)
    {
        var manager = CreateManager(option);
        return manager is not null &&
               !string.IsNullOrEmpty(manager.HandlesEmbedded) &&
               embeddedUrl.StartsWith(manager.HandlesEmbedded, StringComparison.Ordinal);
    }

    partial void OnSelectedManagerChanged(ManagerOption? value)
    {
        if (_initializing || _suppressManagerChange) return;
        _ = RebuildManagerFormAsync(triggerCheck: true);
    }

    public async Task SaveUpdateSourceAsync()
    {
        var option = SelectedManager;
        if (option?.ManagerType is null)
        {
            _shell.Context.Config.DeleteAppUpdateConfig(Element);
            _shell.Coordinator.Invalidate(Element);
            _updateManager = null;
            ShowUpdateButton = false;
            UpdateStatusText = "已移除自定义更新源";
            _shell.SetStatus("已移除自定义更新源");
            return;
        }

        if (IsEmbedded) return;
        var manager = CreateManager(option);
        if (manager is null) return;

        var values = new Dictionary<string, string>();
        foreach (var field in Fields)
            values[field.Key] = field.IsBool ? IniBool.ToPythonBool(field.BoolValue) : field.Value.Trim();

        try
        {
            manager.ValidateConfig(values);
        }
        catch (Exception ex)
        {
            Dialogs.ShowMessage("更新源配置无效", ex.Message);
            return;
        }

        _shell.Context.Config.SetAppUpdateConfig(Element, manager.Name, values);
        _shell.Coordinator.Invalidate(Element);
        _updateManager = manager;
        _shell.SetStatus("已保存更新源配置");
        UpdateStatusText = "已保存，正在检查更新...";
        await CheckUpdatesAsync();
    }

    public async Task CheckUpdatesAsync()
    {
        if (_minimal || Element.InstalledStatus != InstalledStatus.Installed) return;
        var manager = _updateManager;
        if (manager is null)
        {
            ShowUpdateButton = false;
            UpdateButtonEnabled = false;
            UpdateStatusText = "未配置更新源";
            return;
        }

        _checkCts?.Cancel();
        var cts = new CancellationTokenSource();
        _checkCts = cts;

        UpdateStatusText = "正在检查更新...";
        ShowUpdateButton = true;
        UpdateButtonEnabled = false;
        UpdateButtonText = "正在检查...";
        var context = _shell.Context;
        var element = Element;

        try
        {
            var result = await Task.Run(async () =>
            {
                if (!await HttpNetwork.CheckInternetAsync(context.EffectiveProxy, cts.Token))
                    return (available: (bool?)null, offline: true, error: (string?)null);
                try
                {
                    var avail = await manager.IsUpdateAvailableAsync(cts.Token);
                    return (available: avail, offline: false, error: (string?)null);
                }
                catch (Exception ex)
                {
                    return (available: (bool?)null, offline: false, error: ex.Message);
                }
            }, cts.Token);

            if (cts.IsCancellationRequested || !ReferenceEquals(manager, _updateManager)) return;

            if (result.offline)
            {
                UpdateStatusText = "无网络连接";
                UpdateButtonText = "检查更新";
                ShowUpdateButton = false;
                return;
            }
            if (result.error is not null)
            {
                UpdateStatusText = "检查更新失败: " + result.error;
                UpdateButtonText = "重试";
                UpdateButtonEnabled = true;
                ShowUpdateButton = true;
                return;
            }
            if (result.available == true)
            {
                UpdateStatusText = "发现可用更新";
                UpdateButtonText = "更新";
                UpdateButtonEnabled = true;
                ShowUpdateButton = true;
            }
            else if (result.available == false)
            {
                UpdateStatusText = "已是最新版本";
                UpdateButtonText = "已是最新版本";
                UpdateButtonEnabled = false;
                ShowUpdateButton = true;
            }
            else
            {
                UpdateStatusText = "无法获取版本信息";
                UpdateButtonText = "无法获取更新";
                UpdateButtonEnabled = false;
                ShowUpdateButton = true;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    // ------------------------------------------------------------------
    // Install / update / uninstall / launch
    // ------------------------------------------------------------------

    public bool HasConflict()
    {
        if (Element.InstalledStatus == InstalledStatus.Installed || Element.UpdateLogic is not null) return false;
        return _shell.Context.Provider.FindInstalledByName(Element) is not null;
    }

    public async Task IntegrateAsync()
    {
        if (IsWorking) return;
        IsWorking = true;
        PrimaryEnabled = false;
        SecondaryEnabled = false;
        StatusLine = "正在移动到应用菜单...";
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            await Task.Run(() => provider.InstallFile(element));
            StatusLine = "已加入应用菜单";
            _shell.SetStatus($"{element.Name} 已加入应用菜单");
            await RefreshAfterInstallAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Install failed", ex);
            StatusLine = ex is InternalError ie ? ie.UserMessage : "安装失败: " + ex.Message;
            Dialogs.ShowMessage("安装失败", ex is InternalError ie2 ? ie2.UserMessage : ex.Message);
            UpdateUiFromElement(preservePills: true);
        }
        finally
        {
            IsWorking = false;
            PrimaryEnabled = true;
        }
    }

    private async Task RefreshAfterInstallAsync()
    {
        var provider = _shell.Context.Provider;
        var element = Element;
        string? iconPath = null;
        string appType = "0";
        await Task.Run(() =>
        {
            try
            {
                provider.RefreshData(element);
                provider.RefreshArch(element);
                appType = provider.GetAppImageType(element);
                iconPath = provider.GetIconPath(element);
            }
            catch (Exception ex)
            {
                Log.Warn("Post-install refresh failed: " + ex.Message);
            }
        });
        if (!string.IsNullOrEmpty(iconPath)) Icon = IconService.Load(iconPath);
        UpdateUiFromElement(preservePills: false, appType: appType);
        BuildEnvVars();
        _shell.Coordinator.Invalidate(Element);
        if (!_minimal)
        {
            Website = _shell.Context.Config.GetAppConfig(Element.FilePath).GetValueOrDefault("website") ?? "";
            InitManagerSelection();
        }
    }

    public async Task UninstallAsync()
    {
        if (IsWorking) return;
        IsWorking = true;
        PrimaryEnabled = false;
        SecondaryEnabled = false;
        StatusLine = "正在卸载...";
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            await Task.Run(() => provider.Uninstall(element));
            _shell.Coordinator.Invalidate(element);
            _shell.SetStatus($"{element.Name} 已移除");
            _shell.NavigateInstalled();
        }
        catch (Exception ex)
        {
            Log.Error("Uninstall failed", ex);
            Dialogs.ShowMessage("卸载失败", ex.Message);
            StatusLine = "卸载失败";
            PrimaryEnabled = true;
            SecondaryEnabled = true;
        }
        finally
        {
            IsWorking = false;
        }
    }

    public async Task SecondaryActionAsync()
    {
        if (IsUpdating)
        {
            CancelUpdate();
            return;
        }
        if (!SecondaryEnabled) return;
        var oldLabel = SecondaryButtonText;
        SecondaryEnabled = false;
        SecondaryButtonText = "正在启动...";
        StatusLine = "正在启动...";
        var provider = _shell.Context.Provider;
        var element = Element;
        try
        {
            await Task.Run(() =>
            {
                provider.Launch(element, chunk =>
                {
                    if (chunk == "__FUSE_REQUIRED__")
                    {
                        Dispatcher.UIThread.Post(() => Dialogs.ShowMessage("需要 FUSE",
                            "AppImages require FUSE to run. You might still be able to run it with --appimage-extract-and-run in the command line arguments.\n\nhttps://github.com/AppImage/AppImageKit/wiki/FUSE"));
                    }
                });
            });
            await Task.Delay(2200);
            SecondaryButtonText = oldLabel;
            SecondaryEnabled = true;
            StatusLine = "";
        }
        catch (Exception ex)
        {
            Log.Error("Launch failed", ex);
            Dialogs.ShowMessage("启动失败", ex is InternalError ie ? ie.UserMessage : ex.Message);
            SecondaryButtonText = oldLabel;
            SecondaryEnabled = true;
            StatusLine = "";
        }
    }

    public async Task StartUpdateAsync()
    {
        if (IsUpdating) return;
        var coordinator = _shell.Coordinator;
        if (coordinator.IsBatchRunning)
        {
            Dialogs.ShowMessage("更新任务正在进行", "已有更新任务正在后台执行，请在“更新中心”查看进度或取消当前任务。");
            return;
        }
        var manager = _updateManager;
        if (manager is null) return;

        var provider = _shell.Context.Provider;
        var element = Element;
        if (await Task.Run(() => provider.IsAppRunning(element)))
        {
            Dialogs.ShowMessage("无法更新", $"{element.Name} 正在运行，请在更新前关闭它。");
            return;
        }

        _updatingElement = element;
        coordinator.BatchItemProgressChanged += OnCoordinatorItemProgress;
        coordinator.BatchCompleted += OnCoordinatorBatchCompleted;

        IsUpdating = true;
        IsWorking = true;
        ShowUpdateButton = true;
        UpdateButtonEnabled = false;
        UpdateButtonText = "更新中...";
        ShowUpdateProgress = true;
        UpdateProgress = 0;
        UpdateProgressText = "正在准备下载...";
        PrimaryEnabled = false;
        SecondaryEnabled = false;
        StatusLine = "正在更新...";

        if (!coordinator.TryStartSingle(element))
        {
            UnsubscribeCoordinator();
            _updatingElement = null;
            FinishUpdateFailedMessage("已有更新任务正在进行，请稍后重试");
        }
    }

    private void UnsubscribeCoordinator()
    {
        var coordinator = _shell.Coordinator;
        coordinator.BatchItemProgressChanged -= OnCoordinatorItemProgress;
        coordinator.BatchCompleted -= OnCoordinatorBatchCompleted;
    }

    private void OnCoordinatorItemProgress(UpdateItemProgress progress)
    {
        if (!IsUpdating || _updatingElement is null || !ReferenceEquals(progress.Element, _updatingElement)) return;
        if (progress.State == UpdateItemState.Downloading)
        {
            UpdateProgress = progress.Fraction;
            UpdateProgressText = FormatDownloadProgress(new DownloadProgress(
                progress.BytesReceived, progress.TotalBytes, progress.BytesPerSecond));
        }
        else if (progress.State == UpdateItemState.WaitingForUser)
        {
            UpdateProgress = 1;
            UpdateProgressText = "更新已下载，应用正在运行，等待关闭后安装...";
        }
        else if (progress.State == UpdateItemState.Installing)
        {
            UpdateProgress = 1;
            UpdateProgressText = "正在安装更新...";
        }
    }

    private void OnCoordinatorBatchCompleted(ActiveBatch batch)
    {
        var element = _updatingElement;
        if (element is null || !batch.Elements.Any(e => ReferenceEquals(e, element))) return;
        var progress = batch.FindProgress(element);
        UnsubscribeCoordinator();
        _updatingElement = null;

        if (progress is null)
        {
            FinishUpdateFailedMessage("更新失败：未找到更新任务状态");
            return;
        }

        switch (progress.State)
        {
            case UpdateItemState.Done when progress.Result is not null:
                FinishUpdateSuccess(progress.Result);
                break;
            case UpdateItemState.Failed:
                FinishUpdateFailedMessage(progress.ErrorMessage ?? "未知错误");
                break;
            default:
                FinishUpdateCancelled();
                break;
        }
    }

    private static string FormatDownloadProgress(DownloadProgress p)
    {
        var percent = p.TotalBytes > 0 ? p.Fraction * 100 : 0;
        var parts = new List<string>();
        if (p.TotalBytes > 0)
            parts.Add($"{percent:0}% · {UiFormat.Size(p.BytesReceived)} / {UiFormat.Size(p.TotalBytes)}");
        else
            parts.Add($"已下载 {UiFormat.Size(p.BytesReceived)}");
        if (p.BytesPerSecond > 0) parts.Add(UiFormat.Speed(p.BytesPerSecond));
        return string.Join(" · ", parts);
    }

    private void FinishUpdateSuccess(AppImageElement result)
    {
        Element = result;
        IsUpdating = false;
        IsWorking = false;
        ShowUpdateProgress = false;
        UpdateProgress = 0;
        UpdateButtonText = "更新";
        UpdateButtonEnabled = false;
        ShowUpdateButton = false;
        UpdateStatusText = "更新完成";
        StatusLine = "更新完成";
        PrimaryEnabled = true;
        _shell.SetStatus($"{Element.Name} 更新完成");
        _ = RefreshAfterInstallAsync();
    }

    private void FinishUpdateCancelled()
    {
        IsUpdating = false;
        IsWorking = false;
        ShowUpdateProgress = false;
        UpdateButtonText = "更新";
        UpdateButtonEnabled = true;
        UpdateStatusText = "更新已取消";
        StatusLine = "已取消更新";
        PrimaryEnabled = true;
        SecondaryEnabled = !(Element.DesktopEntry?.Terminal == true);
    }

    private void FinishUpdateFailedMessage(string message)
    {
        IsUpdating = false;
        IsWorking = false;
        ShowUpdateProgress = false;
        UpdateButtonText = "更新";
        UpdateButtonEnabled = true;
        UpdateStatusText = "更新失败";
        StatusLine = "更新失败: " + message;
        PrimaryEnabled = true;
        SecondaryEnabled = !(Element.DesktopEntry?.Terminal == true);
        if (ReferenceEquals(_shell.CurrentPage, this))
            Dialogs.ShowMessage("更新失败", message);
        else
            Log.Warn($"{Name} 更新失败: {message}");
    }

    public void CancelUpdate()
    {
        if (!IsUpdating) return;
        _shell.Coordinator.CancelBatch();
        StatusLine = "正在取消更新...";
    }

    public async Task RefreshMetadataAsync()
    {
        if (IsWorking || Element.InstalledStatus != InstalledStatus.Installed) return;
        IsWorking = true;
        StatusLine = "正在刷新元数据...";
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            await Task.Run(() => provider.ReloadMetadata(element));
            var iconPath = await Task.Run(() => provider.GetIconPath(element));
            if (!string.IsNullOrEmpty(iconPath)) Icon = IconService.Load(iconPath);
            UpdateUiFromElement(preservePills: false, appType: provider.GetAppImageType(element));
            BuildEnvVars();
            _shell.Coordinator.Invalidate(Element);
            InitManagerSelection();
            StatusLine = "元数据已刷新";
            _shell.SetStatus("元数据已刷新");
        }
        catch (Exception ex)
        {
            Log.Error("Reload metadata failed", ex);
            Dialogs.ShowMessage("刷新元数据失败", ex is InternalError ie ? ie.UserMessage : ex.Message);
            StatusLine = "刷新失败";
        }
        finally
        {
            IsWorking = false;
        }
    }

    // ------------------------------------------------------------------
    // Environment / args / website
    // ------------------------------------------------------------------

    public void AddEnvVar()
    {
        EnvVars.Add(new EnvVarViewModel());
        EnvStatus = "";
    }

    public async Task DeleteEnvVarAsync(EnvVarViewModel item)
    {
        EnvVars.Remove(item);
        await SaveEnvVarsAsync();
    }

    public async Task SaveEnvVarsAsync()
    {
        var list = new List<string>();
        foreach (var kv in EnvVars)
        {
            var key = (kv.Key ?? "").Trim();
            if (key.Length == 0) continue;
            list.Add($"{key}={ShellWords.Quote(kv.Value ?? "")}");
        }
        Element.EnvVariables = list;
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            await Task.Run(() => provider.UpdateDesktopFile(element));
            EnvStatus = "已保存";
            _shell.SetStatus("环境变量已保存");
        }
        catch (Exception ex)
        {
            Dialogs.ShowMessage("保存环境变量失败", ex.Message);
            EnvStatus = "保存失败";
        }
    }

    public async Task SaveExecArgsAsync()
    {
        var text = (ExecArgs ?? "").Replace("\n", "");
        try
        {
            var provider = _shell.Context.Provider;
            var element = Element;
            await Task.Run(() => provider.UpdateExecArguments(element, text));
            ExecArgs = text;
            StatusLine = "启动参数已保存";
            _shell.SetStatus("启动参数已保存");
        }
        catch (Exception ex)
        {
            Dialogs.ShowMessage("保存启动参数失败", ex.Message);
        }
    }

    public async Task SaveWebsiteAsync()
    {
        var text = (Website ?? "").Trim();
        if (text.Length > 0 &&
            !(text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
              text.StartsWith("https://", StringComparison.OrdinalIgnoreCase)))
        {
            WebsiteStatus = "请输入有效的 http/https 地址";
            return;
        }
        var config = _shell.Context.Config.GetAppConfig(Element.FilePath);
        config["website"] = text;
        _shell.Context.Config.SetAppConfig(Element, config);
        WebsiteStatus = "已保存";
        _shell.SetStatus("网站已保存");
        await Task.CompletedTask;
    }

    public void OpenFolder()
    {
        try
        {
            var dir = Path.GetDirectoryName(Element.FilePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir) && ProcessRunner.FindOnPath("xdg-open") is not null)
                ProcessRunner.StartDetached(["xdg-open", dir]);
        }
        catch (Exception ex)
        {
            Log.Warn("Open folder failed: " + ex.Message);
        }
    }

    public void OpenWebsite()
    {
        try
        {
            var text = (Website ?? "").Trim();
            if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                if (ProcessRunner.FindOnPath("xdg-open") is not null)
                    ProcessRunner.StartDetached(["xdg-open", text]);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Open website failed: " + ex.Message);
        }
    }
}
