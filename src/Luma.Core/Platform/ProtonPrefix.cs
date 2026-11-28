using System.Text;

namespace Luma.Core;

/// <summary>
/// Settings inside a game's Wine/Proton prefix that mods need, written straight into the prefix so
/// they hold however the game is started (from Steam with or without Luma's launch option, from
/// Game Mode, from Heroic): DLL overrides for proxy loaders (dinput8.dll, winhttp.dll, version.dll),
/// which Wine otherwise ignores in favour of its own builtin DLLs.
/// </summary>
public static class ProtonPrefix
{
    private const string Section = @"[Software\\Wine\\DllOverrides]";

    /// <summary>"dinput8=n,b" → ("dinput8", "native,builtin"). Null for something that isn't an override.</summary>
    public static (string Dll, string Mode)? ParseOverride(string s)
    {
        var eq = s.IndexOf('=');
        if (eq <= 0)
        {
            return null;
        }
        var dll = s[..eq].Trim().ToLowerInvariant();
        if (dll.EndsWith(".dll", StringComparison.Ordinal))
        {
            dll = dll[..^4];
        }
        var parts = s[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.ToLowerInvariant() switch { "n" or "native" => "native", "b" or "builtin" => "builtin", _ => "" })
            .ToList();
        if (dll.Length == 0 || parts.Count == 0 || parts.Any(p => p.Length == 0))
        {
            return null;
        }
        return (dll, string.Join(',', parts));
    }

    /// <summary>The overrides the prefix has now (dll → mode), from user.reg.</summary>
    public static Dictionary<string, string> DllOverrides(string prefix)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reg = Path.Combine(prefix, "user.reg");
        if (!File.Exists(reg))
        {
            return map;
        }
        var lines = File.ReadAllLines(reg);
        var start = FindSection(lines);
        if (start < 0)
        {
            return map;
        }
        for (var i = start + 1; i < lines.Length && !lines[i].StartsWith('['); i++)
        {
            if (ParseValue(lines[i]) is { } v)
            {
                map[v.Name] = v.Value;
            }
        }
        return map;
    }

    /// <summary>
    /// Adds the overrides ("dinput8=n,b") to the prefix's user.reg, keeping everything else as it is.
    /// Returns the ones it changed; none when the prefix has them already. Only call it while the game
    /// isn't running: Wine writes user.reg back when its server stops.
    /// </summary>
    public static List<string> AddDllOverrides(string prefix, IEnumerable<string> overrides)
    {
        var wanted = overrides.Select(ParseOverride).Where(o => o != null).Select(o => o!.Value)
            .GroupBy(o => o.Dll).Select(g => g.Last()).ToList();
        var reg = Path.Combine(prefix, "user.reg");
        if (wanted.Count == 0 || !Directory.Exists(prefix))
        {
            return [];
        }
        var lines = File.Exists(reg) ? File.ReadAllLines(reg).ToList() : ["WINE REGISTRY Version 2", @";; All keys relative to \\User\\S-1-5-21-0-0-0-1000", "", "#arch=win64", ""];
        var start = FindSection(lines);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Length > 0)
            {
                lines.Add("");
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lines.Add($"{Section} {now}");
            lines.Add($"#time={DateTime.UtcNow.ToFileTimeUtc():x}");
            start = lines.Count - 1;
            lines.Add("");
        }
        var end = start + 1;
        while (end < lines.Count && !lines[end].StartsWith('['))
        {
            end++;
        }
        var changed = new List<string>();
        foreach (var (dll, mode) in wanted)
        {
            var at = -1;
            for (var i = start + 1; i < end; i++)
            {
                if (ParseValue(lines[i]) is { } v && v.Name.Equals(dll, StringComparison.OrdinalIgnoreCase))
                {
                    at = i;
                    if (v.Value == mode)
                    {
                        at = -2;
                    }
                    break;
                }
            }
            if (at == -2)
            {
                continue;
            }
            var line = $"\"{dll}\"=\"{mode}\"";
            if (at >= 0)
            {
                lines[at] = line;
            }
            else
            {
                // After the last value of the section (blank lines stay between sections).
                var insert = end;
                while (insert > start + 1 && lines[insert - 1].Trim().Length == 0)
                {
                    insert--;
                }
                lines.Insert(insert, line);
                end++;
            }
            changed.Add($"{dll}={mode}");
        }
        if (changed.Count > 0)
        {
            var tmp = reg + ".luma-tmp";
            File.WriteAllText(tmp, string.Join('\n', lines) + "\n", new UTF8Encoding(false));
            File.Move(tmp, reg, overwrite: true);
        }
        return changed;
    }

    private static int FindSection(IReadOnlyList<string> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].StartsWith(Section, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>"\"dinput8\"=\"native,builtin\"" → (dinput8, native,builtin); "*dinput8" style names keep their marker.</summary>
    private static (string Name, string Value)? ParseValue(string line)
    {
        var t = line.Trim();
        if (!t.StartsWith('"'))
        {
            return null;
        }
        var close = t.IndexOf("\"=", 1, StringComparison.Ordinal);
        if (close < 0)
        {
            return null;
        }
        var name = t[1..close];
        var value = t[(close + 2)..].Trim();
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
        {
            value = value[1..^1];
        }
        return (name, value);
    }
}
