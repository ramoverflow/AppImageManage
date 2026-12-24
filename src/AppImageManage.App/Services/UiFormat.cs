using System.Globalization;

namespace AppImageManage.App.Services;

public static class UiFormat
{
    private static readonly string[] Suffixes = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static string Size(long value)
    {
        if (value < 0) return "-" + Size(-value);
        if (value < 1024) return value + "B";
        var i = (int)Math.Floor(Math.Log(value, 1024));
        if (i >= Suffixes.Length) i = Suffixes.Length - 1;
        var v = value / Math.Pow(1024, i);
        return string.Create(CultureInfo.InvariantCulture, $"{v:0.0} {Suffixes[i]}");
    }

    public static string Speed(double bytesPerSecond)
    {
        if (bytesPerSecond <= 0) return "";
        return Size((long)bytesPerSecond) + "/s";
    }

    public static string Initial(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        foreach (var c in name.Trim())
        {
            if (char.IsLetterOrDigit(c)) return char.ToUpperInvariant(c).ToString();
        }
        return "?";
    }
}
