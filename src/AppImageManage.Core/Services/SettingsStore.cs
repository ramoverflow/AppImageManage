using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppImageManage.Core.Services;

public sealed class AppSettings
{
    [JsonPropertyName("appimages_default_folder")] public string AppImagesDefaultFolder { get; set; } = "~/AppImages";
    [JsonPropertyName("move_appimage_on_integration")] public bool MoveAppImageOnIntegration { get; set; } = true;
    [JsonPropertyName("exec_as_name_for_terminal_apps")] public bool ExecAsNameForTerminalApps { get; set; } = false;
    [JsonPropertyName("debug_logs")] public bool DebugLogs { get; set; } = false;
    [JsonPropertyName("first_run")] public bool FirstRun { get; set; } = true;
    [JsonPropertyName("manage_files_outside_default_folder")] public bool ManageFilesOutsideDefaultFolder { get; set; } = true;
    [JsonPropertyName("is_maximized")] public bool IsMaximized { get; set; } = false;
    [JsonPropertyName("fetch_updates_in_background")] public bool FetchUpdatesInBackground { get; set; } = false;
    [JsonPropertyName("preview_minimal_ui")] public bool PreviewMinimalUi { get; set; } = true;
    [JsonPropertyName("block_unsafe_extractor")] public bool BlockUnsafeExtractor { get; set; } = true;
    [JsonPropertyName("proxy_mode")] public string ProxyMode { get; set; } = "system";
    [JsonPropertyName("proxy_url")] public string ProxyUrl { get; set; } = "";
    [JsonPropertyName("download_concurrency")] public int DownloadConcurrency { get; set; } = 3;
    [JsonPropertyName("show_download_speed")] public bool ShowDownloadSpeed { get; set; } = true;

    public AppSettings Clone() => new()
    {
        AppImagesDefaultFolder = AppImagesDefaultFolder,
        MoveAppImageOnIntegration = MoveAppImageOnIntegration,
        ExecAsNameForTerminalApps = ExecAsNameForTerminalApps,
        DebugLogs = DebugLogs,
        FirstRun = FirstRun,
        ManageFilesOutsideDefaultFolder = ManageFilesOutsideDefaultFolder,
        IsMaximized = IsMaximized,
        FetchUpdatesInBackground = FetchUpdatesInBackground,
        PreviewMinimalUi = PreviewMinimalUi,
        BlockUnsafeExtractor = BlockUnsafeExtractor,
        ProxyMode = ProxyMode,
        ProxyUrl = ProxyUrl,
        DownloadConcurrency = DownloadConcurrency,
        ShowDownloadSpeed = ShowDownloadSpeed,
    };
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext
{
}

public sealed record ProxyConfig(string Mode, string Url)
{
    public bool IsCustom => string.Equals(Mode, "custom", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(Url);
    public bool IsNone => string.Equals(Mode, "none", StringComparison.OrdinalIgnoreCase);

    public static ProxyConfig ParseOverride(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return new ProxyConfig("system", "");
        var v = value.Trim();
        if (v.Equals("none", StringComparison.OrdinalIgnoreCase) || v.Equals("off", StringComparison.OrdinalIgnoreCase))
            return new ProxyConfig("none", "");
        if (v.Equals("system", StringComparison.OrdinalIgnoreCase) || v.Equals("default", StringComparison.OrdinalIgnoreCase))
            return new ProxyConfig("system", "");
        return new ProxyConfig("custom", v);
    }

    public string DisplayText => Mode switch
    {
        "none" => "direct",
        "custom" when IsCustom => Url,
        "custom" => "custom (not configured)",
        _ => "system",
    };
}

/// <summary>
/// Application settings stored in ~/.config/appimagemanage.json.
/// </summary>
public sealed class SettingsStore
{
    private readonly AppPaths _paths;
    private readonly object _gate = new();
    private AppSettings _settings = new();

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
        Load();
    }

    public AppPaths Paths => _paths;
    public AppSettings Current => _settings;

    private void Load()
    {
        lock (_gate)
        {
            if (!File.Exists(_paths.NetSettingsFile))
            {
                _settings = new AppSettings();
                return;
            }

            try
            {
                var loaded = JsonSerializer.Deserialize(File.ReadAllText(_paths.NetSettingsFile),
                    SettingsJsonContext.Default.AppSettings);
                _settings = loaded ?? new AppSettings();
            }
            catch (Exception ex)
            {
                Log.Warn("Could not parse settings file: " + ex.Message);
                _settings = new AppSettings();
            }

            if (_settings.DownloadConcurrency is < 1 or > 16) _settings.DownloadConcurrency = 3;
            if (string.IsNullOrWhiteSpace(_settings.AppImagesDefaultFolder))
                _settings.AppImagesDefaultFolder = "~/AppImages";
        }
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_paths.ConfigHome);
                var tmp = _paths.NetSettingsFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_settings, SettingsJsonContext.Default.AppSettings));
                File.Move(tmp, _paths.NetSettingsFile, overwrite: true);
            }
            catch (Exception ex)
            {
                Log.Error("Failed to save settings", ex);
            }
        }
    }

    public string DefaultFolderPath => _paths.ExpandHome(_settings.AppImagesDefaultFolder);

    public ProxyConfig GetProxyConfig() => new(_settings.ProxyMode, _settings.ProxyUrl);

    public void Update(Action<AppSettings> mutate)
    {
        mutate(_settings);
        if (_settings.DownloadConcurrency is < 1 or > 16) _settings.DownloadConcurrency = 3;
        Save();
    }
}
