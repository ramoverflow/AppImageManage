using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gearlever.Core.Config;
using Gearlever.Core.Models;
using Gearlever.Core.Provider;
using Gearlever.Core.Services;
using Gearlever.Core.Update;

namespace Gearlever.Core.Services;

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(InstalledJsonDocument))]
[JsonSerializable(typeof(UpdatesJsonDocument))]
internal partial class CliJsonContext : JsonSerializerContext
{
}

public sealed class AppJson
{
    [JsonPropertyName("name")] public string Name { get; set; } = "";
    [JsonPropertyName("path")] public string Path { get; set; } = "";
    [JsonPropertyName("desktop_id")] public string? DesktopId { get; set; }
    [JsonPropertyName("current_version")] public string? CurrentVersion { get; set; }
    [JsonPropertyName("available_version")] public string? AvailableVersion { get; set; }
    [JsonPropertyName("download_size")] public long? DownloadSize { get; set; }
    [JsonPropertyName("manager")] public string? Manager { get; set; }
    [JsonPropertyName("embedded_source")] public bool EmbeddedSource { get; set; }
    [JsonPropertyName("running")] public bool? Running { get; set; }
}

public sealed class InstalledJsonDocument
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("installed")] public List<AppJson> Installed { get; set; } = new();
}

public sealed class UpdatesJsonDocument
{
    [JsonPropertyName("schema_version")] public int SchemaVersion { get; set; } = 1;
    [JsonPropertyName("updates")] public List<AppJson> Updates { get; set; } = new();
}

public static class CliRunner
{
    public const string FetchUpdatesArg = "fetch-updates";

    private static readonly (string Name, string Description)[] Options =
    [
        ("integrate", "Integrate an AppImage file"),
        ("update", "Update an AppImage file"),
        ("remove", "Trashes an AppImage, its .desktop file and icons"),
        ("remove-all", "Removes all AppImages"),
        ("list-installed", "List integrated apps"),
        ("list-updates", "List available updates"),
        ("list-update-managers", "List available update managers"),
        ("set-update-url", "(DEPRECATED, use set-update-source instead) Set a custom update url"),
        ("set-update-source", "Set a custom update source"),
        (FetchUpdatesArg, "Fetch updates in the background and sends a desktop notification, used on system startup"),
    ];

    public static bool IsCliInvocation(string[] args)
    {
        if (args.Length == 0) return false;
        var first = args[0];
        if (first == "--help" || first == "-h") return true;
        if (!first.StartsWith("--", StringComparison.Ordinal)) return false;
        var name = first[2..];
        return Options.Any(o => o.Name == name);
    }

    public static async Task<int> RunAsync(string[] rawArgs, GearContext ctx)
    {
        var args = new List<string>(rawArgs);
        // --proxy <url> / --proxy=<url> / --no-proxy work with every CLI command.
        var proxyMode = ExtractProxyOption(args, out var proxyValue);
        if (proxyMode == ProxyOption.Remove)
        {
            // If parsing consumed an invalid proxy option, fail loudly.
            if (proxyValue is null) return 1;
            ctx.ProxyOverride = ProxyConfig.ParseOverride(proxyValue);
        }

        if (args.Count == 0) return 1;
        var option = args[0];
        var name = option.StartsWith("--", StringComparison.Ordinal) ? option[2..] : "";
        if (!Options.Any(o => o.Name == name))
        {
            if (option is "--help" or "-h")
            {
                await PrintGlobalHelpAsync(ctx);
                return 0;
            }
            await PrintGlobalHelpAsync(ctx);
            return 1;
        }

        try
        {
            ctx.EnsureTmpDirs();
            switch (name)
            {
                case "integrate": return await IntegrateAsync(ctx, args);
                case "update": return await UpdateAsync(ctx, args);
                case "remove": return await RemoveAsync(ctx, args);
                case "remove-all": return await RemoveAllAsync(ctx, args);
                case "list-installed": return await ListInstalledAsync(ctx, args);
                case "list-updates": return await ListUpdatesAsync(ctx, args);
                case "list-update-managers": return await ListUpdateManagersAsync(ctx, args);
                case "set-update-source":
                case "set-update-url":
                    return await SetUpdateSourceAsync(ctx, args);
                case FetchUpdatesArg:
                    await BackgroundUpdatesFetcher.FetchAsync(ctx);
                    return 0;
                default:
                    return 1;
            }
        }
        catch (CliExitException ex)
        {
            return ex.ExitCode;
        }
        catch (InternalError ex)
        {
            Console.Error.WriteLine("Error: " + ex.UserMessage);
            return 1;
        }
        catch (Exception ex)
        {
            Log.Error("CLI error", ex);
            Console.Error.WriteLine("Error: " + ex.Message);
            return 1;
        }
        finally
        {
            ctx.CleanupTmp();
        }
    }

