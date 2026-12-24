using System.Text.Json;

namespace Aetherin.Fleet;

/// <summary>
/// Fit planner: given a model and this machine's hardware, enumerate the
/// execution plans that can actually fit (GPU, dual-GPU, MoE expert split,
/// mmap stream, LAN peer, cloud, CPU) and score them under a policy.
/// Ported from PocketFleet's <c>pocketfleet/planner.py</c> (candidates /
/// choose_plan / _score) — the contract only; the C# engine already owns
/// the llama.cpp flags via <c>Aetherin.Engine</c> fit checks. Scoring
/// weights are the same PROFILES as <see cref="Fleet.Profiles"/>.
/// </summary>
public static class Planner
{
    /// <summary>Time-to-first-token by tier (PocketFleet TTFT).</summary>
    public static readonly IReadOnlyDictionary<string, double> Ttft = new Dictionary<string, double>
    {
        ["gpu_full"] = 0.05,
        ["gpu_dual"] = 0.08,
        ["expert_tier"] = 0.12,
        ["stream"] = 0.20,
        ["remote"] = 0.15,
        ["cpu"] = 0.10,
        ["cloud"] = 0.10,
    };

    /// <summary>Score a plan under a policy (PocketFleet <c>_score</c>).
    /// A cloud plan's privacy penalty is the profile's <c>privacy</c> weight;
    /// the <c>cloud</c> weight adds a flat penalty on top.</summary>
    public static double Score(Plan plan, PolicyWeights weights)
    {
        var latency = 256.0 / Math.Max(plan.EstTokS, 0.1) + Ttft.GetValueOrDefault(plan.Kind, 0.2);
        var energy = plan.Watts / 100.0;
        var cost = plan.CostPer1k * 0.256 * 100.0;
        var privacy = plan.Kind == "cloud" ? 1.0 : 0.0;
        return weights.Q * plan.Quality
            - weights.Lat * latency
            - weights.Energy * energy
            - weights.Cost * cost
            - weights.Privacy * privacy
            - weights.Cloud * privacy;
    }

