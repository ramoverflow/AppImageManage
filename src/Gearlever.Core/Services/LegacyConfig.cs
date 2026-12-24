using System.Text.Json;

namespace Gearlever.Core.Services;

/// <summary>Reader for the legacy v1/v2 JSON config in ~/.config/apps.json.</summary>
public static class LegacyConfig
{
    public static JsonElement? ReadAppConfig(string appName)
    {
        try
        {
            var paths = new AppPaths();
            if (!File.Exists(paths.LegacyAppsJson)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(paths.LegacyAppsJson));
            var key = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(appName));
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty(key, out var value))
                return value.Clone();
        }
        catch (Exception ex)
        {
            Log.Debug("Reading legacy apps.json failed: " + ex.Message);
        }
        return null;
    }
}

