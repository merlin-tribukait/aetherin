using Aetherin.Fleet;
using Aetherin.Views;
using Xunit;

namespace Aetherin.Tests;

/// <summary>Tests for <see cref="FleetPresentation"/> (B3 flyout panel).</summary>
public class FleetPresentationTests
{
    private static BackendCfg Local(string name, int quality = 4, bool cloud = false) =>
        new() { Name = name, Url = "http://127.0.0.1:9931", Model = "big.gguf",
                Quality = quality, Watts = 150, Tags = cloud ? ["cloud"] : [] };

    [Fact]
    public void PoolRows_HealthyFirst()
    {
        var reg = new FleetRegistry([Local("down"), Local("up", quality: 5)]);
        reg.Get("down")!.Healthy = false;
        reg.Get("up")!.Healthy = true;
        var rows = FleetPresentation.PoolRows(reg);
        Assert.Equal("up", rows[0].Name);
        Assert.Equal("healthy", rows[0].Status);
        Assert.Equal("unhealthy", rows[1].Status);
    }

    [Fact]
    public void PoolRows_LoadAndKind()
    {
        var reg = new FleetRegistry([Local("gpu")]);
        var row = FleetPresentation.PoolRows(reg).Single();
        Assert.Equal("0/1", row.Load);
        Assert.Equal("gpu_full", row.Kind);
        Assert.Equal("unknown", row.Status);
    }

    [Fact]
    public void FitReport_Null_ReturnsNoPlan()
    {
        Assert.Equal("Fit report: no plan available.", FleetPresentation.FitReport(null));
    }

    [Fact]
    public void FitReport_ShowsKindAndEstimate()
    {
        var plan = new Plan("gpu_full", "local", "big", 8192, [], Quality: 5, EstTokS: 30, Reason: "fits");
        var report = FleetPresentation.FitReport(plan);
        Assert.Contains("gpu_full", report);
        Assert.Contains("~30", report);
    }

    [Fact]
    public void Provenance_EmptyAudit_Hint()
    {
        Assert.Equal("No routing decisions yet.", FleetPresentation.Provenance(new AuditLog()));
    }

    [Fact]
    public void Provenance_ShowsLastDecision()
    {
        var audit = new AuditLog();
        audit.Record("write code", "local", "big.gguf", "auto", latencyMs: 12);
        Assert.Contains("local", FleetPresentation.Provenance(audit));
        Assert.Contains("auto", FleetPresentation.Provenance(audit));
    }

    [Fact]
    public void Provenance_ShowsBlocked()
    {
        var audit = new AuditLog();
        audit.Record("secret", "", "big.gguf", "private", blocked: "no fleet backend available");
        Assert.Contains("Blocked", FleetPresentation.Provenance(audit));
    }
}
