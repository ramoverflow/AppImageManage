using System.Text.Json;
using Gearlever.Core.Models;
using Gearlever.Core.Services;
using Gearlever.Core.Util;

namespace Gearlever.Core.Update;

public sealed class GitlabUpdater : UpdateManager
{
    public GitlabUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "GitlabUpdater";
    public override string Label => "Gitlab";

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("repo_url", "Repo URL", false, "https://gitlab.com/group/project"),
        new("repo_filename", "Release file name", false, "App-*.AppImage"),
    ];

    public static (string netloc, string repo)? GetUrlData(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var paths = uri.AbsolutePath.Split('/', StringSplitOptions.None);
        if (paths.Length < 3) return null;
        var parts = new List<string>();
        for (var i = 1; i < paths.Length && parts.Count < 3; i++)
            if (!string.IsNullOrEmpty(paths[i])) parts.Add(paths[i]);
        if (parts.Count < 3) return null;
        return (uri.Host, string.Join('/', parts));
    }

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        if (GetUrlData(Cfg(config, "repo_url")) is null)
            throw new ArgumentException($"Invalid {Name} url");
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        var root = legacy.Value;
        var config = new Dictionary<string, string>();
        var migrated = false;

        if (root.TryGetProperty("update_manager_config", out var umc) && umc.ValueKind == JsonValueKind.Object)
        {
            if (umc.TryGetProperty("repo_url", out var ru) && ru.ValueKind == JsonValueKind.String)
                config["repo_url"] = ru.GetString() ?? "";
            if (umc.TryGetProperty("repo_filename", out var rf) && rf.ValueKind == JsonValueKind.String)
                config["repo_filename"] = rf.GetString() ?? "";
            migrated = config.Count > 0;
        }
        else if (root.TryGetProperty("update_url", out var uu) && uu.ValueKind == JsonValueKind.String)
        {
            var url = uu.GetString() ?? "";
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                uri.Host == "gitlab.com")
            {
                var paths = uri.AbsolutePath.Split('/');
                if (paths.Length >= 8)
                {
                    config["repo_url"] = $"https://gitlab.com/{paths[1]}/{paths[2]}";
                    config["repo_filename"] = paths[7];
                    migrated = true;
                }
            }
        }

        if (migrated)
            Ctx.Config.SetAppUpdateConfig(El, Name, config);
    }

    private sealed record GlTarget(GitLabLink Link);

    private async Task<GitLabLink?> FetchTargetAssetAsync(HttpClient client, CancellationToken ct)
    {
        var conf = GetConfig();
        var urlData = GetUrlData(conf.GetValueOrDefault("repo_url") ?? "");
        if (urlData is null) return null;
        var pattern = conf.GetValueOrDefault("repo_filename") ?? "";
        if (string.IsNullOrEmpty(pattern)) return null;

        var relUrl = $"https://{urlData.Value.netloc}/api/v4/projects/{Uri.EscapeDataString(urlData.Value.repo)}/releases";
        List<GitLabRelease> releases;
        try
        {
            releases = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.ListGitLabRelease, ct) ?? new();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error($"GitlabUpdater: request failed for {relUrl}: {ex.Message}");
            return null;
        }

        if (releases.Count == 0) return null;
        var possible = releases[0].Assets.Links.Where(l => Fnmatch.Matches(l.Name, pattern)).ToList();
        if (possible.Count == 0)
        {
            Log.Debug("No matching assets found from " + relUrl);
            return null;
        }
        var selected = PickByArchitecture(possible, l => l.Name);
        if (selected is null) return null;
        Log.Debug("Found 1 matching asset: " + selected.DirectAssetUrl);
        return selected;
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

            var (path, _) = await DownloadViaStaticAsync(target.DirectAssetUrl, progress, token);
            return new DownloadedFile(path, target.Id.ToString());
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
        if (El is null || !File.Exists(El.FilePath)) return false;
        using var client = Ctx.CreateHttpClient();
        var target = await FetchTargetAssetAsync(client, ct);
        if (target is not null)
        {
            try
            {
                var size = await StaticFileUpdater.GetUrlContentLengthAsync(client, target.DirectAssetUrl, ct);
                if (size == 0) return false;
                var oldSize = new FileInfo(El.FilePath).Length;
                return size != oldSize;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error("GitlabUpdater: HEAD failed", ex);
                return null;
            }
        }

        if (!string.IsNullOrEmpty(GetConfig().GetValueOrDefault("repo_filename"))) return null;
        return false;
    }
}

