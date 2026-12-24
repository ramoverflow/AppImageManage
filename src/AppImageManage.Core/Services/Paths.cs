using System.Security.Cryptography;
using System.Text;

namespace AppImageManage.Core.Services;

/// <summary>
/// XDG aware paths. Everything is resolved lazily from environment variables so tests and
/// sandboxed runs can redirect HOME/XDG_* without touching the real user profile.
/// </summary>
public sealed class AppPaths
{
    public const string AppId = "io.github.appimagemanage";
    public const string AppName = "AppImageManage";

    public static bool IsFlatpak => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID"));

    public string Home => Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } h
        ? h
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    public string ConfigHome => Xdg("XDG_CONFIG_HOME", Path.Combine(Home, ".config"));
    // Inside Flatpak XDG_DATA_HOME points into ~/.var/app/...; desktop entries, icons and the
    // trash must live in the host's ~/.local/share so the host desktop environment sees them.
    public string DataHome => IsFlatpak
        ? Path.Combine(Home, ".local", "share")
        : Xdg("XDG_DATA_HOME", Path.Combine(Home, ".local", "share"));
    public string StateHome => Xdg("XDG_STATE_HOME", Path.Combine(Home, ".local", "state"));
    public string CacheHome => Xdg("XDG_CACHE_HOME", Path.Combine(Home, ".cache"));
    public string RuntimeHome => Xdg("XDG_RUNTIME_DIR", "");
    public string TempHome => Environment.GetEnvironmentVariable("TMPDIR") is { Length: > 0 } t
        ? t.TrimEnd('/')
        : "/tmp";

    public string IniConfigFile => Path.Combine(ConfigHome, "appimagemanage.conf");
    public string NetSettingsFile => Path.Combine(ConfigHome, "appimagemanage.json");
    public string DesktopDir => Path.Combine(DataHome, "applications");
    public string LocalShareDir => DataHome;
    public string TrashDir => Path.Combine(DataHome, "Trash");
    public string LogDir => Path.Combine(StateHome, AppName);
    public string LogFile => Path.Combine(LogDir, $"{AppName}.log");
    public string CacheDir => Path.Combine(CacheHome, AppId);

    /// <summary>Per-process temporary folder under TMPDIR.</summary>
    public string TmpRunDir { get; } = Path.Combine(
        Environment.GetEnvironmentVariable("TMPDIR") is { Length: > 0 } t ? t.TrimEnd('/') : "/tmp",
        "appimagemanage-" + RandomString(10));

    public string ExtractionFolder => Path.Combine(TmpRunDir, "appimages");
    public string DownloadFolder => Path.Combine(TmpRunDir, "downloads");

    private static string Xdg(string env, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(env);
        return !string.IsNullOrWhiteSpace(value) ? value : fallback;
    }

    private const string RandomAlphabet = "abcdxyzpqr123456789";

    public static string RandomString(int length = 10)
    {
        var span = new char[length];
        for (var i = 0; i < length; i++)
            span[i] = RandomAlphabet[RandomNumberGenerator.GetInt32(RandomAlphabet.Length)];
        return new string(span);
    }

    public static string Md5Hex(string text)
    {
        var bytes = MD5.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexStringLower(bytes);
    }

    public string ExpandHome(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        if (path == "~") return Home;
        if (path.StartsWith("~/", StringComparison.Ordinal))
            return Path.Combine(Home, path[2..]);
        return path;
    }

    public string CollapseHome(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        var home = Home.TrimEnd('/');
        if (path == home) return "~";
        if (path.StartsWith(home + "/", StringComparison.Ordinal))
            return "~" + path[home.Length..];
        return path;
    }
}
