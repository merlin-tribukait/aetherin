using Aetherin.Fleet;

namespace Aetherin.Views;

/// <summary>
/// Pure presentation for the flyout Fleet panel (B3): pool rows, the
/// fit report, and the last-routing provenance line. Kept UI-free so the
/// shell can be unit-tested without WinUI; MainWindow only binds the
/// resulting strings.
/// </summary>
public static class FleetPresentation
{
    /// <summary>One row of the pool: name, health, model, load, speed.</summary>
    public sealed record Row(string Name, string Status, string Model, string Load, double SpeedTokS, string Kind);

    /// <summary>Render the pool into rows, healthy first then by quality.</summary>
    public static IReadOnlyList<Row> PoolRows(FleetRegistry registry)
    {
        return registry.All
            .OrderByDescending(s => s.Healthy == true)
            .ThenByDescending(s => s.Cfg.Quality)
            .Select(s => new Row(
                Name: s.Cfg.Name,
                Status: s.Healthy switch
                {
                    true => "healthy",
                    false => "unhealthy",
                    _ => "unknown",
                },
                Model: string.IsNullOrEmpty(s.Cfg.Model) ? "any" : s.Cfg.Model,
                Load: $"{s.Inflight}/{Math.Max(s.Cfg.Limit, 1)}",
                SpeedTokS: Math.Round(s.Speed, 1),
                Kind: s.Kind))
            .ToList();
    }

    /// <summary>Fit report line: best plan kind, backend, and tok/s estimate.
    /// Returns "no plan" when the candidate list is empty (should not happen —
    /// the CPU fallback always exists).</summary>
    public static string FitReport(Plan? best)
    {
        if (best is null) return "Fit report: no plan available.";
        return $"Fit: {best.Kind} on {best.Backend ?? "local"} · ~{best.EstTokS:0} tok/s · {best.Reason}";
    }

    /// <summary>Provenance line for the last routing decision, or a hint
    /// when no decision has been recorded yet.</summary>
    public static string Provenance(AuditLog audit)
    {
        var recent = audit.Recent(1);
        if (recent.Count == 0) return "No routing decisions yet.";
        var e = recent[0];
        return e.Blocked.Length > 0
            ? $"Blocked: {e.Blocked} ({e.Requested})"
            : $"{e.Backend} · {e.Model} · {e.Policy} · {e.Time:HH:mm:ss} · {e.LatencyMs:0} ms";
    }
}
