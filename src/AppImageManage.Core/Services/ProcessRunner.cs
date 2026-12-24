using System.Diagnostics;
using System.Text;

namespace AppImageManage.Core.Services;

public readonly record struct ProcessResult(int ExitCode, string StdOut, string StdErr)
{
    public string Combined => StdOut + StdErr;
}

public static class ProcessRunner
{
    public static bool IsFlatpak => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLATPAK_ID"));

    public static string? FindOnPath(string name)
    {
        if (name.Contains('/'))
            return File.Exists(name) ? name : null;
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathEnv.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    public static ProcessResult Run(
        IReadOnlyList<string> command,
        string? workingDirectory = null,
        bool host = false,
        int timeoutMs = 120_000,
        CancellationToken cancellationToken = default)
    {
        var fileName = command[0];
        var args = new List<string>();
        if (host && IsFlatpak)
        {
            args.Add("--host");
            args.Add(fileName);
        }
        else if (!host && IsFlatpak)
        {
            // sandbox commands run directly inside the flatpak sandbox
        }
        else
        {
            fileName = command[0];
        }

        if (host && IsFlatpak) fileName = "flatpak-spawn";
        for (var i = 1; i < command.Count; i++) args.Add(command[i]);

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Log.Debug($"Running: {string.Join(' ', command.Select(c => c.Contains(' ') ? $"'{c}'" : c))}");
        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start())
                throw new InvalidOperationException($"Failed to start {command[0]}");

            process.StandardInput.Close();
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                process.WaitForExitAsync(timeoutCts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw;
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();
            return new ProcessResult(process.ExitCode, stdout, stderr);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"Process failed to run {command[0]}: {ex.Message}");
            throw;
        }
    }

    public static ProcessResult RunChecked(
        IReadOnlyList<string> command,
        string? workingDirectory = null,
        bool host = false,
        int timeoutMs = 120_000,
        CancellationToken cancellationToken = default)
    {
        var result = Run(command, workingDirectory, host, timeoutMs, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new ProcessFailedException(command[0], result.ExitCode, result.StdErr);
        }
        return result;
    }

    public static string TrimNewline(string value) => value.TrimEnd('\n');

    public static Process StartDetached(
        IReadOnlyList<string> command,
        string? workingDirectory = null,
        bool redirectOutput = false,
        Action<string>? onOutput = null)
    {
        var fileName = command[0];
        var args = command.Skip(1).ToList();
        if (IsFlatpak)
        {
            args.Insert(0, fileName);
            args.Insert(0, "--host");
            fileName = "flatpak-spawn";
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = redirectOutput,
            RedirectStandardError = redirectOutput,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var process = new Process { StartInfo = psi };
        if (redirectOutput && onOutput is not null)
        {
            // Keep references alive until the child exits; output is small in practice.
            process.OutputDataReceived += (_, e) => { if (e.Data is not null) onOutput(e.Data + "\n"); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) onOutput(e.Data + "\n"); };
        }
        process.Start();
        if (redirectOutput && onOutput is not null)
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        return process;
    }
}

public sealed class ProcessFailedException : Exception
{
    public ProcessFailedException(string command, int exitCode, string stderr)
        : base($"{command} exited with code {exitCode}: {stderr.Trim()}")
    {
        Command = command;
        ExitCode = exitCode;
        Stderr = stderr;
    }

    public string Command { get; }
    public int ExitCode { get; }
    public string Stderr { get; }
}

public sealed class InternalError : Exception
{
    public InternalError(string message) : base(message) => UserMessage = message;
    public string UserMessage { get; }
}

public sealed class DownloadInterruptedException : Exception
{
    public DownloadInterruptedException() : base("Download interrupted") { }
}
