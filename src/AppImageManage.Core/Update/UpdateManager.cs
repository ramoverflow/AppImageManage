using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Net.Http;
using System.Text.RegularExpressions;
using AppImageManage.Core.Config;
using AppImageManage.Core.Models;
using AppImageManage.Core.Security;
using AppImageManage.Core.Services;
using AppImageManage.Core.Util;

namespace AppImageManage.Core.Update;

public sealed record ConfigField(string Key, string Label, bool IsBool, string Placeholder = "");

public readonly record struct DownloadedFile(string FilePath, string Identifier);

public sealed class UpdateManagerOptions
{
    public AppImageElement? El { get; init; }
    public string? Embedded { get; init; }
    public CoreContext Context { get; init; } = null!;
}

public abstract class UpdateManager
{
    protected static readonly RegexCompat IsX86 = new(@"(\-|\_|\.)x86(\-|\_|\.)", RegexOptions.IgnoreCase);
    protected static readonly RegexCompat IsArm = new(@"(\-|\_|\.)(arm64|aarch64|armv7l)(\-|\_|\.)", RegexOptions.IgnoreCase);

    protected CancellationTokenSource? Cts;
    protected string? LastDownloadFile;

    protected UpdateManager(UpdateManagerOptions options)
    {
        El = options.El;
        Embedded = options.Embedded;
        Ctx = options.Context;
    }

    public AppImageElement? El { get; }
    public string? Embedded { get; }
    public CoreContext Ctx { get; }
    public abstract string Name { get; }
    public abstract string Label { get; }
    public virtual string? HandlesEmbedded => null;
    public virtual IReadOnlyList<ConfigField> Fields => Array.Empty<ConfigField>();

    public string DownloadFolder => Ctx.DownloadFolder;
    public static string SystemArch => Provider.AppImageProvider.CurrentSystemArchitecture;

    public Dictionary<string, string> GetConfig() =>
        Ctx.Config.GetAppUpdateConfig(El?.FilePath ?? "");

    public virtual Dictionary<string, object> GetConfigTemplate()
    {
        var result = new Dictionary<string, object>();
        foreach (var f in Fields)
            result[f.Key] = f.IsBool ? false : "";
        return result;
    }

    public virtual Dictionary<string, string> GetCurrentFieldValues()
    {
        var config = GetConfig();
        var result = new Dictionary<string, string>();
        foreach (var f in Fields)
            result[f.Key] = config.TryGetValue(f.Key, out var v) ? v : (f.IsBool ? "False" : "");
        return result;
    }

    public virtual void ValidateConfig(IDictionary<string, string> config) { }

    public abstract Task<bool?> IsUpdateAvailableAsync(CancellationToken ct = default);
    public abstract Task<DownloadedFile> DownloadAsync(Action<DownloadProgress> progress, CancellationToken ct = default);
    public abstract void CancelDownload();

    public virtual void Cleanup()
    {
        if (LastDownloadFile is not null)
        {
            try { if (File.Exists(LastDownloadFile)) File.Delete(LastDownloadFile); } catch { /* ignore */ }
            LastDownloadFile = null;
        }
    }

    protected CancellationToken BeginDownload(CancellationToken external)
    {
        Cts?.Cancel();
        Cts?.Dispose();
        Cts = CancellationTokenSource.CreateLinkedTokenSource(external);
        return Cts.Token;
    }

    protected void EndDownload()
    {
        Cts?.Dispose();
        Cts = null;
    }

    protected static string Cfg(IDictionary<string, string> d, string key) => d.TryGetValue(key, out var v) ? v ?? "" : "";

    protected static Task<T?> GetJsonAsync<T>(HttpClient client, string url, JsonTypeInfo<T> typeInfo, CancellationToken ct) =>
        UpdaterJson.GetAsync(client, url, typeInfo, ct);

    /// <summary>Architecture aware asset selection shared by release based managers.</summary>
    public static T? PickByArchitecture<T>(IReadOnlyList<T> candidates, Func<T, string> nameSelector)
    {
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count == 0) return default;

