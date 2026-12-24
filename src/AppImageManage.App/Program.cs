using Avalonia;
using AppImageManage.Core;
using AppImageManage.Core.Services;
using AppImageManage.App.Services;

namespace AppImageManage.App;

public static class Program
{
    public static CoreContext Context { get; private set; } = null!;
    public static string[] StartupFiles { get; private set; } = Array.Empty<string>();

    [STAThread]
    public static int Main(string[] args)
    {
        AppPaths paths;
        CoreContext ctx;
        try
        {
            paths = new AppPaths();
            ctx = new CoreContext(paths);
            Context = ctx;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Failed to initialize AppImageManage: " + ex);
            return 1;
        }

        if (CliRunner.IsCliInvocation(args))
        {
            var code = CliRunner.RunAsync(args, ctx).GetAwaiter().GetResult();
            return code;
        }

        StartupFiles = CollectGuiFiles(args);
        NativeLibraryBootstrap.EnsureForGui(args);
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
