using System.Text.Json;
using System.Text.Json.Serialization;
using Gearlever.Core.Services;

namespace Gearlever.Core.Services;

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

    // Extensions added by Gear Lever .NET
    [JsonPropertyName("proxy_mode")] public string ProxyMode { get; set; } = "system";
    [JsonPropertyName("proxy_url")] public string ProxyUrl { get; set; } = "";
    [JsonPropertyName("download_concurrency")] public int DownloadConcurrency { get; set; } = 3;
    [JsonPropertyName("show_download_speed")] public bool ShowDownloadSpeed { get; set; } = true;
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
/// Settings compatible with the GSettings schema it.mijorus.gearlever. Standard keys are read from
/// and mirrored to gsettings when the schema is installed; a JSON file stores the .NET-only
/// extensions (proxy, download concurrency) and acts as a fallback when gsettings is unavailable.
/// </summary>
public sealed class SettingsStore
{
    private static readonly (string Key, string GKey)[] BoolKeys =
    [
        (nameof(AppSettings.MoveAppImageOnIntegration), "move-appimage-on-integration"),
        (nameof(AppSettings.ExecAsNameForTerminalApps), "exec-as-name-for-terminal-apps"),
        (nameof(AppSettings.DebugLogs), "debug-logs"),
        (nameof(AppSettings.FirstRun), "first-run"),
        (nameof(AppSettings.ManageFilesOutsideDefaultFolder), "manage-files-outside-default-folder"),
        (nameof(AppSettings.IsMaximized), "is-maximized"),
        (nameof(AppSettings.FetchUpdatesInBackground), "fetch-updates-in-background"),
        (nameof(AppSettings.PreviewMinimalUi), "preview-minimal-ui"),
        (nameof(AppSettings.BlockUnsafeExtractor), "block-unsafe-extractor"),
    ];

    private readonly AppPaths _paths;
    private readonly object _gate = new();
    private readonly bool _gsettingsAvailable;
    private AppSettings _settings = new();

    public SettingsStore(AppPaths paths)
    {
        _paths = paths;
        _gsettingsAvailable = DetectGSettings();
        Load();
    }

    public AppPaths Paths => _paths;
    public AppSettings Current => _settings;

    private static bool DetectGSettings()
    {
        try
        {
            if (ProcessRunner.FindOnPath("gsettings") is null) return false;
            var result = ProcessRunner.Run(["gsettings", "list-schemas"], timeoutMs: 3000);
            return result.ExitCode == 0 &&
                   result.StdOut.Split('\n').Any(l => l.Trim() == AppPaths.AppId);
        }
        catch
        {
            return false;
        }
    }

    private void Load()
    {
        lock (_gate)
        {
            var defaults = new AppSettings();
            AppSettings? own = null;
            if (File.Exists(_paths.NetSettingsFile))
            {
                try
                {
                    own = JsonSerializer.Deserialize(File.ReadAllText(_paths.NetSettingsFile),
                        SettingsJsonContext.Default.AppSettings);
                }
                catch (Exception ex)
                {
                    Log.Warn("Could not parse settings file: " + ex.Message);
                }
            }

            var result = own ?? new AppSettings();
            if (own is null && !_gsettingsAvailable && File.Exists(_paths.LegacySettingsJson))
                ApplyLegacySettingsJson(result, _paths.LegacySettingsJson);

            if (_gsettingsAvailable)
                ReadGSettings(result);

            // Extensions fall back to defaults if own file is absent.
            if (own is null)
            {
                result.ProxyMode = defaults.ProxyMode;
                result.ProxyUrl = defaults.ProxyUrl;
                result.DownloadConcurrency = defaults.DownloadConcurrency;
                result.ShowDownloadSpeed = defaults.ShowDownloadSpeed;
            }

            if (result.DownloadConcurrency is < 1 or > 16) result.DownloadConcurrency = 3;
            if (string.IsNullOrWhiteSpace(result.AppImagesDefaultFolder))
                result.AppImagesDefaultFolder = "~/AppImages";
            _settings = result;
        }
    }