    /// <summary>Enumerate plausible plans for a model on this machine.</summary>
    /// <param name="info">Model metadata: size_bytes, name, is_moe, context_length.</param>
    /// <param name="hw">Hardware: gpus[{vram_total_mib, vram_free_mib}], vulkan[{vram_total_mib}], ram{free_gb}.</param>
    /// <param name="backends">Configured backends (first enabled match wins per tier).</param>
    /// <param name="allowCloud">Cloud escape hatch only when true.</param>
    /// <param name="margin">Safety margin (PocketFleet default 0.9).</param>
    public static IReadOnlyList<Plan> Candidates(
        JsonElement info,
        JsonElement hw,
        IReadOnlyList<BackendCfg> backends,
        bool allowCloud = false,
        double margin = 0.9)
    {
        var modelMib = Num(info, "size_bytes", 0) / 1024.0 / 1024.0;
        var (vramTotal, vramFree) = VramMib(hw);
        var ramFreeMib = Num(hw, "ram", "free_gb", 0) * 1024.0;
        var vulkan = hw.ValueKind == JsonValueKind.Object && hw.TryGetProperty("vulkan", out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().ToList() : [];
        var ctx = DefaultCtx(info, null);
        var isMoe = Bool(info, "is_moe");
        var name = Str(info, "name");
        var outPlans = new List<Plan>();

        BackendCfg? Pick(params string[] tags) => backends.FirstOrDefault(b => b.Enabled && tags.All(t => b.Tags.Contains(t, StringComparer.OrdinalIgnoreCase)));
        BackendCfg? PickKind(string kind) => backends.FirstOrDefault(b => b.Enabled && b.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));
        BackendCfg? PickCloud() => backends.FirstOrDefault(b => b.Enabled && b.IsCloud);
        BackendCfg? PickRemote() => backends.FirstOrDefault(b => b.Enabled && b.Tags.Any(t => t.Equals("remote", StringComparison.OrdinalIgnoreCase) || t.Equals("lan", StringComparison.OrdinalIgnoreCase)));
        BackendCfg? PickLlamacpp() => PickKind("llamacpp") ?? PickKind("local");

        // 1. everything fits in the discrete GPU
        if (vramFree > 0 && modelMib <= vramFree * margin)
        {
            var b = PickKind("cuda") ?? PickKind("gpu");
            outPlans.Add(new Plan(
                Kind: "gpu_full", Backend: b?.Name, Model: name, Ctx: DefaultCtx(info, b),
                Flags: ["-ngl", "99", "-fa", "on", "--fit", "on"], Quality: 5,
                Watts: b?.Watts ?? 115, EstTokS: Fleet.DefaultSpeed("gpu_full"),
                Reason: $"{modelMib:0} MiB fits in {vramFree} MiB free VRAM", VramMib: (int)(modelMib * 1.05)));
        }

        // 2. one model, two Vulkan GPUs
        if (vulkan.Count >= 2)
        {
            var total = vulkan.Sum(g => (long)Num(g, "vram_total_mib"));
            if (modelMib <= total * margin * 0.95)
            {
                var b = Pick("dual");
                var v0 = (long)Num(vulkan[0], "vram_total_mib");
                var v1 = (long)Num(vulkan[1], "vram_total_mib");
                var ts = v0 == 0 ? 0.5 : (double)v0 / (v0 + v1);
                outPlans.Add(new Plan(
                    Kind: "gpu_dual", Backend: b?.Name, Model: name, Ctx: DefaultCtx(info, b),
                    Flags: ["-dev", "Vulkan0,Vulkan1", "-ts", $"{ts:0.00},{1 - ts:0.00}", "-ngl", "99", "-fa", "on", "--fit", "on"],
                    Quality: 4, Watts: b?.Watts ?? 130, EstTokS: Fleet.DefaultSpeed("gpu_dual"),
                    Reason: $"{modelMib:0} MiB across Vulkan0+Vulkan1 ({total} MiB total)",
                    VramMib: (int)total,
                    Notes: ["Vulkan build required; dGPU-via-Vulkan is usually slower than CUDA"]));
            }
        }

        // 3. MoE: experts on CPU RAM, attention on the GPU
        if (isMoe && (vramFree + ramFreeMib * 0.75) > modelMib * 0.9)
        {
            var b = PickLlamacpp();
            outPlans.Add(new Plan(
                Kind: "expert_tier", Backend: b?.Name, Model: name, Ctx: DefaultCtx(info, b),
                Flags: ["-ngl", "99", "-fa", "on", "--fit", "on"], Quality: 4,
                Watts: b?.Watts ?? 125, EstTokS: Fleet.DefaultSpeed("expert_tier"),
                Reason: "MoE: attention/shared tensors on GPU, expert tensors in RAM",
                VramMib: (int)vramFree, RamGib: Math.Round(Math.Max(0, modelMib - vramFree) / 1024.0, 1),
                Notes: ["llama.cpp --fit chooses the split; only 2 of 8 experts fire per token"]));
        }

        // 4. stream from RAM/mmapped disk when nothing fits
        if (ramFreeMib > 1024)
        {
            var b = PickLlamacpp();
            outPlans.Add(new Plan(
                Kind: "stream", Backend: b?.Name, Model: name, Ctx: Math.Min(ctx, 8192),
                Flags: ["-ngl", "99", "-fa", "on", "--fit", "on", "-lm", "mmap"], Quality: 3,
                Watts: b?.Watts ?? 120, EstTokS: Fleet.DefaultSpeed("stream"),
                Reason: "model exceeds VRAM; mmap + expert offload keeps memory pressure low",
                VramMib: (int)vramFree, RamGib: Math.Round(Math.Min(modelMib, ramFreeMib) / 1024.0, 1)));
        }

        // 5. a peer machine
        var remote = PickRemote();
        if (remote is not null)
            outPlans.Add(new Plan(
                Kind: "remote", Backend: remote.Name, Model: string.IsNullOrEmpty(remote.Model) ? name : remote.Model,
                Ctx: remote.Ctx, Flags: [], Quality: remote.Quality, Watts: 0,
                EstTokS: Fleet.DefaultSpeed("remote"),
                Reason: "a LAN peer advertises this capability",
                Notes: ["network latency is added to every token hop"]));

        // 6. cloud escape hatch
        var cloud = PickCloud();
        if (allowCloud && cloud is not null)
            outPlans.Add(new Plan(
                Kind: "cloud", Backend: cloud.Name, Model: cloud.Model, Ctx: cloud.Ctx, Flags: [],
                Quality: cloud.Quality, Watts: 0, EstTokS: Fleet.DefaultSpeed("cloud"),
                CostPer1k: cloud.CostPer1k,
                Reason: "cloud backend configured and allowed by policy",
                Notes: ["prompt leaves the machine"]));

        // 7. CPU fallback, always possible
        var cpu = PickLlamacpp();
        outPlans.Add(new Plan(
            Kind: "cpu", Backend: cpu?.Name, Model: name, Ctx: Math.Min(ctx, 4096),
            Flags: ["-ngl", "0"], Quality: 1, Watts: cpu?.Watts ?? 45,
            EstTokS: Fleet.DefaultSpeed("cpu"),
            Reason: "CPU-only fallback", VramMib: 0,
            RamGib: Math.Round(modelMib / 1024.0, 1)));

        return outPlans;
    }

