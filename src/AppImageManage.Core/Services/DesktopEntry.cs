using System.Text;

namespace AppImageManage.Core.Services;

/// <summary>
/// Desktop Entry parser/writer. Keeps unknown keys, comments and ordering intact enough for
/// round-tripping freedesktop .desktop files while allowing targeted edits.
/// </summary>
public sealed class DesktopEntry
{
    private readonly List<Section> _sections = new();

    public sealed class Section
    {
        public string Name { get; set; } = "";
        public List<Entry> Entries { get; } = new();

        public string? Get(string key)
        {
            foreach (var e in Entries)
                if (string.Equals(e.Key, key, StringComparison.Ordinal))
                    return e.Value;
            return null;
        }

        public void Set(string key, string? value)
        {
            if (value is null)
            {
                Entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
                return;
            }
            foreach (var e in Entries)
            {
                if (string.Equals(e.Key, key, StringComparison.Ordinal))
                {
                    e.Value = value;
                    return;
                }
            }
            Entries.Add(new Entry(key, value));
        }

        public void Remove(string key) => Entries.RemoveAll(e => string.Equals(e.Key, key, StringComparison.Ordinal));
    }

    public sealed class Entry
    {
        public string Key { get; set; }
        public string Value { get; set; }
        public Entry(string key, string value) { Key = key; Value = value; }
    }

    public static DesktopEntry Parse(string text)
    {
        var doc = new DesktopEntry();
        Section? current = null;

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var name = trimmed[1..^1];
                current = doc._sections.FirstOrDefault(s => s.Name == name);
                if (current is null)
                {
                    current = new Section { Name = name };
                    doc._sections.Add(current);
                }
                continue;
            }

            if (current is null) continue;
            var idx = line.IndexOf('=');
            if (idx <= 0) continue;
            var key = line[..idx].Trim();
            var value = UnescapeValue(line[(idx + 1)..]);
            current.Set(key, value);
        }
        return doc;
    }

    public static DesktopEntry FromFile(string path) => Parse(File.ReadAllText(path, Encoding.UTF8));

    public static bool LooksLikeDesktopFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var reader = new StreamReader(path, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            for (var i = 0; i < 40; i++)
            {
                var line = reader.ReadLine();
                if (line is null) break;
                if (line.Trim() == "[Desktop Entry]") return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    public Section? DesktopSection => _sections.FirstOrDefault(s =>
        string.Equals(s.Name, "Desktop Entry", StringComparison.Ordinal));

    public bool IsValid => DesktopSection is not null;

    private string? GetLocalized(Section section, string key)
    {
        var lang = Environment.GetEnvironmentVariable("LC_ALL");
        if (string.IsNullOrEmpty(lang)) lang = Environment.GetEnvironmentVariable("LC_MESSAGES");
        if (string.IsNullOrEmpty(lang)) lang = Environment.GetEnvironmentVariable("LANG");
        if (!string.IsNullOrEmpty(lang))
        {
            var clean = lang.Split('.')[0].Split('@')[0];
            if (!string.IsNullOrEmpty(clean) && clean != "C" && clean != "POSIX")
            {
                var withCountry = section.Get($"{key}[{clean}]");
                if (!string.IsNullOrEmpty(withCountry)) return withCountry;
                var langOnly = clean.Split('_')[0];
                var withLang = section.Get($"{key}[{langOnly}]");
                if (!string.IsNullOrEmpty(withLang)) return withLang;
            }
        }
        return section.Get(key);
    }

    public string? Get(string key) => DesktopSection?.Get(key);
    public string? GetIn(string sectionName, string key) => GetSection(sectionName)?.Get(key);
    public Section? GetSection(string name) => _sections.FirstOrDefault(s => s.Name == name);

    public void Set(string key, string? value) => DesktopSection?.Set(key, value);
    public void SetIn(string sectionName, string key, string? value) => GetSection(sectionName)?.Set(key, value);

    public string Name
    {
        get => DesktopSection is null ? "" : GetLocalized(DesktopSection, "Name") ?? "";
        set => Set("Name", value);
    }

    public string Comment => DesktopSection is null ? "" : GetLocalized(DesktopSection, "Comment") ?? "";

    public string Exec
    {
        get => Get("Exec") ?? "";
        set => Set("Exec", value);
    }

    public string TryExec
    {
        get => Get("TryExec") ?? "";
        set => Set("TryExec", value);
    }

    public string Icon
    {
        get => Get("Icon") ?? "";
        set => Set("Icon", value);
    }

    public bool Terminal
    {
        get => string.Equals(Get("Terminal")?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        set => Set("Terminal", value ? "true" : "false");
    }

    public List<string> Actions
    {
        get
        {
            var raw = Get("Actions");
            if (string.IsNullOrEmpty(raw)) return new List<string>();
            return raw.Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Select(a => a.Trim()).Where(a => a.Length > 0).ToList();
        }
    }

    public string ActionExec(string action) => GetIn($"Desktop Action {action}", "Exec") ?? "";
    public void SetActionExec(string action, string value) => SetIn($"Desktop Action {action}", "Exec", value);
    public void SetActionIcon(string action, string value) => SetIn($"Desktop Action {action}", "Icon", value);

    public void WriteFile(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, GetText(), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public string GetText()
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var section in _sections)
        {
            if (!first) sb.Append('\n');
            first = false;
            sb.Append('[').Append(section.Name).Append("]\n");
            foreach (var entry in section.Entries)
                sb.Append(entry.Key).Append('=').Append(EscapeValue(entry.Value)).Append('\n');
        }
        return sb.ToString();
    }

    private static string UnescapeValue(string value)
    {
        if (!value.Contains('\\')) return value;
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\' || i + 1 >= value.Length)
            {
                sb.Append(value[i]);
                continue;
            }
            var next = value[++i];
            switch (next)
            {
                case 's': sb.Append(' '); break;
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case '\\': sb.Append('\\'); break;
                default: sb.Append('\\').Append(next); break;
            }
        }
        return sb.ToString();
    }

    private static string EscapeValue(string value)
    {
        if (value.IndexOfAny(['\\', '\n', '\t', '\r']) < 0) return value;
        var sb = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\t': sb.Append("\\t"); break;
                case '\r': sb.Append("\\r"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }
}
