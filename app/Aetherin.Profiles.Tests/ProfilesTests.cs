using Aetherin.Engine;
using Aetherin.Profiles;
using Xunit;

namespace Aetherin.Profiles.Tests;

public class ProfilesTests
{
    private static LlamaDevice Gpu(string id, ulong gib) =>
        new() { Id = id, Name = "NVIDIA GeForce RTX 5070", TotalBytes = gib * 1024 * 1024 * 1024, FreeBytes = gib * 1024 * 1024 * 1024, Kind = DeviceKind.Cuda };

    private static LlamaDevice Cpu() =>
        new() { Id = "CPU", Name = "CPU", TotalBytes = 16UL * 1024 * 1024 * 1024, FreeBytes = 8UL * 1024 * 1024 * 1024, Kind = DeviceKind.Cpu };

    [Theory]
    [InlineData(12, "High")]
    [InlineData(16, "High")]
    [InlineData(8, "Medium")]
    [InlineData(10, "Medium")]
    [InlineData(6, "Low")]
    public void TierFor_UsesLargestAccelerator(ulong gib, string expected)
    {
        Assert.Equal(expected, Profiles.TierFor([Gpu("CUDA0", gib)]));
    }

    [Fact]
    public void TierFor_CpuOnly_IsLow()
    {
        Assert.Equal("Low", Profiles.TierFor([Cpu()]));
        Assert.Equal("Low", Profiles.TierFor([]));
    }

    [Fact]
    public void BestMeasuredTokS_NullWhenNeverBenchmarked()
    {
        var profile = Profiles.FromProbe("rig", new DeviceProbe(true, [Gpu("CUDA0", 12)]), 32UL * 1024 * 1024 * 1024, DateTimeOffset.UtcNow);
        Assert.Null(Profiles.BestMeasuredTokS(profile, "qwopus-9b"));
    }

    [Fact]
    public void BestMeasuredTokS_TakesMaxOfRuns()
    {
        var profile = Profiles.FromProbe("rig", new DeviceProbe(true, [Gpu("CUDA0", 12)]), 32UL * 1024 * 1024 * 1024, DateTimeOffset.UtcNow)
            .WithBenchmark(new BenchmarkRun("qwopus-9b", 42.5, 200, 4.7, "High", DateTimeOffset.UtcNow))
            .WithBenchmark(new BenchmarkRun("qwopus-9b", 85.1, 400, 4.7, "High", DateTimeOffset.UtcNow))
            .WithBenchmark(new BenchmarkRun("router-1.2b", 300.0, 100, 0.33, "High", DateTimeOffset.UtcNow));
        Assert.Equal(85.1, Profiles.BestMeasuredTokS(profile, "qwopus-9b"));
        Assert.Equal(300.0, Profiles.BestMeasuredTokS(profile, "router-1.2b"));
    }

    [Fact]
    public void ProfileStore_RoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aetherin-profiles-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ProfileStore(dir);
            var profile = Profiles.FromProbe("My Rig", new DeviceProbe(true, [Gpu("CUDA0", 12)]), 32UL * 1024 * 1024 * 1024, DateTimeOffset.UtcNow)
                .WithBenchmark(new BenchmarkRun("qwopus-9b", 85.1, 400, 4.7, "High", DateTimeOffset.UtcNow));
            store.Save(profile);
            var loaded = store.Load("My Rig");
            Assert.NotNull(loaded);
            Assert.Equal("My Rig", loaded!.Name);
            Assert.Equal("High", loaded.Tier);
            Assert.Single(loaded.Benchmarks);
            Assert.Equal(85.1, loaded.Benchmarks[0].TokPerSecond);
            Assert.Single(store.List());
            Assert.Null(store.Load("does-not-exist"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