    private void ApplyLegacySettingsJson(AppSettings target, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.TryGetProperty("fetch-updates-in-background", out var bg))
                target.FetchUpdatesInBackground = bg.ValueKind == JsonValueKind.True;
            if (root.TryGetProperty("move-appimage-on-integration", out var mv))
                target.MoveAppImageOnIntegration = mv.ValueKind == JsonValueKind.True;
            if (root.TryGetProperty("exec-as-name-for-terminal-apps", out var ex))
                target.ExecAsNameForTerminalApps = ex.ValueKind == JsonValueKind.True;
            if (root.TryGetProperty("preview-minimal-ui", out var pm))
                target.PreviewMinimalUi = pm.ValueKind == JsonValueKind.True;
        }
        catch (Exception ex)
        {
            Log.Warn("Legacy settings.json migration skipped: " + ex.Message);
        }
    }

    private void ReadGSettings(AppSettings target)
    {
        try
        {
            var folder = GGet("appimages-default-folder");
            if (!string.IsNullOrEmpty(folder)) target.AppImagesDefaultFolder = folder;
            foreach (var (prop, gkey) in BoolKeys)
            {
                var raw = GGet(gkey);
                if (raw is "true" or "false")
                {
                    var value = raw == "true";
                    switch (prop)
                    {
                        case nameof(AppSettings.MoveAppImageOnIntegration): target.MoveAppImageOnIntegration = value; break;
                        case nameof(AppSettings.ExecAsNameForTerminalApps): target.ExecAsNameForTerminalApps = value; break;
                        case nameof(AppSettings.DebugLogs): target.DebugLogs = value; break;
                        case nameof(AppSettings.FirstRun): target.FirstRun = value; break;
                        case nameof(AppSettings.ManageFilesOutsideDefaultFolder): target.ManageFilesOutsideDefaultFolder = value; break;
                        case nameof(AppSettings.IsMaximized): target.IsMaximized = value; break;
                        case nameof(AppSettings.FetchUpdatesInBackground): target.FetchUpdatesInBackground = value; break;
                        case nameof(AppSettings.PreviewMinimalUi): target.PreviewMinimalUi = value; break;
                        case nameof(AppSettings.BlockUnsafeExtractor): target.BlockUnsafeExtractor = value; break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("gsettings read failed: " + ex.Message);
        }
    }

    private static string? GGet(string key)
    {
        try
        {
            var r = ProcessRunner.Run(["gsettings", "get", AppPaths.AppId, key], timeoutMs: 2000);
            if (r.ExitCode != 0) return null;
            var s = r.StdOut.Trim();
            if (s.StartsWith("'") && s.EndsWith("'") && s.Length >= 2)
                s = s[1..^1].Replace("\\'", "'").Replace("\\\\", "\\");
            return s;
        }
        catch
        {
            return null;
        }
    }

    private static void GSet(string key, string value)
    {
        try
        {
            ProcessRunner.Run(["gsettings", "set", AppPaths.AppId, key, value], timeoutMs: 2000);
        }
        catch
        {
            // ignore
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

            if (_gsettingsAvailable)
            {
                GSet("appimages-default-folder", "'" + _settings.AppImagesDefaultFolder.Replace("'", "\\'") + "'");
                foreach (var (prop, gkey) in BoolKeys)
                {
                    bool value = prop switch
                    {
                        nameof(AppSettings.MoveAppImageOnIntegration) => _settings.MoveAppImageOnIntegration,
                        nameof(AppSettings.ExecAsNameForTerminalApps) => _settings.ExecAsNameForTerminalApps,
                        nameof(AppSettings.DebugLogs) => _settings.DebugLogs,
                        nameof(AppSettings.FirstRun) => _settings.FirstRun,
                        nameof(AppSettings.ManageFilesOutsideDefaultFolder) => _settings.ManageFilesOutsideDefaultFolder,
                        nameof(AppSettings.IsMaximized) => _settings.IsMaximized,
                        nameof(AppSettings.FetchUpdatesInBackground) => _settings.FetchUpdatesInBackground,
                        nameof(AppSettings.PreviewMinimalUi) => _settings.PreviewMinimalUi,
                        nameof(AppSettings.BlockUnsafeExtractor) => _settings.BlockUnsafeExtractor,
                        _ => false,
                    };
                    GSet(gkey, value ? "true" : "false");
                }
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
