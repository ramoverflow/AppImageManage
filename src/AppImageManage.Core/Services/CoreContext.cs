using AppImageManage.Core.Config;
using AppImageManage.Core.Provider;
using AppImageManage.Core.Services;

namespace AppImageManage.Core;

/// <summary>
/// Shared application context: paths, settings, ini config, temporary folders and proxy policy.
/// One instance is created per process; CLI commands and GUI share the same compatible state.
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
        Log.Initialize(Paths.LogFile, Settings.Current.DebugLogs);
        Provider = new AppImageProvider(this);
    }

    public AppPaths Paths { get; }
    public SettingsStore Settings { get; }
    public ConfigStore Config { get; }
    public AppImageProvider Provider { get; }
    public ProxyConfig? ProxyOverride { get; set; }

    public string TmpDir => Paths.TmpRunDir;
    public string ExtractionFolder => Paths.ExtractionFolder;
    public string DownloadFolder => Paths.DownloadFolder;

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
