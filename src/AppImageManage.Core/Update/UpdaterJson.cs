using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AppImageManage.Core.Update;

public sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")] public string? TagName { get; set; }
    [JsonPropertyName("draft")] public bool Draft { get; set; }
    [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
    [JsonPropertyName("assets")] public List<GitHubAsset> Assets { get; set; } = new();
}

public sealed class GitHubAsset
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("digest")] public string? Digest { get; set; }
}

public sealed class GitLabRelease
{
    [JsonPropertyName("assets")] public GitLabAssets Assets { get; set; } = new();
}

public sealed class GitLabAssets
{
    [JsonPropertyName("links")] public List<GitLabLink> Links { get; set; } = new();
}

public sealed class GitLabLink
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("direct_asset_url")] public string DirectAssetUrl { get; set; } = "";
    [JsonPropertyName("url")] public string? Url { get; set; }
}

public sealed class CodebergRelease
{
    [JsonPropertyName("assets")] public List<CodebergAsset> Assets { get; set; } = new();
}

public sealed class CodebergAsset
{
    [JsonPropertyName("id")] public long Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("size")] public long Size { get; set; }
    [JsonPropertyName("browser_download_url")] public string BrowserDownloadUrl { get; set; } = "";
}

public sealed class ForgejoRelease
{
    [JsonPropertyName("draft")] public bool Draft { get; set; }
    [JsonPropertyName("assets")] public List<CodebergAsset> Assets { get; set; } = new();
}

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(List<GitHubRelease>))]
[JsonSerializable(typeof(GitLabRelease))]
[JsonSerializable(typeof(List<GitLabRelease>))]
[JsonSerializable(typeof(CodebergRelease))]
[JsonSerializable(typeof(List<CodebergRelease>))]
[JsonSerializable(typeof(ForgejoRelease))]
[JsonSerializable(typeof(List<ForgejoRelease>))]
internal partial class UpdaterJsonContext : JsonSerializerContext
{
}

internal static class UpdaterJson
{
    public static async Task<T?> GetAsync<T>(HttpClient client, string url, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        var text = await Services.HttpNetwork.GetStringAsync(client, url, ct);
        return JsonSerializer.Deserialize(text, typeInfo);
    }
}
