using Avalonia;
using Gearlever.Core;
using Gearlever.Core.Services;

namespace Gearlever.App;

public static class Program
{
    public static GearContext Context { get; private set; } = null!;
    public static string[] StartupFiles { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        AppPaths paths;
        GearContext ctx;
        try
        {
            paths = new AppPaths();
            ctx = new GearContext(paths);
            Context = ctx;
            AppMigrator.MigrateIfNeeded(ctx);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Failed to initialize Gear Lever: " + ex);
            return 1;
        }

        if (CliRunner.IsCliInvocation(args))
        {
            var code = CliRunner.RunAsync(args, ctx).GetAwaiter().GetResult();
            return code;
        }

        StartupFiles = CollectGuiFiles(args);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(Array.Empty<string>());
        ctx.CleanupTmp();
        return 0;
    }

    private static string[] CollectGuiFiles(string[] args)
    {
        var files = new List<string>();
        foreach (var arg in args)
        {
            if (arg.StartsWith('-')) continue;
            var candidate = arg;
            if (candidate.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                try { candidate = new Uri(candidate).LocalPath; }
                catch { continue; }
            }
            if (File.Exists(candidate) && Context.Provider.CanInstallFile(candidate))
                files.Add(Path.GetFullPath(candidate));
        }
        return files.ToArray();
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();
}
