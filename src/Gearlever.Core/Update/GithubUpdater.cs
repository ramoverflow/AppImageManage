using System.Text.Json;
using System.Text.RegularExpressions;
using Gearlever.Core.Models;
using Gearlever.Core.Provider;
using Gearlever.Core.Services;
using Gearlever.Core.Util;

namespace Gearlever.Core.Update;

public sealed class GithubUpdater : UpdateManager
{
    public GithubUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "GithubUpdater";
    public override string Label => "Github";
    public override string? HandlesEmbedded => "gh-releases-zsync|";

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("repo", "Username/Repo", false, "owner/repository"),
        new("repo_filename", "Release file name", false, "App-*.AppImage"),
        new("allow_prereleases", "Allow pre-releases", true),
    ];

    private sealed record EmbeddedData(string Username, string Repo, string Release, string Filename, string TagName);

    private sealed record GhTarget(GitHubAsset Asset, GitHubAsset? Zsync);

    private EmbeddedData? GetEmbeddedData()
    {
        if (string.IsNullOrEmpty(Embedded)) return null;
        var items = Embedded.Split('|');
        if (items.Length != 5) return null;
        return new EmbeddedData(items[1], items[2], items[3], items[4], "*");
    }

    public static (string username, string repo, string release, string filename, string tagName)? ParseUrlData(string url)
    {
        var tagName = "*";
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            if (!string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase)) return null;
            var paths = uri.AbsolutePath.Split('/');
            if (paths.Length < 7) return null;
            if (paths[3] != "releases" || paths[4] != "download") return null;
            var relName = "latest";
            tagName = paths[5];
            url = $"|{paths[1]}|{paths[2]}|{relName}|{paths[6]}";
        }

        var items = url.Split('|');
        if (items.Length != 5) return null;
        return (items[1], items[2], items[3], items[4], tagName);
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        var root = legacy.Value;

        string? repo = null;
        string? filename = null;
        var allowPre = false;
        var migrated = false;

        if (root.TryGetProperty("update_manager_config", out var umc) && umc.ValueKind == JsonValueKind.Object)
        {
            allowPre = umc.TryGetProperty("allow_prereleases", out var ap) && ap.ValueKind == JsonValueKind.True;
            var repoUrl = umc.TryGetProperty("repo_url", out var ru) ? ru.GetString() ?? "" : "";
            var parts = Uri.TryCreate(repoUrl, UriKind.Absolute, out var u)
                ? u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                : Array.Empty<string>();
            repo = parts.Length >= 2 ? parts[0] + "/" + parts[1] : "";
            filename = umc.TryGetProperty("repo_filename", out var rf) ? rf.GetString() ?? "" : "";
            migrated = true;
        }
        else if (root.TryGetProperty("update_url", out var uu) && uu.ValueKind == JsonValueKind.String)
        {
            var parsed = ParseUrlData(uu.GetString() ?? "");
            if (parsed is not null)
            {
                allowPre = false;
                repo = parsed.Value.username + "/" + parsed.Value.repo;
                filename = parsed.Value.filename;
                migrated = true;
            }
        }

        if (migrated)
        {
            Ctx.Config.SetAppUpdateConfig(El, Name, new Dictionary<string, string>
            {
                ["allow_prereleases"] = Config.IniBool.ToPythonBool(allowPre),
                ["repo"] = repo ?? "",
                ["repo_filename"] = filename ?? "",
            });
        }
    }

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        var repo = Cfg(config, "repo");
        if (repo.Split('/').Length != 2)
            throw new ArgumentException("Invalid data, please enter <username>/<repo>");
    }

    private bool DoesAllowPrereleases()
    {
        if (!string.IsNullOrEmpty(Embedded))
        {
            var embeddedData = GetEmbeddedData();
            return embeddedData is not null &&
                   (embeddedData.Release == "latest-pre" || embeddedData.Release == "latest-all");
        }
        return Config.IniBool.GetBool(GetConfig(), "allow_prereleases");
    }

    public override Dictionary<string, string> GetCurrentFieldValues()
    {
        var config = GetConfig();
        var values = base.GetCurrentFieldValues();
        if (!string.IsNullOrEmpty(Embedded))
        {
            var data = GetEmbeddedData();
            if (data is not null)
            {
                values["repo"] = data.Username + "/" + data.Repo;
                values["repo_filename"] = data.Filename;
                values["allow_prereleases"] = Config.IniBool.ToPythonBool(DoesAllowPrereleases());
            }
        }
        return values;
    }

    private async Task<GhTarget?> FetchTargetAssetAsync(HttpClient client, CancellationToken ct)
    {
        string username, repo, filenamePattern;
        if (!string.IsNullOrEmpty(Embedded))
        {
            var data = GetEmbeddedData();
            if (data is null) return null;
            username = data.Username;
            repo = data.Repo;
            filenamePattern = data.Filename;
        }
        else
        {
            var config = GetConfig();
            var repoParts = (config.GetValueOrDefault("repo") ?? "").Split('/');
            if (repoParts.Length < 2) return null;
            username = repoParts[0];
            repo = repoParts[1];
            filenamePattern = config.GetValueOrDefault("repo_filename") ?? "";
        }

        var allowPrereleases = DoesAllowPrereleases();
        var relUrl = $"https://api.github.com/repos/{Uri.EscapeDataString(username)}/{Uri.EscapeDataString(repo)}/releases";
        if (!allowPrereleases) relUrl += "/latest";

        List<GitHubRelease> releases = new();
        try
        {
            if (allowPrereleases)
            {
                var list = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.ListGitHubRelease, ct);
                if (list is not null) releases = list;
            }
            else
            {
                var single = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.GitHubRelease, ct);
                if (single is not null) releases.Add(single);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error($"GithubUpdater: request failed for {relUrl}: {ex.Message}");
            return null;
        }

        GitHubRelease? selectedRelease = null;
        var possibleTargets = new List<GitHubAsset>();

        foreach (var release in releases)
        {
            if (!allowPrereleases && release.Draft) continue;
            var found = false;
            foreach (var asset in release.Assets)
            {
                if (!Fnmatch.Matches(asset.Name, filenamePattern)) continue;
                found = true;
                possibleTargets.Add(asset);
                if (!string.IsNullOrEmpty(Embedded)) break;
            }
            if (found)
            {
                selectedRelease = release;
                break;
            }
        }

        if (selectedRelease is null) return null;

        GitHubAsset? tmpTargetFile = null;
        if (possibleTargets.Count == 1)
        {
            tmpTargetFile = possibleTargets[0];
        }
        else if (possibleTargets.Count > 1)
        {
            Log.Info($"found {possibleTargets.Count} possible file targets");
            tmpTargetFile = PickByArchitecture(possibleTargets, t => t.Name);
            if (tmpTargetFile is not null) Log.Info("found possible target: " + tmpTargetFile.Name);
        }

        if (tmpTargetFile is null)
        {
            Log.Debug("No matching assets found from " + relUrl);
            return null;
        }

        var isZsync = !string.IsNullOrEmpty(Embedded) && tmpTargetFile.Name.EndsWith(".zsync", StringComparison.OrdinalIgnoreCase);
        var targetFileName = Regex.Replace(tmpTargetFile.Name, @"\.zsync$", "", RegexOptions.IgnoreCase);

        foreach (var asset in selectedRelease.Assets)
        {
            if (asset.Name != targetFileName) continue;
            Log.Debug("Found 1 matching asset: " + asset.Name);
            return isZsync ? new GhTarget(asset, tmpTargetFile) : new GhTarget(asset, null);
        }
        return null;
    }

    public override async Task<DownloadedFile> DownloadAsync(Action<DownloadProgress> progress, CancellationToken ct = default)
    {
        var token = BeginDownload(ct);
        try
        {
            using var client = Ctx.CreateHttpClient();
            var target = await FetchTargetAssetAsync(client, token);
            if (target is null)
                throw new InvalidOperationException($"Missing target_asset for {Name} instance");

            var (path, _) = await DownloadViaStaticAsync(target.Asset.BrowserDownloadUrl, progress, token);
            return new DownloadedFile(path, target.Asset.Id.ToString());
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
        if (El is null) return false;
        if (string.IsNullOrEmpty(El.FilePath) || !File.Exists(El.FilePath)) return false;

        using var client = Ctx.CreateHttpClient();
        var target = await FetchTargetAssetAsync(client, ct);
        if (target is not null)
        {
            if (target.Zsync is not null)
            {
                Log.Debug("GithubUpdater: checking zsync file at " + target.Zsync.BrowserDownloadUrl);
                try
                {
                    var (_, header) = await FetchZsyncAsync(client, target.Zsync.BrowserDownloadUrl, ct);
                    var expected = ParseZsyncSha1(header);
                    if (!string.IsNullOrEmpty(expected))
                    {
                        var current = AppImageProvider.GetFileHash(El.FilePath, "sha1");
                        return !string.Equals(expected, current, StringComparison.OrdinalIgnoreCase);
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Log.Error("GithubUpdater: zsync check failed", ex);
                    return null;
                }
            }
            else
            {
                var digest = target.Asset.Digest ?? "";
                if (digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                {
                    var current = AppImageProvider.GetFileHash(El.FilePath, "sha256");
                    return !string.Equals("sha256:" + current, digest, StringComparison.OrdinalIgnoreCase);
                }
                var oldSize = new FileInfo(El.FilePath).Length;
                return target.Asset.Size != oldSize;
            }
        }

        var config = GetConfig();
        if (!string.IsNullOrEmpty(config.GetValueOrDefault("repo_filename"))) return null;
        return false;
    }
}
