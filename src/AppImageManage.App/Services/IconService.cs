using Avalonia.Media.Imaging;
using AppImageManage.Core.Services;

namespace AppImageManage.App.Services;

/// <summary>
/// Loads application icons from PNG/SVG files. SVG icons are rasterized with ImageMagick
/// (when available) and cached; failures gracefully fall back to a generated letter tile.
/// </summary>
public static class IconService
{
    private static readonly Dictionary<string, Bitmap?> Cache = new();
    private static readonly object Gate = new();

    public static Bitmap? Load(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try
        {
            var info = new FileInfo(path);
            var key = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            lock (Gate)
            {
                if (Cache.TryGetValue(key, out var cached)) return cached;
            }

            Bitmap? bitmap = null;
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".svg")
            {
                var png = RasterizeSvg(path);
                if (png is not null) bitmap = TryLoadBitmap(png);
            }
            else if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".bmp" or ".gif" or ".ico")
            {
                bitmap = TryLoadBitmap(path);
            }
            else
            {
                // Extensionless icon files are produced when the icon source has no extension (.DirIcon).
                var head = ReadHead(path, 512);
                if (head.Length >= 8 && head[0] == 0x89 && head[1] == 0x50 && head[2] == 0x4E && head[3] == 0x47)
                {
                    bitmap = TryLoadBitmap(path);
                }
                else if (IsSvgText(head))
                {
                    var svgCopy = CopySvgToCache(path, info);
                    var png = svgCopy is null ? null : RasterizeSvg(svgCopy);
                    if (png is not null) bitmap = TryLoadBitmap(png);
                }
                else
                {
                    bitmap = TryLoadBitmap(path);
                }
            }

            lock (Gate)
            {
                if (Cache.Count > 512) Cache.Clear();
                Cache[key] = bitmap;
            }
            return bitmap;
        }
        catch (Exception ex)
        {
            Log.Debug("Icon load failed for " + path + ": " + ex.Message);
            return null;
        }
    }

    private static byte[] ReadHead(string path, int count)
    {
        try
        {
            using var fs = File.OpenRead(path);
            var buffer = new byte[Math.Min(count, (int)Math.Min(fs.Length, count))];
            var read = fs.Read(buffer, 0, buffer.Length);
            return read == buffer.Length ? buffer : buffer[..read];
        }
        catch
        {
            return Array.Empty<byte>();
        }
    }

    private static bool IsSvgText(byte[] head)
    {
        if (head.Length == 0) return false;
        var text = System.Text.Encoding.UTF8.GetString(head);
        return text.Contains("<svg", StringComparison.OrdinalIgnoreCase);
    }

    private static string? CopySvgToCache(string path, FileInfo info)
    {
        try
        {
            var cacheDir = Path.Combine(new AppPaths().CacheDir, "icons");
            Directory.CreateDirectory(cacheDir);
            var key = AppPaths.Md5Hex($"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
            var target = Path.Combine(cacheDir, key + ".svg");
            if (!File.Exists(target)) File.Copy(path, target, overwrite: true);
            return target;
        }
        catch
        {
            return null;
        }
    }

    private static Bitmap? TryLoadBitmap(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private static string? RasterizeSvg(string svgPath)
    {
        try
        {
            var info = new FileInfo(svgPath);
            var cacheDir = Path.Combine(new AppPaths().CacheDir, "icons");
            Directory.CreateDirectory(cacheDir);
            var key = AppPaths.Md5Hex($"{svgPath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
            var pngPath = Path.Combine(cacheDir, key + ".png");
            if (File.Exists(pngPath) && new FileInfo(pngPath).Length > 0) return pngPath;

            var tool = ProcessRunner.FindOnPath("magick") ?? ProcessRunner.FindOnPath("convert");
            if (tool is not null)
            {
                var result = ProcessRunner.Run(
                    [tool, "-background", "none", svgPath, "-resize", "128x128", pngPath],
                    timeoutMs: 15_000);
                if (result.ExitCode == 0 && File.Exists(pngPath) && new FileInfo(pngPath).Length > 0)
                    return pngPath;
            }

            var rsvg = ProcessRunner.FindOnPath("rsvg-convert");
            if (rsvg is not null)
            {
                var result = ProcessRunner.Run(
                    [rsvg, "-w", "128", "-h", "128", "-o", pngPath, svgPath],
                    timeoutMs: 15_000);
                if (result.ExitCode == 0 && File.Exists(pngPath) && new FileInfo(pngPath).Length > 0)
                    return pngPath;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("SVG rasterization failed: " + ex.Message);
        }
        return null;
    }
}
