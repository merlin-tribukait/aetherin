namespace Aetherin.Fleet;

/// <summary>
/// Backend pool: health, concurrency and policy-based selection.
/// Ported from PocketFleet's <c>pocketfleet/backends.py</c> (registry /
/// pick / rank / utility) and <c>pocketfleet/planner.py</c> (PROFILES,
/// default speeds). Every backend speaks the OpenAI HTTP API, so a local
/// llama.cpp router, a LAN peer, and a cloud API are interchangeable
/// cells of one pool. Health probing lives in <see cref="FleetRegistry.CheckAsync"/>
/// (injectable <see cref="HttpClient"/>); this module owns mutable state
/// (inflight counts, health) and the selection rules. No PocketFleet code
/// is imported — only the contract is reproduced.
/// </summary>
public static class Fleet
{
    /// <summary>Selection policies, mirroring PocketFleet's POLICIES.</summary>
    public static readonly IReadOnlyList<string> Policies =
        ["auto", "balanced", "fast", "quality", "green", "private", "spread"];

    /// <summary>Utility weights per policy (PocketFleet PROFILES).</summary>
    public static readonly IReadOnlyDictionary<string, PolicyWeights> Profiles =
        new Dictionary<string, PolicyWeights>
        {
            ["quality"] = new(3.0, 0.2, 0.2, 0.5, 0.0, 0.5),
            ["balanced"] = new(2.0, 1.0, 0.5, 1.0, 0.5, 4.0),
            ["fast"] = new(1.0, 3.0, 0.5, 0.5, 0.0, 1.0),
            ["green"] = new(1.0, 0.5, 3.0, 0.5, 0.0, 3.0),
            ["private"] = new(2.0, 1.0, 0.3, 0.5, 3.0, 999.0),
            ["auto"] = new(2.0, 1.0, 0.5, 1.0, 0.5, 4.0),
        };

    /// <summary>Default throughput (tok/s) per planner tier.</summary>
    public static double DefaultSpeed(string kind) => kind switch
    {
        "gpu_full" => 30.0,
        "gpu_dual" => 20.0,
        "expert_tier" => 12.0,
        "stream" => 4.0,
        "remote" => 8.0,
        "worker" => 20.0,
        "cpu" => 2.0,
        "cloud" => 40.0,
        _ => 10.0,
    };

    /// <summary>Map a backend's tags/device onto a planner tier name.</summary>
    public static string PlanKind(BackendCfg cfg)
    {
        var tags = cfg.Tags.Select(t => t.ToLowerInvariant()).ToHashSet();
        var device = cfg.Device.ToLowerInvariant();
        if (cfg.IsCloud) return "cloud";
        if (tags.Contains("remote") || tags.Contains("lan") || tags.Contains("mesh")) return "remote";
        if (tags.Contains("dual")) return "gpu_dual";
        if (tags.Contains("npu") || device.Contains("npu")) return "worker";
        if (tags.Contains("igpu") || device.Contains("gpu.0") || device.Contains("integrated")) return "worker";
        if (tags.Contains("expert")) return "expert_tier";
        return "gpu_full";
    }

    /// <summary>Effective speed: explicit config value, else tier default.</summary>
    public static double BackendSpeed(BackendCfg cfg)
        => cfg.Speed > 0 ? cfg.Speed : DefaultSpeed(PlanKind(cfg));

    /// <summary>Join a backend base URL and an OpenAI path, tolerating a
    /// trailing <c>/v1</c> (a path already rooted at <c>/v1</c> is not doubled).</summary>
    public static string Endpoint(string baseUrl, string path)
    {
        var baseTrimmed = baseUrl.TrimEnd('/');
        var p = path.StartsWith('/') ? path : "/" + path;
        return baseTrimmed.EndsWith("/v1", StringComparison.Ordinal) && p.StartsWith("/v1", StringComparison.Ordinal)
            ? baseTrimmed + p[3..] // strip the path's own leading "/v1"
            : baseTrimmed + p;
    }

    /// <summary>Utility score for the auto/balanced picker. The 256-token
    /// latency proxy and the cloud/queue penalties match PocketFleet's
    /// <c>pick</c> exactly.</summary>
    public static double Utility(BackendState state, PolicyWeights weights)
    {
        var latency = 256.0 / Math.Max(state.Speed, 0.1);
        var energy = state.Cfg.Watts / 100.0;
        var cost = state.Cfg.CostPer1k * 25.6;
        var queue = 8.0 * (state.Inflight / Math.Max(state.Cfg.Limit, 1));
        return weights.Q * state.Cfg.Quality
            - weights.Lat * latency
            - weights.Energy * energy
            - weights.Cost * cost
            - weights.Privacy * (state.Cfg.IsCloud ? 1.0 : 0.0)
            - (state.Cfg.IsCloud ? 6.0 : 0.0)
            - queue;
    }
}

/// <summary>Utility weights for the auto/balanced picker (PocketFleet PROFILES).</summary>
public sealed record PolicyWeights(double Q, double Lat, double Energy, double Cost, double Privacy, double Cloud);

