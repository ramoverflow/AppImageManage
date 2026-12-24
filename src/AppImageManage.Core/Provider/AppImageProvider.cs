using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AppImageManage.Core.Models;
using AppImageManage.Core.Security;
using AppImageManage.Core.Services;
using AppImageManage.Core.Util;

namespace AppImageManage.Core.Provider;

public sealed class AppImageProvider
{
    public const string ProviderName = "AppImage";
    private const string V2DetectorString = "AppImages require FUSE to run.";

    private static readonly string[] SupportedMimes =
    [
        "application/x-iso9660-appimage",
        "application/vnd.appimage",
        "application/x-appimage",
        "application/vnd.efi.iso",
    ];

    private static readonly Regex DesktopSectionRegex = new(
        @"\[Desktop Entry\][\s\S]*?(?=\n\[)", RegexOptions.Multiline | RegexOptions.Compiled);

    private static readonly Regex SpecialCharsRegex = new(@"[^\w\._]+", RegexOptions.Compiled);
    private static readonly Regex AppImageExtRegex = new(@"\.appimage$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly CoreContext _ctx;
    private readonly AppPaths _paths;
    private static readonly object InstallGate = new();

    public AppImageProvider(CoreContext ctx)
    {
        _ctx = ctx;
        _paths = ctx.Paths;
        Log.Info("Activating AppImage provider");
    }

    public string Name => ProviderName;
    public string UserDesktopFilesPath => _paths.DesktopDir;
    public string UserLocalSharePath => _paths.LocalShareDir;
    public string ExtractionFolder => _ctx.ExtractionFolder;

    // ---------------------------------------------------------------------
    // Content type helpers
    // ---------------------------------------------------------------------

    public bool CanInstallFile(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        if (!IsRegularFile(path)) return false;

        if (ElfUtil.HasAppImageMagic(path)) return true;

        // Type 1 images and ISO hybrids may not have AI\x02 magic; ask file(1) as a fallback.
        try
        {
            if (ProcessRunner.FindOnPath("file") is not null)
            {
                var result = ProcessRunner.Run(["file", "--brief", "--mime-type", path], timeoutMs: 5000);
                if (result.ExitCode == 0)
                {
                    var mime = result.StdOut.Trim().Split(';')[0].Trim();
                    if (SupportedMimes.Contains(mime, StringComparer.OrdinalIgnoreCase)) return true;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Content type detection failed: " + ex.Message);
        }
        return false;
    }

    private static bool IsRegularFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && (info.Attributes & FileAttributes.Directory) == 0;
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Installed apps
    // ---------------------------------------------------------------------

    public List<AppImageElement> ListInstalled()
    {
        var output = new List<AppImageElement>();
        if (!Directory.Exists(UserDesktopFilesPath)) return output;

        var defaultFolder = DefaultDestinationPath();
        var manageOutside = _ctx.EffectiveSettings.ManageFilesOutsideDefaultFolder;

        foreach (var desktopPath in Directory.EnumerateFiles(UserDesktopFilesPath))
        {
            try
            {
                if (!DesktopEntry.LooksLikeDesktopFile(desktopPath)) continue;
                var entry = DesktopEntry.FromFile(desktopPath);
                if (!entry.IsValid) continue;

                var execLocation = entry.TryExec;
                if (string.IsNullOrEmpty(execLocation) || !File.Exists(execLocation)) continue;

                var inDefaultFolder = File.Exists(Path.Combine(defaultFolder, Path.GetFileName(execLocation)));
                var execInFolder = manageOutside || inDefaultFolder;
                if (!execInFolder || !CanInstallFile(execLocation)) continue;

                var parsed = ExtractTerminalArguments(entry.Exec);
                var fileInfo = new FileInfo(execLocation);
                var version = entry.Get("X-AppImage-Version");

                output.Add(new AppImageElement
                {
                    Name = entry.Name,
                    DesktopFilePath = desktopPath,
                    Description = entry.Comment,
                    Version = string.IsNullOrEmpty(version) ? null : version,
                    InstalledStatus = InstalledStatus.Installed,
                    FilePath = execLocation,
                    Provider = Name,
                    DesktopEntry = entry,
                    Trusted = true,
                    ExternalFolder = !inDefaultFolder,
                    ExecArguments = string.Join(' ', parsed.Arguments),
                    EnvVariables = parsed.EnvVars,
                    Size = fileInfo.Length,
                    Architecture = null,
                });
            }
            catch (Exception ex)
            {
                Log.Warn($"Skipping desktop file {desktopPath}: {ex.Message}");
            }
        }

        return output;
    }

    private static string BaseAppName(string? name) =>
        Regex.Replace(name ?? "", @"\s+\([^)]*\)$", "").Trim();

    /// <summary>Finds an already integrated application that represents the same app name.</summary>
    public AppImageElement? FindInstalledByName(AppImageElement el)
    {
        var target = BaseAppName(el.Name);
        foreach (var installed in ListInstalled())
        {
            if (installed.Name == el.Name) return installed;
            if (BaseAppName(installed.Name) == target && target.Length > 0) return installed;
            var appImageName = installed.DesktopEntry?.Get("X-AppImage-Name");
            if (!string.IsNullOrEmpty(appImageName) &&
                (appImageName == el.Name || BaseAppName(appImageName) == target))
                return installed;
        }
        return null;
    }

    public bool IsInstalled(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return false;
        var folder = DefaultDestinationPath();
        if (!Directory.Exists(folder) || !File.Exists(el.FilePath)) return false;

        try
        {
            foreach (var candidate in Directory.EnumerateFiles(folder))
            {
                if (!CanInstallFile(candidate)) continue;
                if (FilesEqual(candidate, el.FilePath))
                {
                    el.FilePath = candidate;
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("is_installed failed: " + ex.Message);
        }
        return false;
    }

    public static bool FilesEqual(string a, string b)
    {
        try
        {
            var fa = new FileInfo(a);
            var fb = new FileInfo(b);
            if (!fa.Exists || !fb.Exists) return false;
            if (fa.Length != fb.Length) return false;

            using var sa = fa.OpenRead();
            using var sb = fb.OpenRead();
            Span<byte> ba = stackalloc byte[65536];
            Span<byte> bb = stackalloc byte[65536];
            while (true)
            {
                var ra = sa.ReadAtLeast(ba, ba.Length, throwOnEndOfStream: false);
                var rb = sb.ReadAtLeast(bb, bb.Length, throwOnEndOfStream: false);
                if (ra != rb) return false;
                if (ra == 0) return true;
                if (!ba[..ra].SequenceEqual(bb[..rb])) return false;
            }
        }
        catch
        {
            return false;
        }
    }

    // ---------------------------------------------------------------------
    // Icons / metadata
    // ---------------------------------------------------------------------

    /// <summary>Returns the best icon file path, extracting metadata if necessary.</summary>
    public string? GetIconPath(AppImageElement el)
    {
        var icon = el.DesktopEntry?.Icon;
        if (!string.IsNullOrEmpty(icon))
        {
            if (icon.Contains('/'))
            {
                var expanded = _paths.ExpandHome(icon);
                if (File.Exists(expanded)) return expanded;
            }
            else
            {
                var themed = FindThemedIcon(icon);
                if (themed is not null) return themed;
            }
        }

        try
        {
            var extracted = LoadAppImageMetadata(el);
            if (!string.IsNullOrEmpty(extracted.IconFile) && File.Exists(extracted.IconFile))
                return extracted.IconFile;
        }
        catch (Exception ex)
        {
            Log.Warn("Could not extract icon: " + ex.Message);
        }
        return null;
    }

    private string? FindThemedIcon(string iconName)
    {
        if (string.IsNullOrWhiteSpace(iconName)) return null;
        var clean = Regex.Replace(iconName, @"\.(png|svg)$", "", RegexOptions.IgnoreCase);
        string[] sizes = ["scalable", "512x512", "256x256", "128x128", "96x96", "64x64", "48x48"];
        string[] roots =
        [
            Path.Combine(_paths.DataHome, "icons", "hicolor"),
            "/usr/share/icons/hicolor",
            Path.Combine(_paths.Home, ".local", "share", "icons", "hicolor"),
            Path.Combine(DefaultDestinationPath(), ".icons"),
        ];
        foreach (var root in roots)
        {
            foreach (var size in sizes)
            {
                foreach (var ext in new[] { ".svg", ".png" })
                {
                    var candidate = size == "scalable" || root.EndsWith(".icons", StringComparison.Ordinal)
                        ? Path.Combine(root, clean + ext)
                        : Path.Combine(root, size, "apps", clean + ext);
                    if (File.Exists(candidate)) return candidate;
                }
            }
        }
        return null;
    }

    public string GetDescription(AppImageElement el) => el.DesktopEntry?.Comment ?? "";

    public void RefreshData(AppImageElement el)
    {
        if (el.DesktopEntry is not null)
            el.Name = el.DesktopEntry.Name;

        var extracted = LoadAppImageMetadata(el);
        if (extracted.DesktopEntry is not null)
        {
            el.Name = extracted.DesktopEntry.Name;
            var sourceEntry = el.InstalledStatus == InstalledStatus.Installed
                ? el.DesktopEntry ?? extracted.DesktopEntry
                : el.DesktopEntry ?? extracted.DesktopEntry;
            el.Version = sourceEntry.Get("X-AppImage-Version");
            if (string.IsNullOrEmpty(el.Version)) el.Version = null;
            if (string.IsNullOrEmpty(el.Description))
                el.Description = extracted.DesktopEntry.Comment;
        }
    }

    public void RefreshArch(AppImageElement el)
    {
        el.Architecture = GetElfArch(el);
    }

    public AppImageArchitecture GetElfArch(AppImageElement el)
    {
        var machine = ElfUtil.ReadMachine(el.FilePath);
        if (machine is 62 or 3) return AppImageArchitecture.X86_64;
        if (machine is 183 or 40) return AppImageArchitecture.Arm64;

        // Fallback to file(1) for unusual headers.
        try
        {
            if (ProcessRunner.FindOnPath("file") is not null)
            {
                var result = ProcessRunner.Run(["file", "--brief", el.FilePath], timeoutMs: 5000);
                var brief = result.StdOut.ToLowerInvariant();
                if (brief.Contains("aarch64") || brief.Contains(" arm "))
                    return AppImageArchitecture.Arm64;
                if (brief.Contains("x86-64") || brief.Contains("x86_64"))
                    return AppImageArchitecture.X86_64;
            }
        }
        catch
        {
            // ignore
        }
        return AppImageArchitecture.Unknown;
    }

    public static string CurrentSystemArchitecture =>
        RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x86_64",
            Architecture.Arm64 => "aarch64",
            Architecture.X86 => "i686",
            Architecture.Arm => "armv7l",
            _ => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
        };

    // ---------------------------------------------------------------------
    // Uninstall / run
    // ---------------------------------------------------------------------

    public void Uninstall(AppImageElement el, bool forceDelete = false, bool removeConfiguration = true)
    {
        Log.Info($"Removing {el.FilePath}");
        if (!string.IsNullOrEmpty(el.FilePath) && File.Exists(el.FilePath))
        {
            if (forceDelete)
            {
                File.Delete(el.FilePath);
            }
            else
            {
                try
                {
                    TrashFile(el.FilePath);
                }
                catch (Exception ex)
                {
                    Log.Warn($"Trashing {el.FilePath} failed, deleting it instead: {ex.Message}");
                    File.Delete(el.FilePath);
                }
            }
        }

        // Always use the recorded desktop file path; never rely on the extracted metadata copy.
        var desktopPath = el.DesktopFilePath;
        if (!string.IsNullOrEmpty(desktopPath) && File.Exists(desktopPath))
        {
            Log.Info($"Removing {desktopPath}");
            File.Delete(desktopPath);
        }

        var icon = el.DesktopEntry?.Icon;
        if (!string.IsNullOrEmpty(icon) && icon.Contains('/'))
        {
            var iconPath = _paths.ExpandHome(icon);
            if (File.Exists(iconPath))
            {
                try { File.Delete(iconPath); } catch (Exception ex) { Log.Warn("Icon removal failed: " + ex.Message); }
            }
        }

        el.InstalledStatus = InstalledStatus.NotInstalled;
        _ctx.Config.DeleteAppConfig(el);
        _ctx.Config.DeleteAppUpdateConfig(el);
    }

    /// <summary>Freedesktop.org trash implementation, compatible with file managers.</summary>
    public void TrashFile(string path)
    {
        var full = Path.GetFullPath(path);
        var name = Path.GetFileName(full);
        var filesDir = Path.Combine(_paths.TrashDir, "files");
        var infoDir = Path.Combine(_paths.TrashDir, "info");
        Directory.CreateDirectory(filesDir);
        Directory.CreateDirectory(infoDir);

        var candidate = name;
        var i = 1;
        while (File.Exists(Path.Combine(filesDir, candidate)) || Directory.Exists(Path.Combine(filesDir, candidate)))
        {
            candidate = $"{name}.{i}";
            i++;
        }

        var dest = Path.Combine(filesDir, candidate);
        try
        {
            File.Move(full, dest);
        }
        catch (IOException)
        {
            // Cross-device or permission issue: copy then delete.
            File.Copy(full, dest, overwrite: false);
            File.Delete(full);
        }

        var info = new StringBuilder();
        info.Append("[Trash Info]\n");
        info.Append("Path=").Append(Uri.EscapeDataString(full).Replace("%2F", "/")).Append('\n');
        info.Append("DeletionDate=").Append(DateTime.Now.ToString("yyyy-MM-dd'T'HH:mm:ss")).Append('\n');
        File.WriteAllText(Path.Combine(infoDir, candidate + ".trashinfo"), info.ToString(), new UTF8Encoding(false));
    }

    public void Launch(AppImageElement el, Action<string>? onOutput = null)
    {
        if (!el.Trusted)
        {
            el.Trusted = true;
        }
        try
        {
            SetTrusted(el);
        }
        catch (Exception ex)
        {
            Log.Warn("chmod failed before launch: " + ex.Message);
        }

        if (el.InstalledStatus == InstalledStatus.Installed)
        {
            if (ProcessRunner.FindOnPath("gtk-launch") is not null && !string.IsNullOrEmpty(el.DesktopFilePath))
            {
                var desktopName = Path.GetFileName(el.DesktopFilePath);
                LaunchProcess(["gtk-launch", desktopName], onOutput);
                return;
            }
            LaunchFromDesktopEntry(el, onOutput);
            return;
        }

        LaunchFilePath(el, onOutput);
    }

    public static bool IsNixOs()
    {
        try
        {
            var osRelease = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID"))
                ? "/run/host/os-release"
                : "/etc/os-release";
            return File.Exists(osRelease) &&
                   Regex.IsMatch(File.ReadAllText(osRelease), @"^NAME=NixOS$", RegexOptions.Multiline);
        }
        catch
        {
            return false;
        }
    }

    private static void RequireAppImageRun()
    {
        if (ProcessRunner.FindOnPath("appimage-run") is null)
            throw new InternalError("Running AppImages on NixOS requires appimage-run");
    }

    private void LaunchProcess(IReadOnlyList<string> command, Action<string>? onOutput)
    {
        var sb = new StringBuilder();
        void Sink(string chunk)
        {
            sb.Append(chunk);
            onOutput?.Invoke(chunk);
            if (sb.ToString().Contains(V2DetectorString, StringComparison.Ordinal))
            {
                onOutput?.Invoke("__FUSE_REQUIRED__");
                sb.Clear();
            }
        }
        ProcessRunner.StartDetached(command, redirectOutput: onOutput is not null, onOutput: onOutput is null ? null : Sink);
    }

    private void LaunchFromDesktopEntry(AppImageElement el, Action<string>? onOutput)
    {
        if (el.DesktopEntry is null) return;
        if (IsNixOs())
        {
            RequireAppImageRun();
            var tryExec = el.DesktopEntry.TryExec;
            LaunchProcess(["appimage-run", tryExec], onOutput);
            return;
        }

        var tokens = ShellWords.Split(el.DesktopEntry.Exec);
        while (tokens.Count > 0 && tokens[0] == "env") tokens.RemoveAt(0);
        while (tokens.Count > 0 && tokens[0].Contains('=') && !tokens[0].StartsWith('/')) tokens.RemoveAt(0);
        var filtered = FilterExecCodes(tokens);
        if (filtered.Count > 0) LaunchProcess(filtered, onOutput);
    }

    private void LaunchFilePath(AppImageElement el, Action<string>? onOutput)
    {
        if (IsNixOs())
        {
            RequireAppImageRun();
            LaunchProcess(["appimage-run", el.FilePath], onOutput);
            return;
        }

        var args = new List<string>();
        if (el.DesktopEntry is not null)
        {
            var tokens = ShellWords.Split(el.DesktopEntry.Exec);
            if (tokens.Count > 1) args.AddRange(FilterExecCodes(tokens.Skip(1).ToList()));
        }
        var command = new List<string> { el.FilePath };
        command.AddRange(args);
        LaunchProcess(command, onOutput);
    }

    private static readonly HashSet<string> ExecCodes = ["%f", "%F", "%u", "%U", "%i", "%c", "%k"];

    private static List<string> FilterExecCodes(List<string> tokens) =>
        tokens.Where(t => !ExecCodes.Contains(t)).ToList();

    private sealed record ProcessInfo(int Pid, int Ppid, string Exe);

    private static List<ProcessInfo> QueryProcesses(bool withParent)
    {
        var result = new List<ProcessInfo>();
        try
        {
            var format = withParent ? "pid=,ppid=,exe=" : "pid=,exe=";
            var run = ProcessRunner.Run(["ps", "-eo", format], host: true, timeoutMs: 10000);
            foreach (var raw in run.StdOut.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                var pos = 0;
                if (!TryReadToken(line, ref pos, out var pidText) || !int.TryParse(pidText, out var pid)) continue;
                var ppid = 0;
                if (withParent)
                {
                    if (!TryReadToken(line, ref pos, out var ppidText) || !int.TryParse(ppidText, out ppid)) continue;
                }
                while (pos < line.Length && char.IsWhiteSpace(line[pos])) pos++;
                if (pos >= line.Length) continue;
                var exe = line[pos..].TrimEnd();
                result.Add(new ProcessInfo(pid, ppid, exe));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("ps failed: " + ex.Message);
        }
        return result;
    }

    private static bool TryReadToken(string line, ref int pos, out string token)
    {
        while (pos < line.Length && char.IsWhiteSpace(line[pos])) pos++;
        var start = pos;
        while (pos < line.Length && !char.IsWhiteSpace(line[pos])) pos++;
        token = start < pos ? line[start..pos] : "";
        return token.Length > 0;
    }

    private List<int> GetRunningMainPids(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return new List<int>();
        return QueryProcesses(false)
            .Where(p => string.Equals(p.Exe, el.FilePath, StringComparison.Ordinal))
            .Select(p => p.Pid)
            .ToList();
    }

    private static HashSet<int> CollectProcessTree(List<ProcessInfo> all, IEnumerable<int> roots)
    {
        var tree = new HashSet<int>();
        var queue = new Queue<int>();
        foreach (var root in roots)
            if (tree.Add(root)) queue.Enqueue(root);

        var children = new Dictionary<int, List<int>>();
        foreach (var p in all)
        {
            if (!children.TryGetValue(p.Ppid, out var list))
            {
                list = new List<int>();
                children[p.Ppid] = list;
            }
            list.Add(p.Pid);
        }
        while (queue.Count > 0)
        {
            var pid = queue.Dequeue();
            if (!children.TryGetValue(pid, out var kids)) continue;
            foreach (var kid in kids)
                if (tree.Add(kid)) queue.Enqueue(kid);
        }
        return tree;
    }

    public bool IsAppRunning(AppImageElement el)
    {
        try
        {
            return GetRunningMainPids(el).Count > 0;
        }
        catch (Exception ex)
        {
            Log.Warn("ps failed: " + ex.Message);
            return false;
        }
    }

    private static void SendSignal(string signal, IEnumerable<int> pids)
    {
        var list = pids.Distinct().ToList();
        if (list.Count == 0) return;
        var args = new List<string> { "kill", "-" + signal };
        args.AddRange(list.Select(p => p.ToString()));
        Log.Info($"Sending SIG{signal} to processes: {string.Join(", ", list)}");
        try
        {
            if (ProcessRunner.FindOnPath("kill") is not null)
            {
                ProcessRunner.Run(args, host: true, timeoutMs: 5000);
            }
            else
            {
                foreach (var pid in list)
                {
                    try { Process.GetProcessById(pid).Kill(); } catch { /* ignore */ }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Sending signal failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Closes all processes belonging to the AppImage: sends SIGTERM first, waits for a graceful
    /// exit, then falls back to SIGKILL for any remaining processes. Returns true if the app is no
    /// longer running.
    /// </summary>
    public async Task<bool> CloseRunningAppAsync(AppImageElement el, CancellationToken ct = default, int gracefulTimeoutMs = 6000)
    {
        if (!IsAppRunning(el)) return true;

        var all = QueryProcesses(true);
        var roots = all.Where(p => string.Equals(p.Exe, el.FilePath, StringComparison.Ordinal))
            .Select(p => p.Pid).ToList();
        if (roots.Count == 0) return true;

        SendSignal("TERM", CollectProcessTree(all, roots));
        var deadline = DateTime.UtcNow.AddMilliseconds(gracefulTimeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsAppRunning(el)) return true;
            await Task.Delay(200, ct);
        }

        all = QueryProcesses(true);
        roots = all.Where(p => string.Equals(p.Exe, el.FilePath, StringComparison.Ordinal))
            .Select(p => p.Pid).ToList();
        if (roots.Count == 0) return true;
        SendSignal("KILL", CollectProcessTree(all, roots));

        var forceDeadline = DateTime.UtcNow.AddMilliseconds(2500);
        while (DateTime.UtcNow < forceDeadline)
        {
            ct.ThrowIfCancellationRequested();
            if (!IsAppRunning(el)) return true;
            await Task.Delay(100, ct);
        }
        return !IsAppRunning(el);
    }

    // ---------------------------------------------------------------------
    // Trust / desktop updates
    // ---------------------------------------------------------------------

    public void SetTrusted(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.FilePath) || !File.Exists(el.FilePath))
            throw new FileNotFoundException("AppImage file not found", el.FilePath);
        Log.Debug("Chmod file " + el.FilePath);
        File.SetUnixFileMode(el.FilePath,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
            UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
            UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        el.Trusted = true;
    }

    public void UpdateExecArguments(AppImageElement el, string argString)
    {
        argString = argString.Replace("\n", "");
        if (string.IsNullOrEmpty(el.DesktopFilePath))
            throw new InvalidOperationException("desktop_file_path not specified");

        var entry = DesktopEntry.FromFile(el.DesktopFilePath);
        var first = ShellWords.Split(entry.Exec).FirstOrDefault() ?? "";
        var command = $"{first} {argString}".TrimEnd();
        var content = File.ReadAllText(el.DesktopFilePath);
        content = Regex.Replace(content, @"^Exec=.*$", "Exec=" + EscapeExecLine(command), RegexOptions.Multiline);
        File.WriteAllText(el.DesktopFilePath, content, new UTF8Encoding(false));
        el.ExecArguments = argString;
        el.DesktopEntry = DesktopEntry.FromFile(el.DesktopFilePath);
    }

    private static string EscapeExecLine(string value) => value.Replace("\n", "\\n");

    public void UpdateDesktopFile(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.DesktopFilePath))
            throw new InvalidOperationException("desktop_file_path not specified");

        var entry = DesktopEntry.FromFile(el.DesktopFilePath);
        var tryExec = entry.TryExec;
        var execArgs = el.ExecArguments;
        var envVars = string.Join(' ', el.EnvVariables);
        if (!string.IsNullOrEmpty(execArgs)) execArgs = " " + execArgs;
        if (!string.IsNullOrEmpty(envVars)) envVars = "env " + envVars + " ";
        var command = envVars + ShellWords.Quote(tryExec) + execArgs;
        entry.Exec = command;
        entry.WriteFile(el.DesktopFilePath);
        el.DesktopEntry = DesktopEntry.FromFile(el.DesktopFilePath);
    }

    // ---------------------------------------------------------------------
    // Install / update
    // ---------------------------------------------------------------------

    public AppImageElement InstallFile(AppImageElement el)
    {
        lock (InstallGate)
        {
            return InstallFileCore(el);
        }
    }

    private AppImageElement InstallFileCore(AppImageElement el)
    {
        Log.Info("Installing appimage: " + el.FilePath);
        el.InstalledStatus = InstalledStatus.Installing;
        var settings = _ctx.EffectiveSettings;

        ExtractedAppImage extracted;
        try
        {
            extracted = LoadAppImageMetadata(el);
        }
        catch (Exception ex)
        {
            Log.Error("Appimage installation error", ex);
            el.InstalledStatus = InstalledStatus.Error;
            throw;
        }

        try
        {
            if (extracted.DesktopEntry is null)
                throw new InternalError("No desktop entry found inside this AppImage");

            var version = GetAppVersion(extracted, returnHash: false);
            if (!string.IsNullOrEmpty(extracted.DesktopEntry.Name))
                el.Name = extracted.DesktopEntry.Name;
            el.Description = extracted.DesktopEntry.Comment;
            var destinationFolder = DefaultDestinationPath();
            Directory.CreateDirectory(destinationFolder);
            Directory.CreateDirectory(UserDesktopFilesPath);

            string appImageFileName;
            string prefixedFileName;

            if (el.UpdateLogic == AppImageUpdateLogic.Replace && el.UpdatingFrom is not null)
            {
                appImageFileName = Path.GetFileName(el.UpdatingFrom.FilePath);
                var oldDesktopBase = Path.GetFileName(el.UpdatingFrom.DesktopFilePath ?? "");
                prefixedFileName = Path.GetFileNameWithoutExtension(oldDesktopBase);
                if (string.IsNullOrEmpty(prefixedFileName))
                    prefixedFileName = Path.GetFileNameWithoutExtension(appImageFileName);
            }
            else
            {
                var destNameWithoutExt = Path.GetFileNameWithoutExtension(Path.GetFileName(el.FilePath));
                appImageFileName = "appimagemanage_" + destNameWithoutExt;
                var appName = SanitizeFileName(extracted.DesktopEntry.Name);
                appImageFileName = appName;

                var appendFileExt = true;
                if (settings.ExecAsNameForTerminalApps && extracted.DesktopEntry.Terminal)
                {
                    appendFileExt = false;
                    if (appImageFileName == "appdir") appImageFileName = SanitizeFileName(extracted.DesktopEntry.Name, preserveCase: true);
                }

                if (appendFileExt) appImageFileName += ".appimage";

                var appNameWithoutExt = appImageFileName;
                appImageFileName = RemoveSpecialChars(appImageFileName).ToLowerInvariant();

                var existing = Directory.Exists(destinationFolder)
                    ? Directory.EnumerateFileSystemEntries(destinationFolder).Select(Path.GetFileName).ToHashSet()
                    : new HashSet<string?>();

                var i = 0;
                while (existing.Contains(appImageFileName))
                {
                    if (i == 0 && !string.IsNullOrEmpty(version))
                    {
                        appImageFileName = appNameWithoutExt + "_" + version.Replace('.', '_');
                    }
                    else
                    {
                        appImageFileName = appNameWithoutExt + "_" + i;
                    }
                    if (appendFileExt) appImageFileName += ".appimage";
                    i++;
                }
                prefixedFileName = Path.GetFileNameWithoutExtension(appImageFileName);
            }

            var destAppImagePath = Path.Combine(destinationFolder, appImageFileName);
            if (!FilesEqual(extracted.AppImageFile, destAppImagePath))
            {
                var srcFull = Path.GetFullPath(extracted.AppImageFile);
                var dstFull = Path.GetFullPath(destAppImagePath);
                if (srcFull != dstFull)
                    File.Copy(srcFull, dstFull, overwrite: true);
            }

            Log.Debug($"file copied to {destinationFolder}");
            el.FilePath = destAppImagePath;
            SetTrusted(el);

            // Icon
            string? destIconPath = null;
            if (!string.IsNullOrEmpty(extracted.IconFile) && File.Exists(extracted.IconFile))
            {
                var iconsFolder = Path.Combine(destinationFolder, ".icons");
                Directory.CreateDirectory(iconsFolder);
                var ext = Path.GetExtension(extracted.IconFile);
                destIconPath = Path.Combine(iconsFolder, prefixedFileName + ext);
                File.Copy(extracted.IconFile, destIconPath, overwrite: true);
            }

            // Desktop entry
            var destDesktopPath = Path.Combine(UserDesktopFilesPath, prefixedFileName + ".desktop")
                .Replace(' ', '_');
            var termArgs = ExtractTerminalArguments(extracted.DesktopEntry.Exec);
            var execArguments = termArgs.Arguments.ToList();
            var newDefaultExecArguments = string.Join(' ', execArguments);

            if (el.UpdatingFrom is not null && !string.IsNullOrEmpty(el.UpdatingFrom.ExecArguments))
            {
                var previousConfig = _ctx.Config.GetAppConfig(el.UpdatingFrom.FilePath);
                previousConfig.TryGetValue("default_exec_arguments", out var previousDefault);
                previousDefault ??= "";
                if (el.UpdatingFrom.ExecArguments != previousDefault)
                    execArguments = ShellWords.Split(el.UpdatingFrom.ExecArguments);
            }
            el.ExecArguments = string.Join(' ', execArguments);

            var entry = extracted.DesktopEntry.Clone();
            entry.TryExec = destAppImagePath;
            entry.Exec = ShellWords.Join(new[] { destAppImagePath }.Concat(execArguments));

            if (el.UpdateLogic == AppImageUpdateLogic.Keep)
            {
                var keepVersion = GetAppVersion(extracted, returnHash: true);
                entry.Name = extracted.DesktopEntry.Name + $" ({keepVersion})";
            }

            var desktopIcon = destIconPath ?? "applications-other";
            entry.Icon = desktopIcon;

            foreach (var action in entry.Actions)
            {
                var actionArgs = ExtractTerminalArguments(entry.ActionExec(action));
                entry.SetActionIcon(action, desktopIcon);
                entry.SetActionExec(action, ShellWords.Join(new[] { destAppImagePath }.Concat(actionArgs.Arguments)));
            }

            entry.Set("X-AppImage-Version", string.IsNullOrEmpty(version) ? null : version);
            entry.Set("X-AppImage-Name", extracted.DesktopEntry.Name);
            entry.WriteFile(destDesktopPath);

            if (File.Exists(destDesktopPath))
            {
                el.DesktopEntry = DesktopEntry.FromFile(destDesktopPath);
                el.DesktopFilePath = destDesktopPath;
                el.InstalledStatus = InstalledStatus.Installed;
            }

            // Keep preview data names stable
            el.Version = string.IsNullOrEmpty(version) ? null : version;
            el.Size = new FileInfo(destAppImagePath).Length;

            if (el.UpdatingFrom is not null && el.UpdatingFrom.EnvVariables.Count > 0)
            {
                el.EnvVariables = new List<string>(el.UpdatingFrom.EnvVariables);
                UpdateDesktopFile(el);
            }

            if (!el.EnvVariables.Any(v => v.StartsWith("DESKTOPINTEGRATION=", StringComparison.Ordinal)))
            {
                el.EnvVariables.Add("DESKTOPINTEGRATION=1");
                UpdateDesktopFile(el);
            }

            var appConfig = _ctx.Config.GetAppConfig(el.FilePath);
            appConfig["default_exec_arguments"] = newDefaultExecArguments;
            _ctx.Config.SetAppConfig(el, appConfig);

            if (settings.MoveAppImageOnIntegration)
            {
                var originalDir = Path.GetDirectoryName(extracted.AppImageFile) ?? "";
                if (Path.GetFullPath(originalDir) != Path.GetFullPath(destinationFolder))
                {
                    Log.Info("Deleting original appimage file from: " + extracted.AppImageFile);
                    try
                    {
                        if (File.Exists(extracted.AppImageFile) &&
                            Path.GetFullPath(extracted.AppImageFile) != Path.GetFullPath(destAppImagePath))
                            File.Delete(extracted.AppImageFile);
                    }
                    catch (Exception ex)
                    {
                        throw new InternalError("Cannot delete original file: " + ex.Message);
                    }
                }
            }

            UpdateDesktopDatabase();
            el.UpdatingFrom = null;
            return el;
        }
        catch (Exception ex)
        {
            Log.Error("Appimage installation error", ex);
            el.InstalledStatus = InstalledStatus.Error;
            throw;
        }
    }

    private static string SanitizeFileName(string name, bool preserveCase = false)
    {
        var value = name.Trim();
        if (value.Length == 0) value = "AppDir";
        return preserveCase ? value : value.ToLowerInvariant().Replace(' ', '_');
    }

    public static string RemoveSpecialChars(string filename, string replacement = "") =>
        SpecialCharsRegex.Replace(filename, replacement);

    private void UpdateDesktopDatabase()
    {
        try
        {
            if (ProcessRunner.FindOnPath("update-desktop-database") is not null)
            {
                var r = ProcessRunner.Run(["update-desktop-database", UserDesktopFilesPath, "-q"], host: true, timeoutMs: 15000);
                Log.Debug("update-desktop-database: " + r.Combined);
            }
        }
        catch (Exception ex)
        {
            Log.Debug("update-desktop-database failed: " + ex.Message);
        }
    }

    public void ReloadMetadata(AppImageElement el)
    {
        if (el.InstalledStatus != InstalledStatus.Installed) return;
        Log.Info($"Reloading metadata for {el.FilePath}");
        var random = AppPaths.RandomString();
        var destPath = Path.Combine(ExtractionFolder, "appimagemanage_" + random);
        Directory.CreateDirectory(destPath);
        var newFile = Path.Combine(destPath, "tmp.appimage");
        File.Copy(el.FilePath, newFile);

        // Preserve the user's custom update source across metadata reloads.
        var updateConfig = _ctx.Config.GetAppUpdateConfig(el.FilePath);
        var hadUpdate = updateConfig.Count > 0;

        Uninstall(el, removeConfiguration: false);
        el.FilePath = newFile;
        el.Extracted = null;
        el.DesktopEntry = null;
        el.DesktopFilePath = null;
        el.InstalledStatus = InstalledStatus.NotInstalled;
        el.UpdateLogic = AppImageUpdateLogic.Keep;

        InstallFile(el);
        if (hadUpdate)
        {
            var managerName = updateConfig.GetValueOrDefault("manager");
            if (!string.IsNullOrEmpty(managerName))
                _ctx.Config.SetAppUpdateConfig(el, managerName, updateConfig);
        }
    }

    public string GetAppImageType(AppImageElement el) => ElfUtil.AppImageType(el.FilePath);

    public AppImageElement CreateListElementFromFile(string path, bool returnNew = false)
    {
        if (!CanInstallFile(path))
            throw new InternalError("This file type is not supported");

        var fileName = Path.GetFileName(path);
        var el = new AppImageElement
        {
            Name = AppImageExtRegex.Replace(fileName, "", 1),
            Description = "",
            Version = null,
            Provider = Name,
            InstalledStatus = InstalledStatus.NotInstalled,
            FilePath = path,
            Size = new FileInfo(path).Length,
            DesktopEntry = null,
            LocalFile = true,
            Trusted = true,
        };
        el.Architecture = GetElfArch(el);
        if (returnNew) return el;

        if (IsInstalled(el))
        {
            foreach (var installed in ListInstalled())
            {
                if (FilesEqual(installed.FilePath, el.FilePath))
                    return installed;
            }
        }
        return el;
    }

    public void ExtractionFolderCleanup()
    {
        try
        {
            if (Directory.Exists(ExtractionFolder))
            {
                foreach (var dir in Directory.EnumerateDirectories(ExtractionFolder))
                {
                    try { Directory.Delete(dir, true); } catch { /* ignore */ }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Debug("Extraction cleanup failed: " + ex.Message);
        }
    }

    public async Task<AppImageElement?> UpdateFromUrlAsync(
        Update.UpdateManager manager, AppImageElement el, Action<DownloadProgress> progress, CancellationToken ct = default)
    {
        string filePath;
        try
        {
            var download = await manager.DownloadAsync(progress, ct);
            filePath = download.FilePath;
        }
        catch (DownloadInterruptedException)
        {
            return null;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        var result = InstallDownloadedUpdate(el, filePath);
        manager.Cleanup();
        return result;
    }

    public AppImageElement InstallDownloadedUpdate(AppImageElement el, string downloadedFilePath)
    {
        if (!CanInstallFile(downloadedFilePath))
            throw new InternalError("The downloaded file is not a valid appimage, please check if the provided URL is correct");

        var listElement = CreateListElementFromFile(downloadedFilePath, returnNew: true);
        listElement.UpdateLogic = AppImageUpdateLogic.Replace;
        listElement.UpdatingFrom = el;
        InstallFile(listElement);
        listElement.UpdatingFrom = null;
        listElement.UpdateLogic = null;
        return listElement;
    }

    // ---------------------------------------------------------------------
    // Terminal argument parsing
    // ---------------------------------------------------------------------

    public sealed class TerminalArguments
    {
        public List<string> EnvVars { get; } = new();
        public string Executable { get; set; } = "";
        public List<string> Arguments { get; } = new();
    }

    public static TerminalArguments ExtractTerminalArguments(string command)
    {
        var result = new TerminalArguments();
        List<string> tokens;
        try
        {
            tokens = ShellWords.Split(command ?? "");
        }
        catch (FormatException)
        {
            tokens = (command ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        }

        foreach (var token in tokens)
        {
            if (token == "env") continue;
            if (token.Contains('=') && !token.StartsWith('/') && !token.StartsWith('-'))
            {
                result.EnvVars.Add(token);
            }
            else if (result.Executable.Length == 0 && !token.StartsWith('-'))
            {
                result.Executable = token;
            }
            else
            {
                result.Arguments.Add(token);
            }
        }
        return result;
    }

    // ---------------------------------------------------------------------
    // Metadata extraction / security
    // ---------------------------------------------------------------------

    public ExtractedAppImage LoadAppImageMetadata(AppImageElement el)
    {
        if (el.Extracted is not null) return el.Extracted;

        var md5 = GetFileHash(el.FilePath, "md5");
        var tempFolderName = "appimagemanage_appimage_" + md5;
        var tmpFolder = Path.Combine(ExtractionFolder, tempFolderName);
        if (Directory.Exists(tmpFolder)) Directory.Delete(tmpFolder, true);
        Directory.CreateDirectory(tmpFolder);

        // Extraction may throw InternalError when the safe extractors are blocked; let it bubble.
        var mountedPath = ExtractAppImage(el);

        DesktopEntry? desktopEntry = null;
        string? desktopFile = null;
        string? iconFile = null;

        try
        {
            if (!Directory.Exists(mountedPath))
                throw new InternalError("Missing mounted extraction folder " + mountedPath);

            foreach (var file in Directory.EnumerateFiles(mountedPath))
            {
                if (!file.EndsWith(".desktop", StringComparison.OrdinalIgnoreCase)) continue;
                if (!DesktopEntry.LooksLikeDesktopFile(file)) continue;

                desktopFile = Path.Combine(tmpFolder, "app.desktop");
                File.Copy(file, desktopFile, overwrite: true);
                desktopEntry = DesktopEntry.FromFile(desktopFile);
                break;
            }

            if (desktopEntry is not null)
            {
                var iconName = desktopEntry.Icon;
                iconName = Regex.Replace(iconName ?? "", @"\.(png|svg)$", "", RegexOptions.IgnoreCase);

                if (!string.IsNullOrEmpty(iconName))
                {
                    string? sourceIcon = null;

                    // .DirIcon (file, symlink or text pointer)
                    var dirIcon = Path.Combine(mountedPath, ".DirIcon");
                    if (File.Exists(dirIcon))
                    {
                        var bytes = File.ReadAllBytes(dirIcon);
                        if (IsPng(bytes) || IsSvg(bytes) || IsSvgExtension(dirIcon))
                        {
                            sourceIcon = dirIcon;
                        }
                        else if (IsText(bytes))
                        {
                            var possible = Encoding.UTF8.GetString(bytes).Trim();
                            var linked = Path.IsPathRooted(possible) ? possible : Path.Combine(mountedPath, possible);
                            if (File.Exists(linked) && IsPng(File.ReadAllBytes(linked)))
                                sourceIcon = linked;
                        }
                    }

                    if (sourceIcon is null)
                    {
                        foreach (var ext in new[] { ".svg", ".png" })
                        {
                            var candidate = Path.Combine(mountedPath, iconName + ext);
                            if (File.Exists(candidate))
                            {
                                sourceIcon = candidate;
                                if (ext == ".svg") break;
                            }
                        }
                    }

                    if (sourceIcon is null)
                    {
                        var baseDir = Path.Combine(mountedPath, "usr", "share", "icons", "hicolor");
                        string[] tries =
                        [
                            Path.Combine(baseDir, "scalable", "apps", iconName + ".svg"),
                            Path.Combine(baseDir, "512x512", "apps", iconName + ".png"),
                            Path.Combine(baseDir, "256x256", "apps", iconName + ".png"),
                            Path.Combine(baseDir, "128x128", "apps", iconName + ".png"),
                            Path.Combine(baseDir, "96x96", "apps", iconName + ".png"),
                        ];
                        foreach (var candidate in tries)
                        {
                            if (File.Exists(candidate)) { sourceIcon = candidate; break; }
                        }
                    }

                    if (sourceIcon is not null)
                    {
                        var ext = PythonSplitextExt(sourceIcon);
                        iconFile = Path.Combine(tmpFolder, "icon" + ext);
                        File.Copy(sourceIcon, iconFile, overwrite: true);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("Metadata parse error", ex);
        }

        var result = new ExtractedAppImage
        {
            DesktopEntry = desktopEntry,
            ExtractionFolder = tmpFolder,
            AppImageFile = el.FilePath,
            DesktopFile = desktopFile,
            IconFile = iconFile,
            Md5 = md5,
        };

        if (el.InstalledStatus != InstalledStatus.Installed || el.DesktopEntry is null)
            el.DesktopEntry = desktopEntry;
        el.Extracted = result;
        return result;
    }

    private static string PythonSplitextExt(string path)
    {
        // Python os.path.splitext treats dotfiles like ".DirIcon" as having no extension.
        var name = Path.GetFileName(path);
        var idx = name.LastIndexOf('.');
        if (idx <= 0) return "";
        return name[idx..];
    }

    private static bool IsPng(byte[] bytes) =>
        bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;

    private static bool IsSvg(byte[] bytes)
    {
        if (bytes.Length == 0) return false;
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 512));
        return head.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSvgExtension(string path) =>
        path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    private static bool IsText(byte[] bytes)
    {
        if (bytes.Length == 0 || bytes.Length > 4096) return false;
        foreach (var b in bytes)
            if (b == 0) return false;
        return true;
    }

    private string ExtractAppImage(AppImageElement el)
    {
        var random = AppPaths.RandomString();
        var destPath = Path.Combine(ExtractionFolder, "appimagemanage_" + random);
        var squashRoot = Path.Combine(destPath, "squashfs-root");
        Directory.CreateDirectory(destPath);
        Log.Debug($"Created temporary folder at {destPath}");

        var settings = _ctx.EffectiveSettings;
        var blockUnsafe = settings.BlockUnsafeExtractor;
        var useAppImageExtract = false;
        var useUnsquashfs = false;

        // 1. DwarFS (dwarfsck + dwarfsextract)
        var useDwarf = false;
        if (ProcessRunner.FindOnPath("dwarfsck") is not null && ProcessRunner.FindOnPath("dwarfsextract") is not null)
        {
            try
            {
                ProcessRunner.RunChecked(["dwarfsck", $"--input={el.FilePath}", "-q", "-detail=0", "--no-check"], timeoutMs: 30000);
                useDwarf = true;
            }
            catch
            {
                useDwarf = false;
            }
        }

        if (useDwarf)
        {
            Directory.CreateDirectory(squashRoot);
            Log.Info($"Extracting with dwarfsextract to {squashRoot}");
            try
            {
                ProcessRunner.RunChecked(
                [
                    "dwarfsextract", $"--input={el.FilePath}", $"--output={squashRoot}",
                    "--pattern=**.png", "--pattern=**.svg", "--pattern=**.desktop", "--pattern=.DirIcon",
                ], timeoutMs: 120_000);
            }
            catch (Exception ex)
            {
                Log.Error("Extraction with dwarfsextract failed", ex);
                useAppImageExtract = true;
            }
        }

        // 2. 7zz / 7z
        if (!useDwarf)
        {
            var sevenZip = ProcessRunner.FindOnPath("7zz") ?? ProcessRunner.FindOnPath("7z");
            if (sevenZip is null)
            {
                useUnsquashfs = true;
            }
            else
            {
                try
                {
                    ProcessRunner.RunChecked([sevenZip, "t", el.FilePath, "-y", "-bso0", "-bsp0"], timeoutMs: 120_000);
                    var result = ProcessRunner.RunChecked(
                    [
                        sevenZip, "x", el.FilePath, $"-o{squashRoot}", "-y", "-bso0", "-bsp0",
                        "-ir!*.png", "-ir!*.svg", "-ir!*.desktop",
                        "-xr!*.desktop*/", "-xr!*.svg*/", "-xr!*.png*/",
                        "-ir0!.DirIcon",
                    ], workingDirectory: destPath, timeoutMs: 300_000);
                    Log.Debug("=== 7z log ===\n" + result.StdOut + result.StdErr + "\n=== end 7z log ===");
                }
                catch (Exception ex)
                {
                    Log.Error("Extraction with 7z failed", ex);
                    var hasDesktop = Directory.Exists(squashRoot) &&
                                     Directory.EnumerateFiles(squashRoot, "*.desktop", SearchOption.TopDirectoryOnly).Any();
                    var hasImage = Directory.Exists(squashRoot) &&
                                   (Directory.EnumerateFiles(squashRoot, "*.png", SearchOption.TopDirectoryOnly).Any() ||
                                    Directory.EnumerateFiles(squashRoot, "*.svg", SearchOption.TopDirectoryOnly).Any());
                    if (hasDesktop && hasImage)
                    {
                        Log.Warn("7z returned an error, but the required files have been extracted");
                    }
                    else
                    {
                        useUnsquashfs = true;
                    }
                }
            }
        }

        // 3. unsquashfs with the AppImage SquashFS offset
        if (useUnsquashfs)
        {
            Log.Debug("Testing with unsquashfs");
            try
            {
                var offset = ElfUtil.ComputeAppImageOffset(el.FilePath);
                ProcessRunner.RunChecked(["unsquashfs", "-o", offset.ToString(), "-l", el.FilePath], timeoutMs: 60_000);
                ProcessRunner.RunChecked(["unsquashfs", "-o", offset.ToString(), "-d", squashRoot, el.FilePath], timeoutMs: 300_000);
            }
            catch (Exception ex)
            {
                Log.Error("Extraction with unsquashfs failed", ex);
                useAppImageExtract = true;
            }
        }

        // 4. appimage-extract (executes the AppImage bundle; blocked by default)
        if (blockUnsafe && useAppImageExtract)
        {
            throw new InternalError(
                "Any attempts at loading this app's metadata failed; if you want proceed using appimage-extract, please disable the security option in the settings.");
        }

        if (!blockUnsafe && useAppImageExtract)
        {
            Log.Info("Extracting with appimage-extract");
            var cloned = Path.Combine(destPath, "app.appimage");
            File.Copy(el.FilePath, cloned, overwrite: true);
            File.SetUnixFileMode(cloned,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            ProcessRunner.RunChecked([cloned, "--appimage-extract"], workingDirectory: destPath, timeoutMs: 300_000);
        }

        return squashRoot;
    }

    // ---------------------------------------------------------------------
    // Hashing / versions
    // ---------------------------------------------------------------------

    public static string GetFileHash(string path, string alg = "md5")
    {
        using var fs = File.OpenRead(path);
        HashAlgorithm hasher = alg switch
        {
            "md5" => MD5.Create(),
            "sha1" => SHA1.Create(),
            "sha256" => SHA256.Create(),
            _ => throw new ArgumentException("Invalid hash requested"),
        };
        using (hasher)
        {
            var hash = hasher.ComputeHash(fs);
            return Convert.ToHexStringLower(hash);
        }
    }

    public string DefaultDestinationPath() =>
        _paths.ExpandHome(_ctx.EffectiveSettings.AppImagesDefaultFolder);

    public string GetAppVersion(ExtractedAppImage? extracted, DesktopEntry? desktopEntry = null, bool returnHash = true)
    {
        desktopEntry ??= extracted?.DesktopEntry;
        var version = desktopEntry?.Get("X-AppImage-Version") ?? "";
        if (string.IsNullOrEmpty(version) && extracted is not null && returnHash)
            version = extracted.Md5.Length >= 6 ? extracted.Md5[..6] : extracted.Md5;
        return version;
    }
}

internal static class DesktopEntryExtensions
{
    public static DesktopEntry Clone(this DesktopEntry entry) => DesktopEntry.Parse(entry.GetText());
}
