using System.Text;
using System.Text.RegularExpressions;

namespace AppImageManage.Core.Util;

/// <summary>Python fnmatch.fnmatch equivalent (case sensitive, Unix semantics).</summary>
public static class Fnmatch
{
    private static readonly Dictionary<string, Regex> Cache = new();
    private static readonly object Gate = new();

    public static bool Matches(string name, string pattern)
    {
        Regex regex;
        lock (Gate)
        {
            if (!Cache.TryGetValue(pattern, out regex!))
            {
                regex = new Regex(Translate(pattern), RegexOptions.CultureInvariant | RegexOptions.Singleline);
                if (Cache.Count > 512) Cache.Clear();
                Cache[pattern] = regex;
            }
        }
        return regex.IsMatch(name);
    }

    private static string Translate(string pattern)
    {
        var sb = new StringBuilder("^");
        var i = 0;
        var n = pattern.Length;
        while (i < n)
        {
            var c = pattern[i++];
            switch (c)
            {
                case '*':
                    sb.Append(".*");
                    break;
                case '?':
                    sb.Append('.');
                    break;
                case '[':
                {
                    var j = i;
                    if (j < n && pattern[j] == '!') j++;
                    if (j < n && pattern[j] == ']') j++;
                    while (j < n && pattern[j] != ']') j++;
                    if (j >= n)
                    {
                        sb.Append("\\[");
                    }
                    else
                    {
                        var stuff = pattern[i..j];
                        i = j + 1;
                        sb.Append('[');
                        if (stuff.StartsWith('!')) sb.Append('^').Append(stuff[1..].Replace("\\", "\\\\"));
                        else sb.Append(stuff.Replace("\\", "\\\\"));
                        sb.Append(']');
                    }
                    break;
                }
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
        sb.Append('$');
        return sb.ToString();
    }
}
