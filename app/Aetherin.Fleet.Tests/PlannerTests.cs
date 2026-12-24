using System.Text.Json;
using Aetherin.Fleet;
using Xunit;

namespace Aetherin.Fleet.Tests;

/// <summary>Golden tests for <see cref="Planner"/> (PocketFleet planner.py).</summary>
public class PlannerTests
{
    private static JsonElement Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static readonly JsonElement Hw12G = Parse("""
        {"gpus": [{"vram_total_mib": 12288, "vram_free_mib": 11000}],
         "ram": {"free_gb": 16.0}, "vulkan": []}
        """);

    private static readonly JsonElement NoVram = Parse("""
        {"gpus": [{"vram_total_mib": 8192, "vram_free_mib": 0}],
         "ram": {"free_gb": 32.0}, "vulkan": []}
        """);

    private static readonly JsonElement Model9B = Parse("""
        {"name": "qwopus-9b", "size_bytes": 5400000000, "is_moe": false, "context_length": 32768}
        """);

    private static readonly JsonElement ModelMoe = Parse("""
        {"name": "moe-30b", "size_bytes": 30000000000, "is_moe": true, "context_length": 32768}
        """);

    [Fact]
    public void Candidates_9BOn12G_FitsGpuFullAndCpu()
    {
        var plans = Planner.Candidates(Model9B, Hw12G, []);
        Assert.Contains(plans, p => p.Kind == "gpu_full");
        Assert.Contains(plans, p => p.Kind == "cpu");
        var gpu = plans.Single(p => p.Kind == "gpu_full");
        Assert.Equal(5, gpu.Quality);
        Assert.Contains("-ngl", gpu.Flags);
        Assert.Contains("--fit", gpu.Flags);
    }

    [Fact]
    public void Candidates_NoVram_StillHasCpuAndStream()
    {
        var plans = Planner.Candidates(Model9B, NoVram, []);
        Assert.DoesNotContain(plans, p => p.Kind == "gpu_full");
        Assert.Contains(plans, p => p.Kind == "stream");
        Assert.Contains(plans, p => p.Kind == "cpu");
    }

    [Fact]
    public void Candidates_MoE_GetsExpertTierWhenRamAllows()
    {
        // 30 GB MoE needs 11 GB VRAM + enough RAM for the experts; 32 GB RAM
        // clears PocketFleet's (vram_free + 0.75*ram_free) > 0.9*model threshold.
        var bigRam = Parse("""
            {"gpus": [{"vram_total_mib": 12288, "vram_free_mib": 11000}],
             "ram": {"free_gb": 32.0}, "vulkan": []}
            """);
        var plans = Planner.Candidates(ModelMoe, bigRam, []);
        Assert.Contains(plans, p => p.Kind == "expert_tier");
        Assert.DoesNotContain(Planner.Candidates(ModelMoe, Hw12G, []), p => p.Kind == "expert_tier");
    }

    [Fact]
    public void Candidates_CloudOnlyWhenAllowed()
    {
        var cloud = new BackendCfg { Name = "cloud1", Url = "https://api.example.com/v1", Model = "gpt", Kind = "cloud", Tags = ["cloud"] };
        Assert.DoesNotContain(Planner.Candidates(Model9B, Hw12G, [cloud], allowCloud: false), p => p.Kind == "cloud");
        Assert.Contains(Planner.Candidates(Model9B, Hw12G, [cloud], allowCloud: true), p => p.Kind == "cloud");
    }

    [Fact]
    public void ChoosePlan_GpuFullWinsOnQuality()
    {
        var best = Planner.ChoosePlan(Model9B, Hw12G, [], policy: "quality");
        Assert.Equal("gpu_full", best.Kind);
        Assert.True(best.Score > 0);
    }

    [Fact]
    public void ChoosePlan_Private_PenalizesCloud()
    {
        var cloud = new BackendCfg { Name = "cloud1", Url = "https://api.example.com/v1", Model = "gpt", Kind = "cloud", Tags = ["cloud"], Quality = 5 };
        var best = Planner.ChoosePlan(Model9B, Hw12G, [cloud], policy: "private", allowCloud: true);
        Assert.NotEqual("cloud", best.Kind);
    }

    [Fact]
    public void Score_CloudPrivacyPenalty()
    {
        var weights = Fleet.Profiles["private"];
        var local = new Plan("gpu_full", null, "m", 8192, [], Quality: 4, Watts: 115, EstTokS: 30);
        var cloud = new Plan("cloud", null, "m", 8192, [], Quality: 5, Watts: 0, EstTokS: 40);
        Assert.True(Planner.Score(local, weights) > Planner.Score(cloud, weights));
    }

    [Fact]
    public void AuditLog_RecordsNewestFirstAndCaps()
    {
        var log = new AuditLog(capacity: 3);
        for (var i = 0; i < 5; i++)
            log.Record($"req{i}", "local", "big", "auto");
        Assert.Equal(3, log.Count);
        var recent = log.Recent();
        Assert.Equal("req4", recent[0].Requested);
        Assert.Equal("req2", recent[2].Requested);
    }

    [Fact]
    public void AuditLog_RecentRespectsLimit()
    {
        var log = new AuditLog();
        for (var i = 0; i < 10; i++) log.Record($"req{i}", "local", "big", "auto", blocked: "cloud disabled");
        var recent = log.Recent(limit: 2);
        Assert.Equal(2, recent.Count);
        Assert.Equal("cloud disabled", recent[0].Blocked);
    }
}
