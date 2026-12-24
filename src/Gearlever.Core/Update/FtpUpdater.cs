using System.Text.Json;
using Gearlever.Core.Models;
using Gearlever.Core.Provider;
using Gearlever.Core.Services;
using Gearlever.Core.Util;

namespace Gearlever.Core.Update;

public sealed class FtpUpdater : UpdateManager
{
    private FtpClient? _currentClient;

    public FtpUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "FTPUpdater";
    public override string Label => "FTP";

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("url", "Server URL", false, "ftp://ftp.example.org"),
        new("filename", "File name pattern", false, "/pub/path/*/App-*.AppImage"),
    ];

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        if (!Cfg(config, "url").StartsWith("ftp://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Invalid {Name} url");
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        var root = legacy.Value;
        if (!root.TryGetProperty("update_manager_config", out var umc) || umc.ValueKind != JsonValueKind.Object) return;
        var config = new Dictionary<string, string>();
        if (umc.TryGetProperty("url", out var u)) config["url"] = u.GetString() ?? "";
        if (umc.TryGetProperty("filename", out var f)) config["filename"] = f.GetString() ?? "";
        if (config.Count > 0) Ctx.Config.SetAppUpdateConfig(El, Name, config);
    }

    private sealed record FtpAsset(string ItemPath, long Size);

    private static Uri ParseServerUri(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, "ftp", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid FTP url");
        return uri;
    }

    private async Task<FtpAsset?> FetchTargetAssetAsync(FtpClient client, CancellationToken ct)
    {
        var conf = GetConfig();
        var pattern = conf.GetValueOrDefault("filename") ?? "";
        if (string.IsNullOrEmpty(pattern)) return null;

        if (!pattern.StartsWith('/'))
            pattern = "/" + pattern;
        var parts = pattern.Split('/');

        var wildcardStart = -1;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Contains('*') || parts[i].Contains('?'))
            {
                wildcardStart = i;
                break;
            }
        }

        if (wildcardStart <= 0)
        {
            var filePath = string.Join('/', parts);
            if (filePath.Length > 1) filePath = filePath.TrimEnd('/');
            else filePath = "/";
            if (filePath == "/" || string.IsNullOrEmpty(filePath)) return null;
            // File directly?
            var listing = await client.ListDirectoryAsync(Path.GetDirectoryName(filePath)?.Replace('\\', '/') is { Length: > 0 } dir ? dir : "/", ct);
            var fileName = Path.GetFileName(filePath);
            var found = listing.FirstOrDefault(e => e.IsFile && e.Name == fileName);
            if (found is not null)
            {
                var size = await client.GetSizeAsync(filePath, ct) ?? found.Size;
                return new FtpAsset(filePath, size);
            }
            return null;
        }

        var basePath = string.Join('/', parts.Take(wildcardStart));
        if (string.IsNullOrEmpty(basePath)) basePath = "/";
        var remaining = parts.Skip(wildcardStart).Where(p => p.Length > 0).ToArray();
        if (remaining.Length == 0) return null;

        async Task<FtpAsset?> Search(string currentPath, int depth)
        {
            var entries = await client.ListDirectoryAsync(currentPath, ct);
            var part = remaining[depth];
            foreach (var entry in entries)
            {
                if (!Fnmatch.Matches(entry.Name, part)) continue;
                if (depth == remaining.Length - 1)
                {
                    if (!entry.IsFile) continue;
                    var size = await client.GetSizeAsync(entry.FullPath, ct) ?? entry.Size;
                    Log.Debug("FTPUpdater: found matching item " + entry.FullPath);
                    return new FtpAsset(entry.FullPath, size);
                }
                if (!entry.IsDirectory) continue;
                var nested = await Search(entry.FullPath, depth + 1);
                if (nested is not null) return nested;
            }
            return null;
        }

        return await Search(basePath, 0);
    }

    public override async Task<DownloadedFile> DownloadAsync(Action<DownloadProgress> progress, CancellationToken ct = default)
    {
        var token = BeginDownload(ct);
        string? dest = null;
        FtpClient? client = null;
        try
        {
            var conf = GetConfig();
            var uri = ParseServerUri(conf.GetValueOrDefault("url") ?? "");
            client = new FtpClient(uri, Ctx.EffectiveProxy);
            _currentClient = client;
            using var cancelRegistration = token.Register(() => { try { client.Dispose(); } catch { /* ignore */ } });

            await client.ConnectAsync(token);
            var asset = await FetchTargetAssetAsync(client, token);
            if (asset is null)
                throw new InvalidOperationException("Missing target asset for FTPUpdater");

            dest = Path.Combine(DownloadFolder, AppPaths.RandomString() + ".appimage");
            LastDownloadFile = dest;
            await client.DownloadFileAsync(asset.ItemPath, dest, asset.Size, progress, token);

            var fileHash = AppImageProvider.GetFileHash(dest, "md5");
            return new DownloadedFile(dest, fileHash);
        }
        catch (OperationCanceledException)
        {
            DownloadHelpers.TryDelete(dest);
            throw new DownloadInterruptedException();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or System.Net.Sockets.SocketException)
        {
            DownloadHelpers.TryDelete(dest);
            if (token.IsCancellationRequested) throw new DownloadInterruptedException();
            throw;
        }
        finally
        {
            try { client?.Dispose(); } catch { /* ignore */ }
            _currentClient = null;
            EndDownload();
        }
    }

    public override void CancelDownload()
    {
        try { Cts?.Cancel(); } catch { /* ignore */ }
        try { _currentClient?.Dispose(); } catch { /* ignore */ }
    }

    public override async Task<bool?> IsUpdateAvailableAsync(CancellationToken ct = default)
    {
        if (El is null || !File.Exists(El.FilePath)) return false;
        var conf = GetConfig();
        var uri = ParseServerUri(conf.GetValueOrDefault("url") ?? "");
        using var client = new FtpClient(uri, Ctx.EffectiveProxy);
        await client.ConnectAsync(ct);
        var target = await FetchTargetAssetAsync(client, ct);
        if (target is null) return false;
        return target.Size != new FileInfo(El.FilePath).Length;
    }
}
