using AppImageManage.Core.Config;
using AppImageManage.Core.Services;

namespace AppImageManage.Core.Models;

public enum InstalledStatus
{
    NotInstalled = 0,
    Installed = 1,
    Uninstalling = 3,
    Error = 4,
    Unknown = 5,
    Installing = 6,
    UpdateAvailable = 7,
    Updating = 8,
    PreparingUpdate = 9,
}

public enum AppImageUpdateLogic
{
    Replace,
    Keep,
}

public enum AppImageArchitecture
{
    Unknown,
    X86_64,
    Arm64,
}

public sealed class AppImageElement
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Provider { get; set; } = "AppImage";
    public InstalledStatus InstalledStatus { get; set; } = InstalledStatus.NotInstalled;
    public string FilePath { get; set; } = "";
    public bool Trusted { get; set; }
    public bool IsUpdatableFromUrl { get; set; }
    public List<string> EnvVariables { get; set; } = new();
    public string ExecArguments { get; set; } = "";
    public DesktopEntry? DesktopEntry { get; set; }
    public AppImageUpdateLogic? UpdateLogic { get; set; }
    public AppImageArchitecture? Architecture { get; set; }
    public AppImageElement? UpdatingFrom { get; set; }
    public string? Version { get; set; }
    public ExtractedAppImage? Extracted { get; set; }
    public bool? LocalFile { get; set; }
    public bool ExternalFolder { get; set; }
    public string? DesktopFilePath { get; set; }
    public long Size { get; set; }
    public string? UpdateId { get; set; }

    /// <summary>md5(FilePath) used as config section key.</summary>
    public string ConfigHash => AppPaths.Md5Hex(FilePath);
}

public sealed class ExtractedAppImage
{
    public string ExtractionFolder { get; set; } = "";
    public DesktopEntry? DesktopEntry { get; set; }
    public string AppImageFile { get; set; } = "";
    public string? DesktopFile { get; set; }
    public string? IconFile { get; set; }
    public string Md5 { get; set; } = "";
}

public sealed class AppUpdateElement
{
    public string Id { get; set; } = "";
    public string? Size { get; set; }
    public string? ToVersion { get; set; }
}

public readonly record struct DownloadProgress(long BytesReceived, long TotalBytes, double BytesPerSecond)
{
    public double Fraction => TotalBytes > 0 ? Math.Clamp((double)BytesReceived / TotalBytes, 0, 1) : 0;
}

public readonly record struct UpdateCheckResult(AppImageElement Element, bool? UpdateAvailable, string? Error);

public enum UpdateItemState
{
    Queued,
    Downloading,
    WaitingForUser,
    Installing,
    Done,
    Failed,
    Cancelled,
}

public sealed class UpdateItemProgress
{
    public AppImageElement Element { get; init; } = null!;
    public UpdateItemState State { get; set; }
    public double Fraction { get; set; }
    public long BytesReceived { get; set; }
    public long TotalBytes { get; set; }
    public double BytesPerSecond { get; set; }
    public string? ErrorMessage { get; set; }
    public AppImageElement? Result { get; set; }
}