        var arch = SystemArch;
        if (arch == "x86_64")
        {
            foreach (var t in candidates)
            {
                var name = nameSelector(t);
                if (IsX86.IsMatch(name) || !IsArm.IsMatch(name)) return t;
            }
        }
        else if (arch is "aarch64" or "arm64" or "armv7l")
        {
            foreach (var t in candidates)
            {
                var name = nameSelector(t);
                if (IsArm.IsMatch(name) || !IsX86.IsMatch(name)) return t;
            }
        }
        return default;
    }

    protected static async Task<(string text, string header)> FetchZsyncAsync(HttpClient client, string url, CancellationToken ct)
    {
        var text = await HttpNetwork.GetStringAsync(client, url, ct);
        var header = text.Split("\n\n", 2)[0];
        return (text, header);
    }

    protected static string? ParseZsyncSha1(string header)
    {
        var match = System.Text.RegularExpressions.Regex.Match(header, @"SHA-1:\s*([0-9a-fA-F]{40})");
        return match.Success ? match.Groups[1].Value.ToLowerInvariant() : null;
    }

    protected async Task<(string filePath, string etag)> DownloadViaStaticAsync(
        string url, Action<DownloadProgress> progress, CancellationToken ct, string? embedded = null)
    {
        var staticManager = new StaticFileUpdater(new UpdateManagerOptions
        {
            El = El,
            Context = Ctx,
            Embedded = embedded,
        })
        {
            PresetUrl = url,
        };
        var result = await staticManager.DownloadAsync(progress, ct);
        LastDownloadFile = result.FilePath;
        return (result.FilePath, result.Identifier);
    }
}

public static class UpdateManagerChecker
{
    public static IReadOnlyList<Type> GetModelTypes() =>
    [
        typeof(StaticFileUpdater),
        typeof(GithubUpdater),
        typeof(GitlabUpdater),
        typeof(CodebergUpdater),
        typeof(FtpUpdater),
        typeof(ForgejoUpdater),
    ];

    public static IReadOnlyList<UpdateManager> GetModels(CoreContext ctx) =>
        GetModelTypes().Select(t => Create(t, new UpdateManagerOptions { Context = ctx })).ToList();

    public static UpdateManager Create(Type type, UpdateManagerOptions options)
    {
        if (type == typeof(StaticFileUpdater)) return new StaticFileUpdater(options);
        if (type == typeof(GithubUpdater)) return new GithubUpdater(options);
        if (type == typeof(GitlabUpdater)) return new GitlabUpdater(options);
        if (type == typeof(CodebergUpdater)) return new CodebergUpdater(options);
        if (type == typeof(FtpUpdater)) return new FtpUpdater(options);
        if (type == typeof(ForgejoUpdater)) return new ForgejoUpdater(options);
        throw new ArgumentException("Unknown update manager: " + type.Name);
    }

    public static Type GetModelTypeByName(string name) => name switch
    {
        "StaticFileUpdater" => typeof(StaticFileUpdater),
        "GithubUpdater" => typeof(GithubUpdater),
        "GitlabUpdater" => typeof(GitlabUpdater),
        "CodebergUpdater" => typeof(CodebergUpdater),
        "FTPUpdater" => typeof(FtpUpdater),
        "ForgejoUpdater" => typeof(ForgejoUpdater),
        _ => throw new ArgumentException("Invalid model name: " + name),
    };

    public static UpdateManager GetModelByName(CoreContext ctx, string name)
    {
        foreach (var type in GetModelTypes())
        {
            var instance = Create(type, new UpdateManagerOptions { Context = ctx });
            if (instance.Name == name) return instance;
        }
        throw new ArgumentException("Invalid model name: " + name);
    }

    public static (Type Type, string Name, string Label) Describe(Type type, CoreContext ctx)
    {
        var instance = Create(type, new UpdateManagerOptions { Context = ctx });
        return (type, instance.Name, instance.Label);
    }

    public static UpdateManager? CheckUrlForApp(CoreContext ctx, AppImageElement el)
    {
        var appConf = ctx.Config.GetAppUpdateConfig(el.FilePath);
        var managerName = appConf.GetValueOrDefault("manager");
        string? embeddedUrl = null;
        Type? model = null;

        if (!string.IsNullOrEmpty(managerName))
        {
            model = GetModelTypeByName(managerName);
        }
        else
        {
            var embedded = CheckAppEmbeddedUrl(el);
            if (!string.IsNullOrEmpty(embedded))
            {
                foreach (var type in GetModelTypes())
                {
                    var probe = Create(type, new UpdateManagerOptions { Context = ctx });
                    if (!string.IsNullOrEmpty(probe.HandlesEmbedded) &&
                        embedded.StartsWith(probe.HandlesEmbedded, StringComparison.Ordinal))
                    {
                        Log.Debug($"Checking embedded url with {probe.Name}");
                        model = type;
                        embeddedUrl = embedded;
                        break;
                    }
                }
            }
        }

        if (model is null) return null;
        return Create(model, new UpdateManagerOptions { Context = ctx, El = el, Embedded = embeddedUrl });
    }

