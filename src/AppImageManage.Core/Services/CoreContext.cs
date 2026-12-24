using AppImageManage.Core.Config;
using AppImageManage.Core.Provider;

namespace AppImageManage.Core.Services;

/// <summary>
/// Shared application context: paths, settings, ini config, temporary folders and proxy policy.
/// One instance is created per process; CLI commands and GUI share the same state.
/// </summary>
public sealed class CoreContext
{
    private readonly object _tmpGate = new();
    private bool _tmpReady;

    public CoreContext(AppPaths? paths = null, ProxyConfig? proxyOverride = null)
    {
        Paths = paths ?? new AppPaths();
        Settings = new SettingsStore(Paths);
        Config = new ConfigStore(Paths.IniConfigFile);
        ProxyOverride = proxyOverride;
        TmpDir = Paths.TmpRunDir;
        ExtractionFolder = Paths.ExtractionFolder;
        DownloadFolder = Paths.DownloadFolder;
        Log.Initialize(Paths.LogFile, Settings.Current.DebugLogs);
        Provider = new AppImageProvider(this);
    }

    private CoreContext(
        AppPaths paths,
        SettingsStore settings,
        ConfigStore config,
        ProxyConfig proxy,
        AppSettings settingsSnapshot,
        string tmpDir,
        string extractionFolder,
        string downloadFolder)
    {
        Paths = paths;
        Settings = settings;
        Config = config;
        ProxyOverride = proxy;
        SettingsOverride = settingsSnapshot;
        TmpDir = tmpDir;
        ExtractionFolder = extractionFolder;
        DownloadFolder = downloadFolder;
        _tmpReady = true;
        Provider = new AppImageProvider(this);
    }

    /// <summary>
    /// Creates a context for one operation (e.g. an update batch) with a frozen settings snapshot
    /// and fixed proxy policy. Shares paths, config, temporary folders and the global install lock
    /// with the parent context, so concurrent UI operations are never affected by batch options.
    /// </summary>
    public CoreContext ForkForOperation(ProxyConfig proxy, AppSettings settingsSnapshot) => new(
        Paths,
        Settings,
        Config,
        proxy,
        settingsSnapshot,
        TmpDir,
        ExtractionFolder,
        DownloadFolder);

    public AppPaths Paths { get; }
    public SettingsStore Settings { get; }
    public ConfigStore Config { get; }
    public AppImageProvider Provider { get; }
    public ProxyConfig? ProxyOverride { get; set; }
    public AppSettings? SettingsOverride { get; }

    public string TmpDir { get; }
    public string ExtractionFolder { get; }
    public string DownloadFolder { get; }

    public AppSettings EffectiveSettings => SettingsOverride ?? Settings.Current;
    public ProxyConfig EffectiveProxy => ProxyOverride ?? Settings.GetProxyConfig();

    public HttpClient CreateHttpClient() => HttpNetwork.CreateClient(EffectiveProxy);

    public void EnsureTmpDirs()
    {
        lock (_tmpGate)
        {
            if (_tmpReady) return;
            Directory.CreateDirectory(TmpDir);
            Directory.CreateDirectory(ExtractionFolder);
            Directory.CreateDirectory(DownloadFolder);
            _tmpReady = true;
        }
    }

    public void CleanupTmp()
    {
        try
        {
            if (Directory.Exists(TmpDir)) Directory.Delete(TmpDir, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Debug("Temporary folder cleanup failed: " + ex.Message);
        }
    }
}