public sealed class CodebergUpdater : UpdateManager
{
    public CodebergUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "CodebergUpdater";
    public override string Label => "Codeberg";

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("repo", "Username/Repo", false, "owner/repository"),
        new("repo_filename", "Release file name", false, "App-*.AppImage"),
        new("allow_prereleases", "Allow pre-releases", true),
    ];

    public static (string username, string repo)? GetUrlData(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (!string.Equals(uri.Host, "codeberg.org", StringComparison.OrdinalIgnoreCase)) return null;
        var paths = uri.AbsolutePath.Split('/');
        if (paths.Length < 3) return null;
        return (paths[1], paths[2]);
    }

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        if (Cfg(config, "repo").Split('/').Length != 2)
            throw new ArgumentException("Invalid data, please enter <username>/<repo>");
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        var root = legacy.Value;
        if (!root.TryGetProperty("update_url", out var uu) || uu.ValueKind != JsonValueKind.String) return;
        if (!Uri.TryCreate(uu.GetString(), UriKind.Absolute, out var uri)) return;
        var paths = uri.AbsolutePath.Split('/');
        if (paths.Length < 7) return;
        var allowPre = root.TryGetProperty("update_manager_config", out var umc) &&
                       umc.ValueKind == JsonValueKind.Object &&
                       umc.TryGetProperty("allow_prereleases", out var ap) &&
                       ap.ValueKind == JsonValueKind.True;
        Ctx.Config.SetAppUpdateConfig(El, Name, new Dictionary<string, string>
        {
            ["allow_prereleases"] = Config.IniBool.ToPythonBool(allowPre),
            ["repo"] = $"{paths[1]}/{paths[2]}",
            ["repo_filename"] = paths[6],
        });
    }

    private async Task<CodebergAsset?> FetchTargetAssetAsync(HttpClient client, CancellationToken ct)
    {
        var conf = GetConfig();
        var repoParts = (conf.GetValueOrDefault("repo") ?? "").Split('/');
        if (repoParts.Length < 2) return null;
        var pattern = conf.GetValueOrDefault("repo_filename") ?? "";
        if (string.IsNullOrEmpty(pattern)) return null;

        var allowPrereleases = Config.IniBool.GetBool(conf, "allow_prereleases");
        var relUrl = $"https://codeberg.org/api/v1/repos/{Uri.EscapeDataString(repoParts[0])}/{Uri.EscapeDataString(repoParts[1])}/releases";
        relUrl += allowPrereleases ? "?draft=exclude" : "?pre-release=exclude&draft=exclude";

        List<CodebergRelease> releases;
        try
        {
            releases = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.ListCodebergRelease, ct) ?? new();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error($"CodebergUpdater: request failed for {relUrl}: {ex.Message}");
            return null;
        }

        if (releases.Count == 0) return null;
        var possible = releases[0].Assets.Where(a => Fnmatch.Matches(a.Name, pattern)).ToList();
        if (possible.Count == 0) return null;
        var selected = PickByArchitecture(possible, a => a.Name);
        if (selected is null) return null;
        Log.Debug("Found 1 matching asset: " + selected.BrowserDownloadUrl);
        return selected;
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
            var (path, _) = await DownloadViaStaticAsync(target.BrowserDownloadUrl, progress, token);
            return new DownloadedFile(path, target.Id.ToString());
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
        if (El is null || !File.Exists(El.FilePath)) return false;
        using var client = Ctx.CreateHttpClient();
        var target = await FetchTargetAssetAsync(client, ct);
        if (target is not null)
            return target.Size != new FileInfo(El.FilePath).Length;
        if (!string.IsNullOrEmpty(GetConfig().GetValueOrDefault("repo_filename"))) return null;
        return false;
    }
}

public sealed class ForgejoUpdater : UpdateManager
{
    public ForgejoUpdater(UpdateManagerOptions options) : base(options) { }

