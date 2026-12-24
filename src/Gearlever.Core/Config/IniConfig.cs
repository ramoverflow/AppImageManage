using System.Text;
using Gearlever.Core.Models;
using Gearlever.Core.Services;

namespace Gearlever.Core.Config;

/// <summary>
/// Lightweight ConfigParser-compatible INI document for ~/.config/gearlever.conf.
/// Section names and layout match the Python implementation:
///   [app.&lt;md5(file_path)&gt;]
///   [app.&lt;md5(file_path)&gt;.update_manager]
/// </summary>
public sealed class IniDocument
{
    private readonly List<string> _order = new();
    private readonly Dictionary<string, Dictionary<string, string>> _sections =
        new(StringComparer.Ordinal);

    public IReadOnlyList<string> SectionNames => _order;

    public static IniDocument Parse(string text)
    {
        var doc = new IniDocument();
        Dictionary<string, string>? current = null;

        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#') || trimmed.StartsWith(';'))
                continue;

            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                var name = trimmed[1..^1].Trim();
                current = doc.GetOrAddSection(name);
                continue;
            }

            if (current is null) continue;
            var sep = trimmed.IndexOfAny(['=', ':']);
            if (sep <= 0) continue;
            var key = trimmed[..sep].Trim().ToLowerInvariant();
            var value = trimmed[(sep + 1)..].Trim();
            current[key] = Unescape(value);
        }
        return doc;
    }

    private static string Unescape(string value)
    {
        // ConfigParser does not unescape by default; keep raw.
        return value;
    }

    private Dictionary<string, string> GetOrAddSection(string name)
    {
        if (_sections.TryGetValue(name, out var existing)) return existing;
        var section = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        _sections[name] = section;
        _order.Add(name);
        return section;
    }

    public bool HasSection(string name) => _sections.ContainsKey(name);

    public Dictionary<string, string> GetSection(string name, bool includeDefaults = false)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (includeDefaults && _sections.TryGetValue("DEFAULT", out var defaults))
            foreach (var kv in defaults) result[kv.Key] = kv.Value;
        if (_sections.TryGetValue(name, out var section))
            foreach (var kv in section) result[kv.Key] = kv.Value;
        return result;
    }

    public string? GetValue(string section, string key)
    {
        if (_sections.TryGetValue(section, out var s) && s.TryGetValue(key, out var v)) return v;
        if (_sections.TryGetValue("DEFAULT", out var d) && d.TryGetValue(key, out var dv)) return dv;
        return null;
    }

    public void SetSection(string name, IReadOnlyDictionary<string, string> values)
    {
        var section = GetOrAddSection(name);
        section.Clear();
        foreach (var kv in values)
            section[kv.Key.ToLowerInvariant()] = kv.Value;
    }

    public void SetValue(string section, string key, string value)
    {
        GetOrAddSection(section)[key.ToLowerInvariant()] = value;
    }

    public void RemoveSection(string name)
    {
        if (!_sections.Remove(name)) return;
        _order.Remove(name);
    }

    public string Serialize()
    {
        var sb = new StringBuilder();
        var first = true;
        foreach (var name in _order)
        {
            var section = _sections[name];
            if (section.Count == 0) continue;
            if (!first) sb.Append('\n');
            first = false;
            sb.Append('[').Append(name).Append("]\n");
            foreach (var kv in section)
                sb.Append(kv.Key).Append(" = ").Append(kv.Value).Append('\n');
        }
        return sb.ToString();
    }
}

public static class IniBool
{
    public static bool GetBool(IReadOnlyDictionary<string, string> dict, string key, bool fallback = false)
    {
        if (!dict.TryGetValue(key, out var raw) || raw is null) return fallback;
        return raw.Trim().ToLowerInvariant() switch
        {
            "1" or "yes" or "true" or "on" => true,
            "0" or "no" or "false" or "off" => false,
            _ => fallback,
        };
    }

    public static string ToPythonBool(bool value) => value ? "True" : "False";
}

/// <summary>
/// Thread safe, disk backed wrapper around ~/.config/gearlever.conf.
/// </summary>
public sealed class ConfigStore
{
    private readonly string _path;
    private readonly object _gate = new();

    public ConfigStore(string path)
    {
        _path = path;
    }

    public string Path => _path;
    public bool Exists => File.Exists(_path);

    private IniDocument LoadUnlocked()
    {
        try
        {
            if (!File.Exists(_path)) return new IniDocument();
            return IniDocument.Parse(File.ReadAllText(_path));
        }
        catch (Exception ex)
        {
            Log.Error("Failed to read config", ex);
            return new IniDocument();
        }
    }

    private void SaveUnlocked(IniDocument doc)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, doc.Serialize(), new UTF8Encoding(false));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            Log.Error("Failed to write config", ex);
        }
    }

    public string? GetDefault(string key)
    {
        lock (_gate) return LoadUnlocked().GetValue("DEFAULT", key);
    }

    public void SetDefault(string key, string value)
    {
        lock (_gate)
        {
            var doc = LoadUnlocked();
            doc.SetValue("DEFAULT", key, value);
            SaveUnlocked(doc);
        }
    }

    public Dictionary<string, string> GetAppConfig(string filePath)
    {
        var section = $"app.{AppPaths.Md5Hex(filePath)}";
        lock (_gate) return LoadUnlocked().GetSection(section);
    }

    public void SetAppConfig(AppImageElement el, IDictionary<string, string> data)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return;
        var section = $"app.{AppPaths.Md5Hex(el.FilePath)}";
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in data)
        {
            if (kv.Key.Equals("name", StringComparison.OrdinalIgnoreCase) ||
                kv.Key.Equals("file_path", StringComparison.OrdinalIgnoreCase)) continue;
            values[kv.Key] = kv.Value;
        }
        values["name"] = el.Name;
        values["file_path"] = el.FilePath;
        lock (_gate)
        {
            var doc = LoadUnlocked();
            doc.SetSection(section, values);
            SaveUnlocked(doc);
        }
    }

    public void DeleteAppConfig(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return;
        var hash = AppPaths.Md5Hex(el.FilePath);
        lock (_gate)
        {
            var doc = LoadUnlocked();
            doc.RemoveSection($"app.{hash}");
            // Compatibility: the old delete_app_config also removes update_manager.
            doc.RemoveSection($"app.{hash}.update_manager");
            SaveUnlocked(doc);
        }
    }

    public Dictionary<string, string> GetAppUpdateConfig(string filePath)
    {
        if (string.IsNullOrEmpty(filePath)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = $"app.{AppPaths.Md5Hex(filePath)}.update_manager";
        lock (_gate) return LoadUnlocked().GetSection(section);
    }

    public void SetAppUpdateConfig(AppImageElement el, string managerName, IDictionary<string, string> data)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return;
        var hash = AppPaths.Md5Hex(el.FilePath);
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in data)
        {
            if (kv.Key.Equals("manager", StringComparison.OrdinalIgnoreCase)) continue;
            values[kv.Key] = kv.Value;
        }
        values["manager"] = managerName;
        lock (_gate)
        {
            var doc = LoadUnlocked();
            doc.SetSection($"app.{hash}.update_manager", values);
            SaveUnlocked(doc);
        }
    }

    public void DeleteAppUpdateConfig(AppImageElement el)
    {
        if (string.IsNullOrEmpty(el.FilePath)) return;
        var section = $"app.{AppPaths.Md5Hex(el.FilePath)}.update_manager";
        lock (_gate)
        {
            var doc = LoadUnlocked();
            if (doc.HasSection(section))
            {
                doc.RemoveSection(section);
                SaveUnlocked(doc);
            }
        }
    }
}
