using AppImageManage.Core;
using AppImageManage.Core.Config;
using AppImageManage.Core.Models;
using AppImageManage.Core.Provider;
using AppImageManage.Core.Security;
using AppImageManage.Core.Services;
using AppImageManage.Core.Update;
using AppImageManage.Core.Util;

namespace AppImageManage.Core.Tests;

internal static class Program
{
    private static int _passed;
    private static int _failed;

    private static void Check(bool condition, string name)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine("  PASS " + name);
        }
        else
        {
            _failed++;
            Console.WriteLine("  FAIL " + name);
        }
    }

    private static void Eq<T>(T actual, T expected, string name)
    {
        var ok = EqualityComparer<T>.Default.Equals(actual, expected);
        if (!ok) Console.WriteLine($"       expected: {expected}; actual: {actual}");
        Check(ok, name);
    }

    public static int Main()
    {
        TestShellWords();
        TestIniConfig();
        TestDesktopEntry();
        TestFnmatch();
        TestUpdaterHelpers();
        TestProxyConfig();
        TestElfHelpers();
        TestOperationContext();
        TestRunningAppClose();
        TestEndToEndInstall();
        Console.WriteLine($"\n{_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void TestShellWords()
    {
        Console.WriteLine("ShellWords");
        Eq(ShellWords.Quote("simple/path"), "simple/path", "quote safe");
        Eq(ShellWords.Quote("a b"), "'a b'", "quote space");
        Eq(ShellWords.Quote("it's"), "'it'\"'\"'s'", "quote apostrophe");
        Eq(ShellWords.Join(["prog", "a b", "--flag"]), "prog 'a b' --flag", "join");
        var tokens = ShellWords.Split("env FOO='a b' '/opt/My App/app' --x 'it'\"'\"'s'");
        Eq(tokens.Count, 5, "split count");
        Eq(tokens[0], "env", "split env");
        Eq(tokens[1], "FOO=a b", "split env value");
        Eq(tokens[2], "/opt/My App/app", "split quoted path");
        Eq(tokens[4], "it's", "split nested quote");
    }

    private static void TestIniConfig()
    {
        Console.WriteLine("IniConfig");
        const string text = """
            [DEFAULT]
            fetch-updates-in-background = no

            [app.abc]
            name = Foo
            file_path = /home/u/AppImages/Foo.appimage
            default_exec_arguments = --flag value

            [app.abc.update_manager]
            manager = GithubUpdater
            repo = owner/repo
            repo_filename = Foo-*.AppImage
            allow_prereleases = True
            """;
        var doc = IniDocument.Parse(text);
        Check(doc.HasSection("app.abc"), "has app section");
        Eq(doc.GetValue("app.abc", "name"), "Foo", "get name");
        Eq(doc.GetValue("app.abc", "default_exec_arguments"), "--flag value", "value with spaces");
        var update = doc.GetSection("app.abc.update_manager");
        Eq(update["manager"], "GithubUpdater", "manager");
        Check(IniBool.GetBool(update, "allow_prereleases"), "bool True");
        Eq(doc.GetValue("DEFAULT", "fetch-updates-in-background"), "no", "default section");

        var serialized = doc.Serialize();
        var reparsed = IniDocument.Parse(serialized);
        Eq(reparsed.GetValue("app.abc", "file_path"), "/home/u/AppImages/Foo.appimage", "roundtrip");
        Eq(AppPaths.Md5Hex("/home/u/AppImages/Foo.appimage").Length, 32, "md5 length");

        var tmp = Path.Combine(Path.GetTempPath(), "appimagemanage-ini-" + AppPaths.RandomString());
        var store = new ConfigStore(Path.Combine(tmp, "appimagemanage.conf"));
        var el = new AppImageElement { Name = "Foo", FilePath = "/tmp/Foo.appimage" };
        store.SetAppConfig(el, new Dictionary<string, string> { ["default_exec_arguments"] = "--foo" });
        var read = store.GetAppConfig(el.FilePath);
        Eq(read["default_exec_arguments"], "--foo", "store app config");
        Eq(read["name"], "Foo", "store injects name");
        store.SetAppUpdateConfig(el, "StaticFileUpdater", new Dictionary<string, string> { ["url"] = "https://example.com/a.AppImage" });
        Eq(store.GetAppUpdateConfig(el.FilePath)["manager"], "StaticFileUpdater", "store update manager");
        store.DeleteAppUpdateConfig(el);
        Eq(store.GetAppUpdateConfig(el.FilePath).Count, 0, "delete update config");
        store.DeleteAppConfig(el);
        Eq(store.GetAppConfig(el.FilePath).Count, 0, "delete app config");
        try { Directory.Delete(tmp, true); } catch { }
    }

    private static void TestDesktopEntry()
    {
        Console.WriteLine("DesktopEntry");
        const string text = """
            [Desktop Entry]
            Type=Application
            Name=My App
            Comment=Does things
            Exec=/old/app.AppImage --flag
            TryExec=/old/app.AppImage
            Icon=/icon.png
            Terminal=false
            Actions=Action1;Action2;

            [Desktop Action Action1]
            Name=Action 1
            Exec=/old/app.AppImage --action
            """;
        var entry = DesktopEntry.Parse(text);
        Check(entry.IsValid, "valid");
        Eq(entry.Name, "My App", "name");
        Eq(entry.Exec, "/old/app.AppImage --flag", "exec");
        Eq(entry.Actions.Count, 2, "actions");
        entry.Exec = "env A='b c' '/new/app.AppImage'";
        entry.Set("X-AppImage-Version", "1.2.3");
        var round = DesktopEntry.Parse(entry.GetText());
        Eq(round.Exec, "env A='b c' '/new/app.AppImage'", "exec roundtrip");
        Eq(round.Get("X-AppImage-Version"), "1.2.3", "custom key");
        Eq(entry.ActionExec("Action1"), "/old/app.AppImage --action", "action exec");
        Check(DesktopEntry.Parse("  [Desktop Entry]\nName=x").IsValid, "looks like desktop");
    }

    private static void TestFnmatch()
    {
        Console.WriteLine("Fnmatch");
        Check(Fnmatch.Matches("Foo-1.2-x86_64.AppImage", "foo-*.AppImage") == false, "star case sensitive");
        Check(Fnmatch.Matches("Foo-1.2-x86_64.AppImage", "Foo-*.AppImage".Replace(".AppImage", "*x86_64.AppImage")), "star match");
        Check(Fnmatch.Matches("App.AppImage", "App.????mage"), "question mark");
        Check(Fnmatch.Matches("abc1", "abc[0-9]"), "char class");
        Check(!Fnmatch.Matches("abcx", "abc[0-9]"), "char class reject");
    }

    private static void TestUpdaterHelpers()
    {
        Console.WriteLine("UpdaterHelper");
        var gh = GithubUpdater.ParseUrlData("https://github.com/owner/repo/releases/download/v1.0/App-1.0.AppImage");
        Check(gh is not null, "github url parsed");
        Eq(gh?.username, "owner", "gh owner");
        Eq(gh?.repo, "repo", "gh repo");
        Eq(gh?.filename, "App-1.0.AppImage", "gh filename");

        var embedded = GithubUpdater.ParseUrlData("gh-releases-zsync|neovim|neovim|latest|nvim-linux-x86_64.appimage.zsync");
        Check(embedded is not null, "embedded string parsed");
        Eq(embedded?.username, "neovim", "embedded owner");

        var gl = GitlabUpdater.GetUrlData("https://gitlab.com/librewolf-community/browser/appimage");
        Check(gl is not null, "gitlab url parsed");
        Eq(gl?.repo, "librewolf-community/browser/appimage", "gitlab repo path");
        Check(GitlabUpdater.GetUrlData("not-a-url") is null, "gitlab invalid");

        var cb = CodebergUpdater.GetUrlData("https://codeberg.org/JakobDev/pyproject-appimage");
        Eq(cb?.username, "JakobDev", "codeberg user");
        Eq(cb?.repo, "pyproject-appimage", "codeberg repo");
        Check(CodebergUpdater.GetUrlData("https://gitlab.com/a/b") is null, "codeberg rejects other host");

        var fj = ForgejoUpdater.GetUrlData("https://git.citron-emu.org/Citron/Emulator");
        Check(fj is not null, "forgejo url parsed");
        Eq(fj?.netloc, "git.citron-emu.org", "forgejo netloc");
        Eq(fj?.username, "Citron", "forgejo user");

        var args = AppImageProvider.ExtractTerminalArguments("env FOO='bar baz' /opt/app.AppImage --flag 'a b'");
        Eq(args.EnvVars.Count, 1, "terminal env count");
        Eq(args.EnvVars[0], "FOO=bar baz", "terminal env value");
        Eq(args.Executable, "/opt/app.AppImage", "terminal executable");
        Eq(args.Arguments.Count, 2, "terminal arg count");
        Eq(args.Arguments[1], "a b", "terminal quoted arg");

        Eq(AppImageProvider.RemoveSpecialChars("My_App.AppImage"), "My_App.AppImage", "special chars keeps word/dot");
        Eq(AppImageProvider.RemoveSpecialChars("a b$c.appimage"), "abc.appimage", "special chars stripped");
    }

    private static void TestProxyConfig()
    {
        Console.WriteLine("Proxy");
        Check(HttpNetwork.IsValidProxyUrl("http://127.0.0.1:7890"), "http proxy valid");
        Check(HttpNetwork.IsValidProxyUrl("socks5://127.0.0.1:1080"), "socks5 proxy valid");
        Check(HttpNetwork.IsValidProxyUrl("127.0.0.1:8080"), "bare host port valid");
        Check(HttpNetwork.IsValidProxyUrl("socks5h://localhost:1080"), "socks5h valid");
        Check(!HttpNetwork.IsValidProxyUrl("ftp://127.0.0.1:21"), "ftp proxy rejected");
        Check(!HttpNetwork.IsValidProxyUrl("not a url"), "garbage proxy rejected");
        Eq(HttpNetwork.NormalizeProxyUri("127.0.0.1:8080").Scheme, "http", "bare defaults to http");
        var cfg = ProxyConfig.ParseOverride("none");
        Check(cfg.IsNone, "override none");
        var custom = ProxyConfig.ParseOverride("socks5://127.0.0.1:1080");
        Check(custom.IsCustom, "override custom");
    }

    private static void TestElfHelpers()
    {
        Console.WriteLine("Elf");
        var demo = FindDemo();
        if (demo is null)
        {
            Console.WriteLine("  SKIP demo AppImage not found");
            return;
        }
        Check(ElfUtil.HasAppImageMagic(demo), "AppImage magic");
        Eq(ElfUtil.ReadMachine(demo), (ushort)62, "ELF machine x86_64");
        Eq(ElfUtil.AppImageType(demo), "2", "AppImage type 2");
        // Known SquashFS offset for the demo image used by the compatibility test suite.
        Eq(ElfUtil.ComputeAppImageOffset(demo), 189632UL, "AppImage section offset");
    }

    private static string? FindDemo()
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 8 && dir is not null; i++)
        {
            var candidate = Path.Combine(dir, "tests", "testfiles", "demo.AppImage");
            if (File.Exists(candidate)) return candidate;
            dir = Directory.GetParent(dir)?.FullName;
        }
        return null;
    }

    private static void TestOperationContext()
    {
        Console.WriteLine("Operation context snapshot");
        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldXdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var oldXdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var oldXdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var oldXdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var tempRoot = Path.Combine(Path.GetTempPath(), "appimagemanage-ctx-" + AppPaths.RandomString());
        Directory.CreateDirectory(tempRoot);
        try
        {
            Environment.SetEnvironmentVariable("HOME", tempRoot);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", null);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", null);

            var ctx = new CoreContext();
            var snapshot = ctx.Settings.Current.Clone();
            snapshot.AppImagesDefaultFolder = "/tmp/snapshot-apps";
            snapshot.MoveAppImageOnIntegration = false;
            snapshot.BlockUnsafeExtractor = false;
            const string proxyUrl = "socks5://127.0.0.1:1080";
            var fork = ctx.ForkForOperation(new ProxyConfig("custom", proxyUrl), snapshot);

            Eq(fork.EffectiveSettings.AppImagesDefaultFolder, "/tmp/snapshot-apps", "fork uses settings snapshot folder");
            Eq(fork.EffectiveSettings.MoveAppImageOnIntegration, false, "fork uses settings snapshot move flag");
            Eq(fork.EffectiveSettings.BlockUnsafeExtractor, false, "fork uses settings snapshot security flag");
            Check(ctx.EffectiveSettings.AppImagesDefaultFolder != "/tmp/snapshot-apps", "parent settings unchanged by snapshot");
            Check(ctx.EffectiveSettings.BlockUnsafeExtractor, "parent security setting unchanged");
            Check(fork.EffectiveProxy.IsCustom && fork.EffectiveProxy.Url == proxyUrl, "fork uses explicit proxy");
            Check(!ctx.EffectiveProxy.IsCustom, "parent proxy unchanged");
            Eq(fork.TmpDir, ctx.TmpDir, "fork shares temp directory");
            Eq(fork.ExtractionFolder, ctx.ExtractionFolder, "fork shares extraction folder");
            Eq(fork.DownloadFolder, ctx.DownloadFolder, "fork shares download folder");
            Check(!ReferenceEquals(fork.Provider, ctx.Provider), "fork has provider bound to snapshot");

            // Mutating the live settings store must not affect the forked snapshot.
            ctx.Settings.Update(s => s.AppImagesDefaultFolder = "/tmp/live-change");
            Eq(fork.EffectiveSettings.AppImagesDefaultFolder, "/tmp/snapshot-apps", "snapshot isolated from live settings");
            Check(ctx.EffectiveSettings.AppImagesDefaultFolder == "/tmp/live-change", "live settings updated");

            ctx.CleanupTmp();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", oldXdgConfig);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldXdgData);
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", oldXdgState);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", oldXdgCache);
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static void TestRunningAppClose()
    {
        Console.WriteLine("Running app detection / close");
        var tempRoot = Path.Combine(Path.GetTempPath(), "appimagemanage-run-" + AppPaths.RandomString());
        Directory.CreateDirectory(tempRoot);
        var fakeApp = Path.Combine(tempRoot, "fake.AppImage");
        System.Diagnostics.Process? process = null;
        try
        {
            var sleepPath = new[] { "/usr/bin/sleep", "/bin/sleep" }.FirstOrDefault(File.Exists);
            if (sleepPath is null)
            {
                Console.WriteLine("  SKIP sleep binary not found");
                return;
            }
            File.Copy(sleepPath, fakeApp, overwrite: true);
            File.SetUnixFileMode(fakeApp,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = fakeApp,
                ArgumentList = { "30" },
                UseShellExecute = false,
            });

            var ctx = new CoreContext(new AppPaths());
            var el = new AppImageElement { Name = "Fake", FilePath = fakeApp };
            var running = false;
            for (var i = 0; i < 30 && !running; i++)
            {
                running = ctx.Provider.IsAppRunning(el);
                if (!running) Thread.Sleep(100);
            }
            Check(running, "IsAppRunning detects running AppImage");

            var closed = ctx.Provider.CloseRunningAppAsync(el, gracefulTimeoutMs: 4000).GetAwaiter().GetResult();
            Check(closed, "CloseRunningAppAsync reports closed");
            Check(!ctx.Provider.IsAppRunning(el), "IsAppRunning false after close");
            Check(process is null || process.WaitForExit(3000), "running process exited");
        }
        finally
        {
            try
            {
                if (process is { HasExited: false }) process.Kill(entireProcessTree: true);
            }
            catch { /* ignore */ }
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static void TestEndToEndInstall()
    {
        Console.WriteLine("End-to-end (isolated HOME)");
        var demo = FindDemo();
        if (demo is null)
        {
            Console.WriteLine("  SKIP demo AppImage not found");
            return;
        }
        if (ProcessRunner.FindOnPath("7zz") is null && ProcessRunner.FindOnPath("7z") is null &&
            ProcessRunner.FindOnPath("unsquashfs") is null && ProcessRunner.FindOnPath("dwarfsck") is null)
        {
            Console.WriteLine("  SKIP no metadata extractor installed");
            return;
        }

        var oldHome = Environment.GetEnvironmentVariable("HOME");
        var oldXdgConfig = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var oldXdgData = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        var oldXdgState = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        var oldXdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        var tempRoot = Path.Combine(Path.GetTempPath(), "appimagemanage-e2e-" + AppPaths.RandomString());
        var home = Path.Combine(tempRoot, "home");
        Directory.CreateDirectory(home);
        try
        {
            Environment.SetEnvironmentVariable("HOME", home);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", null);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", null);
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", null);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", null);

            var ctx = new CoreContext();
            ctx.EnsureTmpDirs();
            var copy = Path.Combine(tempRoot, "input.AppImage");
            File.Copy(demo, copy);
            var el = ctx.Provider.CreateListElementFromFile(copy);
            Eq(el.InstalledStatus, InstalledStatus.NotInstalled, "new element not installed");
            ctx.Provider.RefreshData(el);
            Eq(el.Name, "helloworld-appimage", "metadata name");
            Eq(el.Version, "0.1.09", "metadata version");
            el.UpdateLogic = AppImageUpdateLogic.Keep;
            ctx.Provider.InstallFile(el);

            // File is moved into ~/AppImages with the sanitized desktop-entry name.
            var expectedApp = Path.Combine(home, "AppImages", "helloworldappimage.appimage");
            Check(File.Exists(expectedApp), "installed to default folder");
            Check(!File.Exists(copy), "source file moved");
            var mode = File.GetUnixFileMode(expectedApp);
            Check(mode.HasFlag(UnixFileMode.UserExecute) && mode.HasFlag(UnixFileMode.OtherExecute), "chmod 755");
            Check(Directory.GetFiles(Path.Combine(home, "AppImages", ".icons"), "helloworldappimage*").Length == 1, "icon copied");
            var desktop = Path.Combine(home, ".local", "share", "applications", "helloworldappimage.desktop");
            Check(File.Exists(desktop), "desktop entry created");
            var entry = DesktopEntry.FromFile(desktop);
            Eq(entry.TryExec, expectedApp, "desktop TryExec");
            Eq(entry.Name, "helloworld-appimage (0.1.09)", "KEEP name with version");
            Check(entry.Exec.Contains("DESKTOPINTEGRATION=1"), "DESKTOPINTEGRATION env");
            Eq(entry.Get("X-AppImage-Version"), "0.1.09", "desktop version");
            Eq(entry.Get("X-AppImage-Name"), "helloworld-appimage", "desktop app name");

            var installed = ctx.Provider.ListInstalled();
            Eq(installed.Count, 1, "list installed count");
            Eq(installed[0].Name, "helloworld-appimage (0.1.09)", "listed name");
            Eq(installed[0].Version, "0.1.09", "listed version");
            Check(installed[0].Trusted, "listed trusted");
            Check(!installed[0].ExternalFolder, "not external");

            // Config sections use md5(file_path), compatible with the Python application.
            var conf = IniDocument.Parse(File.ReadAllText(Path.Combine(home, ".config", "appimagemanage.conf")));
            var section = $"app.{AppPaths.Md5Hex(expectedApp)}";
            Check(conf.HasSection(section), "config hash section exists");
            Eq(conf.GetValue(section, "name"), "helloworld-appimage", "config name");
            Eq(conf.GetValue(section, "default_exec_arguments"), "", "default exec args");

            // Metadata reload preserves the custom update source.
            var sm = new StaticFileUpdater(new UpdateManagerOptions { Context = ctx, El = installed[0] });
            ctx.Config.SetAppUpdateConfig(installed[0], sm.Name, new Dictionary<string, string> { ["url"] = "http://127.0.0.1:9/x.AppImage" });
            ctx.Provider.ReloadMetadata(installed[0]);
            Eq(ctx.Config.GetAppUpdateConfig(installed[0].FilePath).GetValueOrDefault("manager"), sm.Name, "reload preserves update source");

            // Uninstall trashes the AppImage and removes desktop/icon/config.
            ctx.Provider.Uninstall(installed[0]);
            Check(!File.Exists(expectedApp), "uninstall removes appimage");
            Check(!File.Exists(desktop), "uninstall removes desktop");
            Check(!ctx.Provider.ListInstalled().Any(), "uninstall list empty");
            Check(Directory.GetFiles(Path.Combine(home, ".local", "share", "Trash", "files")).Any(), "uninstall moves to trash");
            Check(!File.Exists(Path.Combine(home, "AppImages", ".icons", "helloworldappimage")), "uninstall removes icon");

            ctx.CleanupTmp();
        }
        finally
        {
            Environment.SetEnvironmentVariable("HOME", oldHome);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", oldXdgConfig);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldXdgData);
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", oldXdgState);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", oldXdgCache);
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