    /// <summary>Score and rank all candidates; the winner carries runner-up
    /// notes (PocketFleet <c>choose_plan</c>).</summary>
    public static Plan ChoosePlan(
        JsonElement info, JsonElement hw, IReadOnlyList<BackendCfg> backends,
        string policy = "balanced", bool allowCloud = false, double margin = 0.9)
    {
        var weights = Fleet.Profiles.GetValueOrDefault(policy, Fleet.Profiles["balanced"]);
        var scored = Candidates(info, hw, backends, allowCloud, margin)
            .Select(p => p with { Score = Math.Round(Score(p, weights), 3) })
            .OrderByDescending(p => p.Score).ToList();
        var best = scored[0];
        var notes = (best.Notes ?? []).ToList();
        notes.AddRange(scored.Skip(1).Take(2).Select(p => $"runner-up: {p.Kind} ({p.Backend}) score {p.Score}"));
        return best with { Notes = notes };
    }

    private static int DefaultCtx(JsonElement info, BackendCfg? backend)
    {
        if (backend is { Ctx: > 0 }) return backend.Ctx;
        var trained = (long)Num(info, "context_length", 8192);
        return (int)Math.Min(trained, 32768);
    }

    private static (long Total, long Free) VramMib(JsonElement hw)
    {
        if (hw.ValueKind != JsonValueKind.Object) return (0, 0);
        if (hw.TryGetProperty("gpus", out var gpus) && gpus.ValueKind == JsonValueKind.Array && gpus.GetArrayLength() > 0)
            return ((long)Num(gpus[0], "vram_total_mib"), (long)Num(gpus[0], "vram_free_mib"));
        if (hw.TryGetProperty("cuda", out var cuda) && cuda.ValueKind == JsonValueKind.Array && cuda.GetArrayLength() > 0)
            return ((long)Num(cuda[0], "vram_total_mib"), (long)Num(cuda[0], "vram_free_mib"));
        return (0, 0);
    }

    private static double Num(JsonElement el, string key, double fallback = 0) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble() : fallback;

    private static double Num(JsonElement el, string key, string sub, double fallback = 0) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var inner)
            && inner.ValueKind == JsonValueKind.Object && inner.TryGetProperty(sub, out var v)
            && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : fallback;

    private static bool Bool(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement el, string key) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
}

/// <summary>One execution plan (PocketFleet <c>Plan</c>).</summary>
public sealed record Plan(
    string Kind,
    string? Backend,
    string? Model,
    int Ctx,
    IReadOnlyList<string> Flags,
    int Quality = 3,
    double Watts = 0,
    double EstTokS = 10.0,
    double CostPer1k = 0,
    double Score = 0,
    string Reason = "",
    int VramMib = 0,
    double RamGib = 0,
    IReadOnlyList<string>? Notes = null);
