using System.Globalization;
using System.Text;

namespace AppImageManage.Core.Services;

public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;
    private static bool _debug;
    private const int MaxLines = 5000;

    public static void Initialize(string logFile, bool debug)
    {
        lock (Gate)
        {
            _file = logFile;
            _debug = debug;
            try
            {
                var dir = Path.GetDirectoryName(logFile);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                if (File.Exists(logFile))
                {
                    // Cheap rotation: only count lines when the file is large.
                    var info = new FileInfo(logFile);
                    if (info.Length > 512 * 1024)
                    {
                        var lines = File.ReadLines(logFile).Count();
                        if (lines > MaxLines) File.WriteAllText(logFile, "");
                    }
                }
            }
            catch
            {
                // Logging must never break the app.
            }
        }
    }

    public static void Debug(string message)
    {
        if (_debug) Write("DEBUG", message);
    }

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    public static void Error(string message, Exception ex) => Write("ERROR", message + ": " + ex);

    private static void Write(string level, string message)
    {
        lock (Gate)
        {
            if (_file is null) return;
            try
            {
                var line = string.Create(CultureInfo.InvariantCulture,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}\n");
                File.AppendAllText(_file, line, Encoding.UTF8);
            }
            catch
            {
                // ignore log failures
            }
        }
    }
}