    private enum ProxyOption { None, Remove }
    private const ProxyOption None = ProxyOption.None;

    private static ProxyOption ExtractProxyOption(List<string> args, out string? value)
    {
        value = null;
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a == "--no-proxy")
            {
                value = "none";
                args.RemoveAt(i);
                return ProxyOption.Remove;
            }
            if (a == "--proxy")
            {
                if (i + 1 >= args.Count)
                {
                    Console.Error.WriteLine("Error: --proxy requires a value");
                    return ProxyOption.Remove;
                }
                value = args[i + 1];
                args.RemoveAt(i + 1);
                args.RemoveAt(i);
                return ProxyOption.Remove;
            }
            if (a.StartsWith("--proxy=", StringComparison.Ordinal))
            {
                value = a["--proxy=".Length..];
                args.RemoveAt(i);
                return ProxyOption.Remove;
            }
        }
        return None;
    }

    // ------------------------------------------------------------------
    // Interactive helpers
    // ------------------------------------------------------------------

    private static string Ask(string message, string[] options)
    {
        while (true)
        {
            Console.Out.Write(message.TrimEnd() + " ");
            Console.Out.Flush();
            var input = Console.ReadLine();
            if (input is null)
            {
                Console.Out.WriteLine();
                return options[0];
            }
            if (options.Contains(input)) return input;
        }
    }

    private static string AskWithAllowed(string message, string[] options)
    {
        while (true)
        {
            Console.Out.Write(message.TrimEnd() + " ");
            Console.Out.Flush();
            var input = Console.ReadLine();
            if (input is null) return options[0];
            if (options.Contains(input)) return input;
        }
    }

    // ------------------------------------------------------------------
    // Integrate
    // ------------------------------------------------------------------

    private static async Task<int> IntegrateAsync(GearContext ctx, List<string> args)
    {
        var help = new List<(string, string)>
        {
            ("--keep-both", "If a name conflict occurs, keeps both files (default behaviour)"),
            ("--replace", "If a name conflict occurs, replaces the old file with the one that you are currently integrating"),
            ("--yes | -y", "Skips any interactive question and integrates the file"),
            ("--update-url <url>", "Set a custom URL for updates"),
        };
        if (PrintHelpIfRequested(args, help, "Usage: --integrate <file_path>")) return 0;

        var file = GetFileFromArgs(ctx, args);
        var el = ctx.Provider.CreateListElementFromFile(file);
        if (ctx.Provider.IsInstalled(el))
        {
            Console.Out.WriteLine("This AppImage is already integrated");
            return 0;
        }

        el.UpdateLogic = AppImageUpdateLogic.Keep;
        ctx.Provider.RefreshData(el);
        if (args.Contains("--replace")) el.UpdateLogic = AppImageUpdateLogic.Replace;

        var manager = UpdateManagerChecker.CheckUrlForApp(ctx, el);
        var alreadyInstalled = ctx.Provider.ListInstalled().FirstOrDefault(a => a.Name == el.Name);

        var assumeYes = args.Contains("--yes") || args.Contains("-y");
        if (!assumeYes)
        {
            PrintTable(new List<List<string>>
            {
                new() { "Name", el.Name },
                new() { "Version", el.Version ?? "Not specified" },
                new() { "Description", string.IsNullOrEmpty(el.Description) ? "None" : el.Description },
                new() { "Update Source", manager is null ? "None" : manager.Name },
            });
            var ans = Ask("\nDo you really want to integrate this AppImage? (y/N)", ["y", "Y", "n", "N"]);
            if (ans.ToLowerInvariant() != "y") return 0;

            if (alreadyInstalled is not null)
            {
                var choice = Ask("\nAnother version of this app is already integrated.\nHow do you want to proceed? ((K)eep both/(R)eplace):", ["k", "r", "K", "R"]);
                if (choice.ToLowerInvariant() == "r")
                {
                    el.UpdateLogic = AppImageUpdateLogic.Replace;
                    el.UpdatingFrom = alreadyInstalled;
                }
                else
                {
                    el.UpdateLogic = AppImageUpdateLogic.Keep;
                }
            }
        }
        else if (el.UpdateLogic == AppImageUpdateLogic.Replace && alreadyInstalled is not null)
        {
            el.UpdatingFrom = alreadyInstalled;
        }

        // Optional --update-url <url> compatibility flag: save a StaticFileUpdater config after install.
        string? updateUrl = null;
        var idx = args.IndexOf("--update-url");
        if (idx >= 0 && idx + 1 < args.Count) updateUrl = args[idx + 1];

        ctx.Provider.InstallFile(el);
        if (!string.IsNullOrEmpty(updateUrl))
        {
            var staticManager = new StaticFileUpdater(new UpdateManagerOptions { Context = ctx, El = el });
            try
            {
                var conf = new Dictionary<string, string> { ["url"] = updateUrl };
                staticManager.ValidateConfig(conf);
                ctx.Config.SetAppUpdateConfig(el, staticManager.Name, conf);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Warning: update URL not saved: " + ex.Message);
            }
        }
        Console.Out.WriteLine($"{el.FilePath} was integrated successfully");
        await Task.CompletedTask;
        return 0;
    }

    // ------------------------------------------------------------------
    // Update
    // ------------------------------------------------------------------

    private static async Task<int> UpdateAsync(GearContext ctx, List<string> args)
    {
        var help = new List<(string, string)>
        {
            ("--yes | -y", "Skips any interactive question"),
            ("--force", "Forces updates for running applications"),
            ("--all", "Updates all AppImages"),
            ("--proxy <url>", "Use a proxy for this update (http/https/socks5, or 'none')"),
        };
        if (PrintHelpIfRequested(args, help, "Usage: --update <file_path>")) return 0;

        var assumeYes = args.Contains("-y") || args.Contains("--yes");
        var updateAll = args.Contains("--all");
        var force = args.Contains("--force");

        if (!await HttpNetwork.CheckInternetAsync(ctx.EffectiveProxy))
        {
            Console.Out.WriteLine("Internet connection not available");
            return 1;
        }

        var updates = new List<AppImageElement>();
        if (updateAll)
        {
            await ListUpdatesAsync(ctx, new List<string>());
            if (!assumeYes)
            {
                var ans = Ask("\nDo you really want to update all AppImages? (y/N)", ["y", "Y", "n", "N"]);
                if (ans.ToLowerInvariant() != "y") return 0;
            }
            assumeYes = true;

            foreach (var el in ctx.Provider.ListInstalled())
            {
                var manager = UpdateManagerChecker.CheckUrlForApp(ctx, el);
                if (manager is null) continue;
                try
                {
                    if (await manager.IsUpdateAvailableAsync() == true) updates.Add(el);
                }
                catch (Exception ex)
                {
                    Log.Error("Update check failed", ex);
                }
            }
        }
        else
        {
            var file = GetFileFromArgs(ctx, args);
            var el = GetListElementFromGFile(ctx, file);
            updates.Add(el);
        }

        if (updates.Count == 0) return 0;

        foreach (var el in updates)
        {
            if (ctx.Provider.IsAppRunning(el) && !force)
            {
                Console.Out.WriteLine($"{el.FilePath} was skipped because the application is running; use --force to skip this check.");
                continue;
            }

            var manager = UpdateManagerChecker.CheckUrlForApp(ctx, el);
            if (manager is null)
            {
                Console.Out.WriteLine("No update method was found for this AppImage");
                return 0;
            }

            if (!assumeYes)
            {
                var ans = Ask("Do you really want to update this AppImage? (y/N)", ["y", "Y", "n", "N"]);
                if (ans.ToLowerInvariant() != "y") return 0;
            }

            Console.Out.WriteLine($"Downloading update from: {manager.Name}");
            var result = await ctx.Provider.UpdateFromUrlAsync(manager, el, p =>
            {
                var percent = (int)Math.Round(p.Fraction * 100);
                Console.Out.Write($"\rStatus: {percent}%");
                Console.Out.Flush();
            });
            Console.Out.WriteLine();
            if (result is not null)
                Console.Out.WriteLine($"{el.FilePath} updated successfully");
            else
                Console.Out.WriteLine("Update cancelled");
        }
        return 0;
    }

    // ------------------------------------------------------------------
    // Remove
    // ------------------------------------------------------------------

    private static async Task<int> RemoveAsync(GearContext ctx, List<string> args)
    {
        var help = new List<(string, string)>
        {
            ("Usage: --remove <file_path>", ""),
            ("--delete", "Deletes the AppImage file from disk, instead of trashing it"),
            ("--yes | -y", "Skips any interactive question"),
        };
        if (PrintHelpIfRequested(args, help, "")) return 0;

        var file = GetFileFromArgs(ctx, args);
        var force = args.Contains("--delete");
        var assumeYes = args.Contains("-y") || args.Contains("--yes");
        var el = GetListElementFromGFile(ctx, file);
        if (!ctx.Provider.IsInstalled(el))
        {
            Console.Out.WriteLine("This AppImage is not integrated");
            return 1;
        }

        var q = "Do you really want to delete this AppImage?";
        if (force) q += " This action is irreversible";
        var ans = "n";
        if (!assumeYes) ans = Ask($"{q} (y/N)", ["y", "Y", "n", "N"]);
        if (ans.ToLowerInvariant() == "y" || assumeYes)
        {
            ctx.Provider.Uninstall(el, forceDelete: force);
            Console.Out.WriteLine($"{el.FilePath} was removed sucessfully");
        }
        await Task.CompletedTask;
        return 0;
    }

    private static async Task<int> RemoveAllAsync(GearContext ctx, List<string> args)
    {
        var help = new List<(string, string)>
        {
            ("Usage: --remove-all", ""),
            ("--yes | -y", "Skips any interactive question"),
        };
        if (PrintHelpIfRequested(args, help, "")) return 0;

        var assumeYes = args.Contains("-y") || args.Contains("--yes");
        var apps = ctx.Provider.ListInstalled();
        var q = "Do you really want to delete all AppImages?";
        var ans = "n";
        if (!assumeYes) ans = Ask($"{q} (y/N)", ["y", "Y", "n", "N"]);
        if (ans.ToLowerInvariant() == "y" || assumeYes)
        {
            foreach (var el in apps)
            {
                if (ctx.Provider.IsInstalled(el))
                {
                    Console.Out.WriteLine($"Removing {el.FilePath}");
                    ctx.Provider.Uninstall(el, forceDelete: true);
                }
            }
        }
        await Task.CompletedTask;
        return 0;
    }

    // ------------------------------------------------------------------
    // Set update source
    // ------------------------------------------------------------------

    private static async Task<int> SetUpdateSourceAsync(GearContext ctx, List<string> args)
    {
        var managerNames = string.Join(", ", UpdateManagerChecker.GetModelTypes().Select(t =>
            UpdateManagerChecker.Create(t, new UpdateManagerOptions { Context = ctx }).Name));

        if (args.Contains("--unset"))
        {
            var f = GetFileFromArgs(ctx, args);
            var unsetEl = ctx.Provider.CreateListElementFromFile(f);
            ctx.Config.DeleteAppUpdateConfig(unsetEl);
            await Task.CompletedTask;
            return 0;
        }

        var managerName = GetArgValue(args, "--manager");
        Type? selectedType = null;
        if (!string.IsNullOrEmpty(managerName))
        {
            try { selectedType = UpdateManagerChecker.GetModelTypeByName(managerName); }
            catch { selectedType = null; }
        }

        if (string.IsNullOrEmpty(managerName) || selectedType is null)
        {
            PrintHelpIfRequested(args, new List<(string, string)>
            {
                ("--manager <manager>", $"Specify an update manager between: {managerNames}"),
                ("--unset", "Unset a custom config for an app"),
            }, "Usage: --set-update-source <file_path> --manager <manager> [...OPTIONS]");
            Console.Out.WriteLine($"Error: \"{managerName}\" is not a valid update manager");
            return 1;
        }

        var templateManager = UpdateManagerChecker.Create(selectedType, new UpdateManagerOptions { Context = ctx });
        var template = templateManager.GetConfigTemplate();
        var helpRows = new List<(string, string)> { ($"--manager {managerName}", "") };
        foreach (var key in template.Keys) helpRows.Add(($"OPTION {key}=<value>", ""));
        if (PrintHelpIfRequested(args, helpRows, "Usage: --set-update-source <file_path> --manager <manager> [...OPTIONS]")) return 0;

        var file = GetFileFromArgs(ctx, args);
        var el = ctx.Provider.CreateListElementFromFile(file);
        var manager = UpdateManagerChecker.Create(selectedType, new UpdateManagerOptions { Context = ctx, El = el });
        var updateOptions = GetKeyPairs(args);

        if (template.Keys.OrderBy(k => k).SequenceEqual(updateOptions.Keys.OrderBy(k => k)) == false)
        {
            Console.Out.WriteLine("Missing or invalid update configuration, required keys: " + string.Join(", ", template.Keys));
            return 1;
        }

        var values = new Dictionary<string, string>();
        foreach (var (key, defaultValue) in template)
        {
            var raw = updateOptions[key];
            if (defaultValue is bool)
            {
                var lower = raw.ToLowerInvariant();
                if (lower is not ("0" or "1" or "false" or "true"))
                {
                    Console.Out.WriteLine($"{key} is not a boolean value, allowed values: 0/1/false/true");
                    return 1;
                }
                values[key] = IniBool.ToPythonBool(lower is "1" or "true");
            }
            else
            {
                values[key] = raw;
            }
        }

        manager.ValidateConfig(values);

        ctx.Config.DeleteAppUpdateConfig(el);
        ctx.Config.SetAppUpdateConfig(el, manager.Name, values);
        await Task.CompletedTask;
        return 0;
    }

    // ------------------------------------------------------------------
    // List commands
    // ------------------------------------------------------------------

    private static async Task<int> ListInstalledAsync(GearContext ctx, List<string> args)
    {
        if (PrintHelpIfRequested(args, new List<(string, string)>
            {
                ("--json", "Prints a versioned, machine-readable JSON document"),
            }, "")) return 0;

        var apps = ctx.Provider.ListInstalled();
        var jsonOutput = args.Contains("--json");
        var table = new List<List<string>>();
        var jsonDoc = new InstalledJsonDocument();

        foreach (var a in apps)
        {
            var manager = UpdateManagerChecker.CheckUrlForApp(ctx, a);
            if (jsonOutput)
            {
                jsonDoc.Installed.Add(MakeAppJson(ctx, a, manager));
                continue;
            }

            var updateMng = "UpdatesNotAvailable";
            if (manager is not null)
            {
                updateMng = manager.Name;
                if (!string.IsNullOrEmpty(manager.Embedded)) updateMng += "|embedded";
            }
            var v = a.Version ?? "Not specified";
            table.Add(new List<string> { a.Name, $"[{v}]", $"[{updateMng}]", a.FilePath });
        }

        if (jsonOutput)
            Console.Out.WriteLine(JsonSerializer.Serialize(jsonDoc, CliJsonContext.Default.InstalledJsonDocument));
        else
            PrintTable(table);
        await Task.CompletedTask;
        return 0;
    }

    private static async Task<int> ListUpdatesAsync(GearContext ctx, List<string> args)
    {
        if (PrintHelpIfRequested(args, new List<(string, string)>
            {
                ("--json", "Prints a versioned, machine-readable JSON document"),
            }, "")) return 0;

        var installed = ctx.Provider.ListInstalled();
        var table = new List<List<string>>();
        var jsonDoc = new UpdatesJsonDocument();
        var jsonOutput = args.Contains("--json");

        if (!await HttpNetwork.CheckInternetAsync(ctx.EffectiveProxy))
        {
            var writer = jsonOutput ? Console.Error : Console.Out;
            writer.WriteLine("Internet connection not available");
            return 1;
        }

        foreach (var el in installed)
        {
            var manager = UpdateManagerChecker.CheckUrlForApp(ctx, el);
            if (manager is null) continue;
            try
            {
                var available = await manager.IsUpdateAvailableAsync();
                if (available == true)
                {
                    if (jsonOutput)
                    {
                        jsonDoc.Updates.Add(MakeAppJson(ctx, el, manager));
                    }
                    else
                    {
                        var label = $"[Update available, {manager.Name}]";
                        if (!string.IsNullOrEmpty(manager.Embedded))
                            label = $"[Update available, {manager.Name}|embedded]";
                        table.Add(new List<string> { el.Name, label, el.FilePath });
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("Update check failed", ex);
            }
        }

        if (jsonOutput)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(jsonDoc, CliJsonContext.Default.UpdatesJsonDocument));
            return 0;
        }

        if (table.Count == 0) Console.Out.WriteLine("No updates available");
        else PrintTable(table);
        return 0;
    }

    private static async Task<int> ListUpdateManagersAsync(GearContext ctx, List<string> args)
    {
        if (PrintHelpIfRequested(args, new List<(string, string)>(), "")) return 0;
        var table = new List<List<string>>();
        foreach (var type in UpdateManagerChecker.GetModelTypes())
        {
            var manager = UpdateManagerChecker.Create(type, new UpdateManagerOptions { Context = ctx });
            table.Add(new List<string> { manager.Label, manager.Name });
        }
        PrintTable(table);
        await Task.CompletedTask;
        return 0;
    }

    private static AppJson MakeAppJson(GearContext ctx, AppImageElement el, UpdateManager? manager)
    {
        bool? running;
        try
        {
            running = ctx.Provider.IsAppRunning(el);
        }
        catch
        {
            running = null;
        }
        return new AppJson
        {
            Name = el.Name,
            Path = el.FilePath,
            DesktopId = string.IsNullOrEmpty(el.DesktopFilePath) ? null : Path.GetFileName(el.DesktopFilePath),
            CurrentVersion = el.Version,
            AvailableVersion = null,
            DownloadSize = null,
            Manager = manager?.Name,
            EmbeddedSource = manager is not null && !string.IsNullOrEmpty(manager.Embedded),
            Running = running,
        };
    }

    // ------------------------------------------------------------------
    // Arg helpers / output formatting
    // ------------------------------------------------------------------

    private static bool PrintHelpIfRequested(List<string> args, List<(string, string)> help, string text)
    {
        if (!args.Contains("--help")) return false;
        if (args.Count > 0)
        {
            var optName = args[0].StartsWith("--", StringComparison.Ordinal) ? args[0][2..] : "";
            var desc = Options.FirstOrDefault(o => o.Name == optName).Description;
            if (!string.IsNullOrEmpty(desc)) Console.Out.WriteLine(desc);
        }
        if (!string.IsNullOrEmpty(text)) Console.Out.WriteLine(text);
        if (help.Count > 0)
            PrintTable(help.Select(h => new List<string> { h.Item1, h.Item2 }).ToList());
        Console.Out.WriteLine("\nMore documentation available at https://gearlever.mijorus.it");
        return true;
    }

    private static async Task PrintGlobalHelpAsync(GearContext ctx)
    {
        Console.Out.WriteLine("Usage: gearlever [OPTION...]");
        Console.Out.WriteLine($"For a better user experience, please set `alias gearlever='flatpak run {AppPaths.AppId}'` in your .bashrc file");
        PrintTable(Options.Select(o => new List<string> { $"--{o.Name}", o.Description }).ToList());
        Console.Out.WriteLine("\nGlobal options:");
        PrintTable(new List<List<string>>
        {
            new() { "--proxy <url>", "Use a proxy for network operations (http/https/socks5/socks4, or 'none')" },
            new() { "--help", "Show this help" },
        });
        Console.Out.WriteLine("\nMore documentation available at https://gearlever.mijorus.it");
        await Task.CompletedTask;
    }

    private static void PrintTable(List<List<string>> table)
    {
        if (table.Count == 0) return;
        var longestRow = table.Max(r => r.Count);
        foreach (var r in table)
            while (r.Count < longestRow) r.Add("");

        var widths = new int[longestRow];
        for (var c = 0; c < longestRow; c++)
            widths[c] = table.Max(r => r[c]?.Length ?? 0) + 3;

        var sb = new StringBuilder();
        foreach (var row in table)
        {
            sb.Clear();
            for (var c = 0; c < longestRow; c++)
                sb.Append((row[c] ?? "").PadRight(widths[c]));
            Console.Out.WriteLine(sb.ToString());
        }
    }

    private static Dictionary<string, string> GetKeyPairs(List<string> args)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in args)
        {
            if (pair.StartsWith("--", StringComparison.Ordinal)) continue;
            var idx = pair.IndexOf('=');
            if (idx > 0)
                result[pair[..idx]] = pair[(idx + 1)..];
        }
        return result;
    }

    private static string? GetArgValue(List<string> args, string argName)
    {
        for (var i = 0; i < args.Count; i++)
        {
            if (args[i] != argName) continue;
            if (i + 1 >= args.Count)
            {
                Console.Out.WriteLine($"Error: {argName} requires a value");
                return null;
            }
            return args[i + 1];
        }
        return null;
    }

    private static string GetFileFromArgs(GearContext ctx, List<string> args)
    {
        for (var i = 0; i < args.Count; i++)
        {
            var a = args[i];
            if (a.StartsWith('-')) continue;
            if (i > 0 && args[i - 1] is "--manager" or "--update-url") continue;
            if (File.Exists(a) && ctx.Provider.CanInstallFile(a))
                return a;
        }
        Console.Error.WriteLine("Error: please specify a valid AppImage file");
        throw new CliExitException(1);
    }

    private static AppImageElement GetListElementFromGFile(GearContext ctx, string file)
    {
        var full = Path.GetFullPath(file);
        foreach (var a in ctx.Provider.ListInstalled())
        {
            if (Path.GetFullPath(a.FilePath) == full) return a;
        }
        Console.Error.WriteLine("Error: AppImage not integrated");
        throw new CliExitException(1);
    }
}

public sealed class CliExitException : Exception
{
    public CliExitException(int exitCode) : base("exit " + exitCode) => ExitCode = exitCode;
    public int ExitCode { get; }
}