/// <summary>Static backend configuration (PocketFleet BackendCfg).</summary>
public sealed record BackendCfg
{
    public required string Name { get; init; }
    public string Kind { get; init; } = "openai";
    public string Url { get; init; } = "";
    public string Model { get; init; } = "";
    public string Device { get; init; } = "";
    public int Ctx { get; init; } = 8192;
    public int Limit { get; init; } = 1;
    public int Quality { get; init; } = 3;
    public double Speed { get; init; }
    public double Watts { get; init; }
    public double CostPer1k { get; init; }
    public string ApiKeyEnv { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public IReadOnlyList<string> Tags { get; init; } = [];
    public double TimeoutSeconds { get; init; } = 600.0;

    public bool IsCloud => Tags.Any(t => t.Equals("cloud", StringComparison.OrdinalIgnoreCase))
        || Kind.Equals("cloud", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Mutable per-backend runtime state (PocketFleet BackendState).</summary>
public sealed class BackendState(BackendCfg cfg)
{
    public BackendCfg Cfg { get; } = cfg;
    public int Inflight { get; internal set; }
    public int Total { get; internal set; }
    public int Errors { get; internal set; }
    public bool? Healthy { get; internal set; }
    public string LastError { get; internal set; } = "";
    public DateTimeOffset LastChecked { get; internal set; } = DateTimeOffset.UnixEpoch;
    public double LastLatencyMs { get; internal set; }

    public string Kind => Fleet.PlanKind(Cfg);
    public double Speed => Fleet.BackendSpeed(Cfg);
    public bool Busy => Inflight >= Math.Max(Cfg.Limit, 1);
}

/// <summary>All configured backends plus the selection policy (PocketFleet Registry).</summary>
public sealed class FleetRegistry
{
    private readonly List<BackendState> _states;

    public FleetRegistry(IEnumerable<BackendCfg> configs, bool allowCloud = false)
    {
        AllowCloud = allowCloud;
        _states = configs.Where(c => c.Enabled).Select(c => new BackendState(c)).ToList();
    }

    public bool AllowCloud { get; set; }

    public BackendState? Get(string name) => _states.FirstOrDefault(s => s.Cfg.Name == name);
    public IReadOnlyList<BackendState> All => _states;
    public IReadOnlyList<BackendState> Online => _states.Where(s => s.Healthy != false).ToList();

    public BackendState? ByModel(string model)
        => _states.FirstOrDefault(s => s.Cfg.Model.Equals(model, StringComparison.OrdinalIgnoreCase));

    /// <summary>Eligible pool for a policy: online backends, cloud excluded
    /// unless <c>allowCloud</c> and policy is not <c>private</c>. Falls back
    /// to local-only when the online pool is empty.</summary>
    public IReadOnlyList<BackendState> Candidates(string policy = "auto")
    {
        var cloudOk = AllowCloud && !policy.Equals("private", StringComparison.OrdinalIgnoreCase);
        var pool = Online.Where(s => cloudOk || !s.Cfg.IsCloud).ToList();
        if (pool.Count == 0)
        {
            var local = _states.Where(s => !s.Cfg.IsCloud).ToList();
            pool = local.Count > 0 ? local : (cloudOk ? _states.ToList() : []);
        }
        return pool;
    }

    /// <summary>Pick one backend for a policy. <c>spread</c> = least loaded,
    /// <c>fast</c> = fastest, <c>quality</c> = highest quality, <c>green</c> =
    /// lowest watts, else the weighted utility (PocketFleet pick).</summary>
    public BackendState? Pick(string policy = "auto")
    {
        var pool = Candidates(policy);
        if (pool.Count == 0) return null;
        return policy.ToLowerInvariant() switch
        {
            "spread" => pool.OrderBy(s => (double)s.Inflight / Math.Max(s.Cfg.Limit, 1))
                            .ThenByDescending(s => s.Cfg.Quality).First(),
            "fast" => pool.OrderByDescending(s => s.Speed).ThenBy(s => s.Inflight).First(),
            "quality" => pool.OrderByDescending(s => s.Cfg.Quality).ThenByDescending(s => s.Speed).First(),
            "green" => pool.OrderBy(s => s.Cfg.Watts > 0 ? s.Cfg.Watts : 999.0)
                           .ThenByDescending(s => s.Cfg.Quality).First(),
            _ => pool.MaxBy(s => Fleet.Utility(s, Fleet.Profiles.GetValueOrDefault(policy, Fleet.Profiles["balanced"]))),
        };
    }

    /// <summary>Chosen backend first, then the rest by quality/speed.</summary>
    public IReadOnlyList<BackendState> Rank(string policy = "auto")
    {
        var chosen = Pick(policy);
        var rest = Candidates(policy).Where(s => s != chosen)
            .OrderByDescending(s => s.Cfg.Quality).ThenByDescending(s => s.Speed).ToList();
        return chosen is null ? rest : [chosen, .. rest];
    }

    /// <summary>Probe one backend's <c>/health</c> (HTTP &lt; 500 = healthy).
    /// Inject the <see cref="HttpClient"/> so tests use a stub handler.</summary>
    public async Task CheckAsync(HttpClient http, BackendState state, CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        try
        {
            using var resp = await http.GetAsync(Fleet.Endpoint(state.Cfg.Url, "/health"), cancel);
            var ok = (int)resp.StatusCode < 500;
            state.Healthy = ok;
            state.LastError = ok ? "" : $"HTTP {(int)resp.StatusCode}";
        }
        catch (HttpRequestException ex)
        {
            state.Healthy = false;
            state.LastError = $"{ex.GetType().Name}: {ex.Message}"[..Math.Min(200, ex.Message.Length + ex.GetType().Name.Length + 2)];
        }
        catch (TaskCanceledException ex)
        {
            state.Healthy = false;
            state.LastError = $"{ex.GetType().Name}: {ex.Message}"[..Math.Min(200, ex.Message.Length)];
        }
        state.LastLatencyMs = (DateTimeOffset.UtcNow - started).TotalMilliseconds;
        state.LastChecked = DateTimeOffset.UtcNow;
    }

    public async Task CheckAllAsync(HttpClient http, CancellationToken cancel = default)
    {
        foreach (var state in _states)
            await CheckAsync(http, state, cancel);
    }
}
