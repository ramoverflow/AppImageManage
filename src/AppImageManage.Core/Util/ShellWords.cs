using System.Text;

namespace AppImageManage.Core.Util;

/// <summary>
/// POSIX shell quoting compatible with Python's shlex.join / shlex.quote.
/// </summary>
public static class ShellWords
{
    private const string SafeChars = "_@%+=:,./-";

    public static string Quote(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "''";
        var safe = true;
        foreach (var c in value)
        {
            if (char.IsAsciiLetterOrDigit(c) || SafeChars.Contains(c)) continue;
            safe = false;
            break;
        }
        if (safe) return value;
        return "'" + value.Replace("'", "'\"'\"'") + "'";
    }

    public static string Join(IEnumerable<string> args) => string.Join(' ', args.Select(Quote));

    /// <summary>POSIX shlex.split implementation (without comments).</summary>
    public static List<string> Split(string? input)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(input)) return result;

        var current = new StringBuilder();
        var hasToken = false;
        var inSingle = false;
        var inDouble = false;
        var i = 0;

        void Flush()
        {
            if (!hasToken) return;
            result.Add(current.ToString());
            current.Clear();
            hasToken = false;
        }

        while (i < input.Length)
        {
            var c = input[i];

            if (inSingle)
            {
                if (c == '\'') inSingle = false;
                else current.Append(c);
                i++;
                continue;
            }

            if (inDouble)
            {
                if (c == '"')
                {
                    inDouble = false;
                }
                else if (c == '\\' && i + 1 < input.Length && "\"\\$`\n".Contains(input[i + 1]))
                {
                    i++;
                    if (input[i] != '\n') current.Append(input[i]);
                }
                else
                {
                    current.Append(c);
                }
                i++;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                Flush();
                i++;
                continue;
            }

            hasToken = true;
            switch (c)
            {
                case '\'':
                    inSingle = true;
                    break;
                case '"':
                    inDouble = true;
                    break;
                case '\\':
                    if (i + 1 < input.Length)
                    {
                        i++;
                        if (input[i] != '\n') current.Append(input[i]);
                    }
                    break;
                default:
                    current.Append(c);
                    break;
            }
            i++;
        }

        if (inSingle || inDouble)
            throw new FormatException("No closing quotation");
        Flush();
        return result;
    }
}
