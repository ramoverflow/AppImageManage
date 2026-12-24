using System.Text.Json;
using Gearlever.Core.Config;
using Gearlever.Core.Update;

namespace Gearlever.Core.Services;

/// <summary>
/// Migrates legacy v1/v2 configuration (settings.json + apps.json) when ~/.config/gearlever.conf
/// does not exist yet, mirroring the Python app's migrate_to_v2_config().
/// </summary>
public static class AppMigrator
{
    public static void MigrateIfNeeded(GearContext ctx)
    {
        if (ctx.Config.Exists) return;
        Log.Info("Migrating legacy configuration to gearlever.conf");

        var bgUpdate = false;
        try
        {
            if (File.Exists(ctx.Paths.LegacySettingsJson))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(ctx.Paths.LegacySettingsJson));
                if (doc.RootElement.TryGetProperty("fetch-updates-in-background", out var v))
                    bgUpdate = v.ValueKind == JsonValueKind.True;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("Could not read legacy settings.json: " + ex.Message);
        }
        ctx.Config.SetDefault("fetch-updates-in-background", bgUpdate ? "yes" : "no");

        List<Models.AppImageElement> installed;
        try
        {
            installed = ctx.Provider.ListInstalled();
        }
        catch (Exception ex)
        {
            Log.Warn("Legacy app scan failed: " + ex.Message);
            return;
        }

        foreach (var app in installed)
        {
            try
            {
                var legacy = LegacyConfig.ReadAppConfig(app.Name);
                if (legacy is null || legacy.Value.ValueKind != JsonValueKind.Object) continue;
                var root = legacy.Value;
                var website = root.TryGetProperty("website", out var w) && w.ValueKind == JsonValueKind.String
                    ? w.GetString() ?? ""
                    : "";
                ctx.Config.SetAppConfig(app, new Dictionary<string, string> { ["website"] = website });

                if (root.TryGetProperty("manager", out var mgr) && mgr.ValueKind == JsonValueKind.String)
                {
                    var managerName = mgr.GetString();
                    if (!string.IsNullOrEmpty(managerName))
                    {
                        try
                        {
                            var type = UpdateManagerChecker.GetModelTypeByName(managerName);
                            var manager = UpdateManagerChecker.Create(type, new UpdateManagerOptions
                            {
                                Context = ctx,
                                El = app,
                            });
                            manager.MigrateV2();
                        }
                        catch (Exception ex)
                        {
                            Log.Warn($"Update config migration skipped for {app.Name}: {ex.Message}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Legacy migration failed for {app.Name}: {ex.Message}");
            }
        }
    }
}
