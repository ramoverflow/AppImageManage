using System.Text.Json;
using System.Text.RegularExpressions;
using Gearlever.Core.Models;
using Gearlever.Core.Provider;
using Gearlever.Core.Services;

namespace Gearlever.Core.Update;

public sealed class StaticFileUpdater : UpdateManager
{
    public StaticFileUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "StaticFileUpdater";
    public override string Label => "Static URL";
    public override string? HandlesEmbedded => "zsync|";

    public string? PresetUrl { get; set; }

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("url", "Update URL", false, "https://example.com/App.AppImage"),
    ];

    public string? GetEmbeddedUrl()
    {
        if (string.IsNullOrEmpty(Embedded)) return null;
        if (Embedded.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            Embedded.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return Embedded;
        return Embedded[HandlesEmbedded!.Length..];
    }

    public override Dictionary<string, string> GetCurrentFieldValues()
    {
        var config = GetConfig();
        var values = base.GetCurrentFieldValues();
        var embeddedUrl = GetEmbeddedUrl();
        if (!string.IsNullOrEmpty(embeddedUrl)) values["url"] = embeddedUrl;
        else if (config.TryGetValue("url", out var url)) values["url"] = url;
        return values;
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        if (legacy.Value.TryGetProperty("update_url", out var updateUrl) && updateUrl.ValueKind == JsonValueKind.String)
        {
            Ctx.Config.SetAppUpdateConfig(El, Name, new Dictionary<string, string>
            {
                ["url"] = updateUrl.GetString() ?? "",
            });
        }
    }

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        var url = Cfg(config, "url");
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Enter a valid HTTP url");
    }

    private async Task<(string? downloadUrl, string? resolvedFromZsync)> ResolveDownloadUrlAsync(
        HttpClient client, CancellationToken ct)
    {
        var config = GetConfig();
        var downloadUrl = PresetUrl ?? config.GetValueOrDefault("url");
        var embeddedUrl = GetEmbeddedUrl();

        if (!string.IsNullOrEmpty(embeddedUrl))
        {
            var (_, header) = await FetchZsyncAsync(client, embeddedUrl, ct);
            var match = Regex.Match(header, @"URL:\s(.*)");
            if (match.Success)
            {
                var zsyncUrl = match.Groups[1].Value.Trim();
                if (zsyncUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                    zsyncUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                {
                    downloadUrl = zsyncUrl;
                }
                else
                {
                    var baseUri = new Uri(embeddedUrl);
                    var dir = baseUri.AbsolutePath;
                    var slash = dir.LastIndexOf('/');
                    var dirPath = slash >= 0 ? dir[..slash] : "";
                    var combined = dirPath.TrimEnd('/') + "/" + zsyncUrl.TrimStart('/');
                    var builder = new UriBuilder(baseUri) { Path = combined, Query = "", Fragment = "" };
                    downloadUrl = builder.Uri.ToString();
                }
            }
            else
            {
                downloadUrl = Regex.Replace(embeddedUrl, @"\.zsync$", "");
            }
        }

        return (downloadUrl, embeddedUrl);
    }

    public override async Task<DownloadedFile> DownloadAsync(Action<DownloadProgress> progress, CancellationToken ct = default)
    {
        var token = BeginDownload(ct);
        try
        {
            using var client = Ctx.CreateHttpClient();
            var (downloadUrl, _) = await ResolveDownloadUrlAsync(client, token);
            if (string.IsNullOrEmpty(downloadUrl))
                throw new InvalidOperationException("Missing download URL");

            var dest = Path.Combine(DownloadFolder, AppPaths.RandomString() + ".appimage");
            LastDownloadFile = dest;
            var result = await DownloadHelpers.DownloadHttpToFileAsync(client, downloadUrl, dest, progress, token);
            return new DownloadedFile(result.path, result.etag);
        }
        catch (OperationCanceledException)
        {
            throw new DownloadInterruptedException();
        }
        finally
        {
            EndDownload();
        }
    }

    public override void CancelDownload()
    {
        try { Cts?.Cancel(); } catch { /* ignore */ }
    }

    public override async Task<bool?> IsUpdateAvailableAsync(CancellationToken ct = default)
    {
        if (El is null || string.IsNullOrEmpty(El.FilePath) || !File.Exists(El.FilePath))
            return false;

        using var client = Ctx.CreateHttpClient();
        var embeddedUrl = GetEmbeddedUrl();
        var downloadUrl = GetConfig().GetValueOrDefault("url");

        if (!string.IsNullOrEmpty(embeddedUrl))
        {
            try
            {
                var (_, header) = await FetchZsyncAsync(client, embeddedUrl, ct);
                var expected = ParseZsyncSha1(header);
                if (!string.IsNullOrEmpty(expected))
                {
                    var current = AppImageProvider.GetFileHash(El.FilePath, "sha1");
                    var updatable = !string.Equals(expected, current, StringComparison.OrdinalIgnoreCase);
                    Log.Info("SHA-1 detected, app updatable: " + updatable);
                    return updatable;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not fetch zsync metadata", ex);
                return null;
            }
        }

        if (string.IsNullOrEmpty(downloadUrl)) return false;
        var contentLength = await GetUrlContentLengthAsync(client, downloadUrl, ct);
        var oldSize = new FileInfo(El.FilePath).Length;
        Log.Debug($"StaticFileUpdater: new url has length {contentLength}, old was {oldSize}");
        if (contentLength == 0) return false;
        return contentLength != oldSize;
    }

    public static async Task<long> GetUrlContentLengthAsync(HttpClient client, string url, CancellationToken ct)
    {
        try
        {
            using var head = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await HttpNetwork.SendAsync(client, head, ct, 20);
            if (response.IsSuccessStatusCode)
            {
                var len = response.Content.Headers.ContentLength ?? 0;
                if (len > 0) return len;
                if (response.Headers.TryGetValues("content-length", out var vals) &&
                    long.TryParse(vals.FirstOrDefault(), out var parsed))
                    return parsed;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("HEAD request failed, trying with stream mode: " + ex.Message);
        }

        try
        {
            using var get = new HttpRequestMessage(HttpMethod.Get, url);
            using var response = await HttpNetwork.SendAsync(client, get, ct, 20);
            response.EnsureSuccessStatusCode();
            var len = response.Content.Headers.ContentLength ?? 0;
            if (len > 0) return len;
            if (response.Headers.TryGetValues("content-length", out var vals) &&
                long.TryParse(vals.FirstOrDefault(), out var parsed))
                return parsed;
        }
        catch (Exception ex)
        {
            Log.Error("Could not read content-length", ex);
        }
        return 0;
    }
}
