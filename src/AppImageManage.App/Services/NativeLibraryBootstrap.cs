using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using AppImageManage.Core.Services;

namespace AppImageManage.App.Services;

/// <summary>
/// NativeAOT output only bundles managed code; Avalonia still needs libSkiaSharp and
/// libHarfBuzzSharp. They are embedded as resources into the executable, extracted to the cache
/// directory on first GUI launch, and the process re-executes with LD_LIBRARY_PATH pointing at the
/// extracted directory. This keeps distribution as a single executable file.
/// </summary>
public static class NativeLibraryBootstrap
{
    private const string ReadyEnv = "APPIMAGEMANAGE_NATIVE_READY";
    private static readonly string[] Libraries = ["libSkiaSharp.so", "libHarfBuzzSharp.so"];

    public static void EnsureForGui(string[] args)
    {
        var exeDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
        if (Libraries.All(name => File.Exists(Path.Combine(exeDir, name))))
            return;
        if (Environment.GetEnvironmentVariable(ReadyEnv) == "1")
            return;

        string libDir;
        try
        {
            libDir = ExtractEmbeddedLibraries();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Failed to extract native libraries: " + ex.Message);
            return;
        }

        var current = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        var newPath = string.IsNullOrEmpty(current) ? libDir : libDir + ":" + current;
        var executable = Environment.ProcessPath;
        if (string.IsNullOrEmpty(executable))
        {
            Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", newPath);
            Environment.SetEnvironmentVariable(ReadyEnv, "1");
            return;
        }

        ReexecWithEnvironment(executable, args, newPath);
    }

    private static string ExtractEmbeddedLibraries()
    {
        var paths = new AppPaths();
        var info = typeof(NativeLibraryBootstrap).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
        var safeVersion = string.Concat(info.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'));
        var libDir = Path.Combine(paths.CacheDir, "native", safeVersion);
        Directory.CreateDirectory(libDir);
        var assembly = typeof(NativeLibraryBootstrap).Assembly;
        foreach (var name in Libraries)
        {
            using var stream = assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException("Missing embedded native library resource: " + name);
            var dest = Path.Combine(libDir, name);
            if (!File.Exists(dest) || new FileInfo(dest).Length != stream.Length)
            {
                var tmp = dest + ".tmp-" + AppPaths.RandomString(4);
                using (var file = File.Create(tmp))
                {
                    stream.CopyTo(file);
                }
                File.Move(tmp, dest, overwrite: true);
            }
        }
        return libDir;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int execve(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
        IntPtr[] argv,
        IntPtr[] envp);

    private static void ReexecWithEnvironment(string executable, string[] args, string ldLibraryPath)
    {
        var env = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (System.Collections.DictionaryEntry item in Environment.GetEnvironmentVariables())
        {
            if (item.Key is string key && item.Value is string value)
                env[key] = value;
        }
        env["LD_LIBRARY_PATH"] = ldLibraryPath;
        env[ReadyEnv] = "1";

        var argv = new IntPtr[args.Length + 2];
        var envp = new IntPtr[env.Count + 1];
        var allocations = new List<IntPtr>();
        try
        {
            argv[0] = Alloc(executable, allocations);
            for (var i = 0; i < args.Length; i++)
                argv[i + 1] = Alloc(args[i], allocations);
            argv[^1] = IntPtr.Zero;

            var e = 0;
            foreach (var kv in env)
                envp[e++] = Alloc(kv.Key + "=" + kv.Value, allocations);
            envp[^1] = IntPtr.Zero;

            execve(executable, argv, envp);
        }
        catch
        {
            // fall through to the managed fallback below
        }
        finally
        {
            foreach (var ptr in allocations) Marshal.FreeCoTaskMem(ptr);
        }

        // Fallback if execve could not replace the process (for example unusual launchers).
        Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", ldLibraryPath);
        Environment.SetEnvironmentVariable(ReadyEnv, "1");
        var psi = new System.Diagnostics.ProcessStartInfo { FileName = executable, UseShellExecute = false };
        foreach (var arg in args) psi.ArgumentList.Add(arg);
        try
        {
            using var child = System.Diagnostics.Process.Start(psi);
            if (child is not null) child.WaitForExit();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Failed to restart with native library path: " + ex.Message);
        }
    }

    private static IntPtr Alloc(string value, List<IntPtr> allocations)
    {
        var ptr = Marshal.StringToCoTaskMemUTF8(value);
        allocations.Add(ptr);
        return ptr;
    }
}
