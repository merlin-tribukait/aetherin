using System.Text.Json;
using Aetherin.Engine;

namespace Aetherin.Profiles;

/// <summary>
/// Device profiles and benchmarks. A profile is a <i>measured</i> record of
/// a machine — device probe, RAM, and benchmark runs captured on that
/// machine — never marketing numbers: a tok/s value only exists once a
/// <see cref="BenchmarkRun"/> has been recorded for it. Profiles persist
/// as JSON under <c>%LOCALAPPDATA%\Aetherin\profiles\</c> (see
/// <see cref="ProfileStore"/>); the tier label (Low/Medium/High) is derived
/// from measured VRAM, never guessed from the model name.
/// </summary>
public static class Profiles
{
    /// <summary>Classify a machine from its largest device's total memory:
    /// ≥12 GiB High, ≥8 GiB Medium, else Low (SYSTEM-TIERS.md). CPU-only
    /// (no accelerator) is always Low — it can run small models but the
    /// tier promises what the hardware can sustain.</summary>
    public static string TierFor(IReadOnlyList<LlamaDevice> devices)
    {
        var best = devices.Where(d => d.Kind is DeviceKind.Cuda or DeviceKind.Vulkan or DeviceKind.Metal)
            .OrderByDescending(d => d.TotalBytes).FirstOrDefault();
        if (best is null) return "Low";
        var gib = best.TotalBytes / 1024.0 / 1024.0 / 1024.0;
        return gib >= 12 ? "High" : gib >= 8 ? "Medium" : "Low";
    }

    /// <summary>Best measured tok/s for a model across all runs in the
    /// profile, or null when the model has never been benchmarked on this
    /// machine — callers must not display an estimate as a measurement.</summary>
    public static double? BestMeasuredTokS(DeviceProfile profile, string modelId) =>
        profile.Benchmarks.Where(b => b.Model.Equals(modelId, StringComparison.OrdinalIgnoreCase))
            .Select(b => b.TokPerSecond).DefaultIfEmpty().Max() is var m && m > 0 ? m : null;

    /// <summary>Build a profile from a fresh device probe and system RAM.
    /// Benchmarks start empty — they accumulate only from real runs.</summary>
    public static DeviceProfile FromProbe(string name, DeviceProbe probe, ulong systemRamBytes, DateTimeOffset capturedAt)
    {
        var devices = probe.Devices.Select(d => new DeviceSnapshot(d.Id, d.Name, d.Kind.ToString(), d.TotalBytes, d.FreeBytes)).ToList();
        return new DeviceProfile(
            Name: name,
            Tier: TierFor(probe.Devices),
            Devices: devices,
            SystemRamBytes: systemRamBytes,
            CapturedAt: capturedAt,
            Benchmarks: []);
    }
}

/// <summary>One measured device, as reported by <c>llama --list-devices</c>.</summary>
public sealed record DeviceSnapshot(string Id, string Name, string Kind, ulong TotalBytes, ulong FreeBytes);

/// <summary>One benchmark run: a model, a wall-clock measurement, and the
/// hardware tier it was measured on. Only real runs create these.</summary>
public sealed record BenchmarkRun(
    string Model,
    double TokPerSecond,
    int PredictedTokens,
    double DurationSeconds,
    string Tier,
    DateTimeOffset MeasuredAt);

/// <summary>A machine profile: measured devices, RAM, and benchmark history.</summary>
public sealed record DeviceProfile(
    string Name,
    string Tier,
    IReadOnlyList<DeviceSnapshot> Devices,
    ulong SystemRamBytes,
    DateTimeOffset CapturedAt,
    IReadOnlyList<BenchmarkRun> Benchmarks)
{
    /// <summary>Append a benchmark run, returning a new profile instance
    /// (profiles are immutable records; history is append-only).</summary>
    public DeviceProfile WithBenchmark(BenchmarkRun run) =>
        this with { Benchmarks = [.. Benchmarks, run] };

    /// <summary>Serialize for <c>profiles/*.json</c>. System text/JSON —
    /// the store is local-only, no reflection-based source-gen needed.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static DeviceProfile FromJson(string json) =>
        JsonSerializer.Deserialize<DeviceProfile>(json, JsonOptions)
            ?? throw new JsonException("profile JSON deserialized to null");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
}

/// <summary>JSON file store for device profiles under
/// <c>%LOCALAPPDATA%\Aetherin\profiles\</c>.</summary>
public sealed class ProfileStore(string directory)
{
    private readonly string _directory = directory;

    public void Save(DeviceProfile profile)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, $"{Sanitize(profile.Name)}.json");
        File.WriteAllText(path, profile.ToJson());
    }

    public DeviceProfile? Load(string name)
    {
        var path = Path.Combine(_directory, $"{Sanitize(name)}.json");
        return File.Exists(path) ? DeviceProfile.FromJson(File.ReadAllText(path)) : null;
    }

    public IReadOnlyList<DeviceProfile> List()
    {
        if (!Directory.Exists(_directory)) return [];
        return Directory.EnumerateFiles(_directory, "*.json")
            .Select(f => DeviceProfile.FromJson(File.ReadAllText(f))).ToList();
    }

    private static string Sanitize(string name) =>
        string.Join("_", name.Split(Path.GetInvalidFileNameChars())).Trim('_');
}