    public override string Name => "ForgejoUpdater";
    public override string Label => "Forgejo";

    public override IReadOnlyList<ConfigField> Fields =>
    [
        new("repo_url", "Repo URL", false, "https://git.example.org/owner/repository"),
        new("repo_filename", "Release file name", false, "App-*.AppImage"),
        new("allow_prereleases", "Allow pre-releases", true),
    ];

    public static (string netloc, string username, string repo)? GetUrlData(string url)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        var paths = uri.AbsolutePath.Split('/');
        if (paths.Length < 3) return null;
        return (uri.Host, paths[1], paths[2]);
    }

    public override void ValidateConfig(IDictionary<string, string> config)
    {
        if (GetUrlData(Cfg(config, "repo_url")) is null)
            throw new ArgumentException($"Invalid {Name} url");
    }

    public override void MigrateV2()
    {
        if (El is null) return;
        var legacy = LegacyConfig.ReadAppConfig(El.Name);
        if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) return;
        var root = legacy.Value;
        if (!root.TryGetProperty("update_manager_config", out _)) return;
        if (!root.TryGetProperty("update_url", out var uu) || uu.ValueKind != JsonValueKind.String) return;
        var url = uu.GetString() ?? "";
        var data = GetUrlData(url);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return;
        var paths = uri.AbsolutePath.Split('/');
        if (data is null || paths.Length < 7) return;
        var allowPre = root.TryGetProperty("update_manager_config", out var umc) &&
                       umc.ValueKind == JsonValueKind.Object &&
                       umc.TryGetProperty("allow_prereleases", out var ap) &&
                       ap.ValueKind == JsonValueKind.True;
        Ctx.Config.SetAppUpdateConfig(El, Name, new Dictionary<string, string>
        {
            ["allow_prereleases"] = Config.IniBool.ToPythonBool(allowPre),
            ["repo_url"] = $"https://{data.Value.netloc}/{data.Value.username}/{data.Value.repo}",
            ["repo_filename"] = paths[6],
        });
    }

    private async Task<CodebergAsset?> FetchTargetAssetAsync(HttpClient client, CancellationToken ct)
    {
        var conf = GetConfig();
        var urlData = GetUrlData(conf.GetValueOrDefault("repo_url") ?? "");
        if (urlData is null) return null;
        var pattern = conf.GetValueOrDefault("repo_filename") ?? "";
        if (string.IsNullOrEmpty(pattern)) return null;
        var allowPrereleases = Config.IniBool.GetBool(conf, "allow_prereleases");

        var relUrl = $"https://{urlData.Value.netloc}/api/v1/repos/{Uri.EscapeDataString(urlData.Value.username)}/{Uri.EscapeDataString(urlData.Value.repo)}/releases";
        if (!allowPrereleases) relUrl += "/latest";

        ForgejoRelease? release = null;
        try
        {
            if (allowPrereleases)
            {
                var list = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.ListForgejoRelease, ct) ?? new();
                release = list.FirstOrDefault(r => !r.Draft);
            }
            else
            {
                release = await GetJsonAsync(client, relUrl, UpdaterJsonContext.Default.ForgejoRelease, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log.Error($"ForgejoUpdater: request failed for {relUrl}: {ex.Message}");
            return null;
        }

        if (release is null) return null;
        var possible = release.Assets.Where(a => Fnmatch.Matches(a.Name, pattern)).ToList();
        if (possible.Count == 0) return null;
        var selected = PickByArchitecture(possible, a => a.Name);
        if (selected is null) return null;
        Log.Debug("Found 1 matching asset: " + selected.BrowserDownloadUrl);
        return selected;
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
            var (path, _) = await DownloadViaStaticAsync(target.BrowserDownloadUrl, progress, token);
            return new DownloadedFile(path, target.Id.ToString());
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
        if (El is null || !File.Exists(El.FilePath)) return false;
        using var client = Ctx.CreateHttpClient();
        var target = await FetchTargetAssetAsync(client, ct);
        if (target is not null)
            return target.Size != new FileInfo(El.FilePath).Length;
        if (!string.IsNullOrEmpty(GetConfig().GetValueOrDefault("repo_filename"))) return null;
        return false;
    }
}
