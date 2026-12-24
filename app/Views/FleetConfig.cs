using System.Text.RegularExpressions;
using Aetherin.Common;
using Aetherin.Fleet;

namespace Aetherin.Views;

/// <summary>
/// Reads <c>fleet.toml</c> from <c>%LOCALAPPDATA%\Aetherin\</c> (the
/// <see cref="AppData.Root"/>), the same file the Python control plane
/// reads. Hand-rolled for the subset both sides use — <c>[general]</c>
/// plus <c>[[backend]]</c> tables with string/number/bool/array values —
/// so neither stack needs a TOML dependency. Malformed files are ignored
/// (fail-open: the local backend still serves chat); <see cref="Error"/>
/// reports what was skipped so the Fleet panel can surface it.
/// </summary>
public static class FleetConfig
{
    public static string Path => System.IO.Path.Combine(AppData.Root, "fleet.toml");

    public static string? Error { get; private set; }

    public static IReadOnlyList<BackendCfg> Load()
    {
        Error = null;
        try
        {
            if (!File.Exists(Path)) return [];
            return Parse(File.ReadAllText(Path));
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            return [];
        }
    }

    /// <summary>Pure parse of the TOML subset; unit-tested without disk.</summary>
    public static IReadOnlyList<BackendCfg> Parse(string toml)
    {
        var backends = new List<BackendCfg>();
        Dictionary<string, object?>? current = null;
        foreach (var raw in toml.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            if (line == "[[backend]]")
            {
                if (current is not null) backends.Add(ToCfg(current));
                current = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            if (line.StartsWith('[')) { current = null; continue; }
            var eq = line.IndexOf('=');
            if (eq < 0 || current is null) continue;
            current[line[..eq].Trim()] = ParseValue(line[(eq + 1)..].Trim());
        }
        if (current is not null) backends.Add(ToCfg(current));
        return backends.Where(c => !string.IsNullOrWhiteSpace(c.Name)).ToList();
    }

    private static object? ParseValue(string v)
    {
        if (v.StartsWith('"') && v.EndsWith('"') && v.Length >= 2) return v[1..^1];
        if (v.StartsWith('[') && v.EndsWith(']'))
            return v[1..^1].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim('"')).ToArray();
        if (bool.TryParse(v, out var b)) return b;
        if (double.TryParse(v, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var d)) return d;
        return v.Trim('"');
    }

    private static BackendCfg ToCfg(Dictionary<string, object?> d)
    {
        string Str(string k, string fallback = "") => d.TryGetValue(k, out var v) && v is string s ? s : fallback;
        double Num(string k, double fallback = 0) => d.TryGetValue(k, out var v) && v is double n ? n : fallback;
        int Int(string k, int fallback) => d.TryGetValue(k, out var v) && v is double n ? (int)n : fallback;
        bool Bool(string k, bool fallback = true) => d.TryGetValue(k, out var v) && v is bool b ? b : fallback;
        return new BackendCfg
        {
            Name = Str("name"),
            Kind = Str("kind", "openai"),
            Url = Str("url"),
            Model = Str("model"),
            Device = Str("device"),
            Ctx = Int("ctx", 8192),
            Limit = Int("limit", 1),
            Quality = Int("quality", 3),
            Speed = Num("speed"),
            Watts = Num("watts"),
            CostPer1k = Num("cost_per_1k"),
            ApiKeyEnv = Str("api_key_env"),
            Enabled = Bool("enabled", true),
            Tags = d.TryGetValue("tags", out var t) && t is string[] arr ? arr : [],
            TimeoutSeconds = Num("timeout_seconds", 600),
        };
    }
}