    public static string? CheckAppEmbeddedUrl(AppImageElement el)
    {
        try
        {
            // Managed ELF section reader: works without readelf(1), e.g. inside Flatpak/AppImage.
            var strings = ElfUtil.ReadSectionStrings(el.FilePath, ".upd_info");
            if (strings.Count > 0)
            {
                var joined = string.Join(' ', strings);
                var gh = System.Text.RegularExpressions.Regex.Match(joined, @"gh-releases-zsync\|[^\s]+\.zsync");
                if (gh.Success) return gh.Value.Trim();
                var link = System.Text.RegularExpressions.Regex.Match(joined, @"zsync\|https?://[^\s]+");
                if (link.Success) return link.Value.Trim();
            }

            // Optional fallback for unusual ELF layouts that the managed reader could not parse.
            if (ProcessRunner.FindOnPath("readelf") is null) return null;
            var result = ProcessRunner.Run(["readelf", "--string-dump=.upd_info", "--wide", el.FilePath], timeoutMs: 15000);
            var output = result.StdOut.Replace('\n', ' ') + " ";

            // gh-releases-zsync|owner|repo|latest|name.zsync
            var ghFallback = System.Text.RegularExpressions.Regex.Match(output, @"gh-releases-zsync\|.*(\.zsync)");
            if (ghFallback.Success) return ghFallback.Value.Trim();

            // zsync|https://...
            var linkFallback = System.Text.RegularExpressions.Regex.Match(output, @"\szsync\|http(.*)\s");
            if (linkFallback.Success) return linkFallback.Value.Trim();
            return null;
        }
        catch (Exception ex)
        {
            Log.Debug("Embedded update info detection failed: " + ex.Message);
            return null;
        }
    }
}

/// <summary>Small wrapper so regexes can be used in static field initializers with options.</summary>
public sealed class RegexCompat
{
    private readonly System.Text.RegularExpressions.Regex _regex;
    public RegexCompat(string pattern, System.Text.RegularExpressions.RegexOptions options) =>
        _regex = new System.Text.RegularExpressions.Regex(pattern, options | System.Text.RegularExpressions.RegexOptions.Compiled);
    public bool IsMatch(string input) => _regex.IsMatch(input);
}

internal static class DownloadHelpers
{
    public static async Task<(string path, string etag)> DownloadHttpToFileAsync(
        HttpClient client,
        string url,
        string destination,
        Action<DownloadProgress> progress,
        CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        var etag = response.Headers.ETag?.Tag?.Trim('"') ?? "";
        if (string.IsNullOrEmpty(etag) && response.Headers.TryGetValues("etag", out var values))
            etag = values.FirstOrDefault() ?? "";
        var total = response.Content.Headers.ContentLength ?? 0;
        if (total <= 0 && response.Headers.TryGetValues("content-length", out var cl) &&
            long.TryParse(cl.FirstOrDefault(), out var parsed))
            total = parsed;

        if (File.Exists(destination)) File.Delete(destination);

        var sw = Stopwatch.StartNew();
        var lastReport = TimeSpan.Zero;
        long lastBytes = 0;
        long received = 0;
        var buffer = new byte[81920];

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            while (true)
            {
                var read = await stream.ReadAsync(buffer, ct);
                if (read <= 0) break;
                await file.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;

                var now = sw.Elapsed;
                if (now - lastReport >= TimeSpan.FromMilliseconds(100))
                {
                    var dt = Math.Max((now - lastReport).TotalSeconds, 0.001);
                    var speed = (received - lastBytes) / dt;
                    lastReport = now;
                    lastBytes = received;
                    progress(new DownloadProgress(received, total, speed));
                }
            }
            await file.FlushAsync(ct);
        }
        catch (OperationCanceledException)
        {
            TryDelete(destination);
            throw new DownloadInterruptedException();
        }
        catch (Exception)
        {
            TryDelete(destination);
            throw;
        }

        if (received == 0 || (total > 0 && new FileInfo(destination).Length < total))
        {
            TryDelete(destination);
            throw new DownloadInterruptedException();
        }

        progress(new DownloadProgress(received, total, 0));
        return (destination, etag);
    }

    public static void TryDelete(string? path)
    {
        try { if (!string.IsNullOrEmpty(path) && File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
    }
}
