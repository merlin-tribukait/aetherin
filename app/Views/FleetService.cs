using System.Text;
using Aetherin.Common;
using Aetherin.Engine;
using Aetherin.Fleet;
using Aetherin.Routing;

namespace Aetherin.Views;

/// <summary>
/// The shell's single fleet entry point: owns the <see cref="FleetRegistry"/>,
/// the <see cref="RoutingService"/>, and the audit ring, and feeds them from
/// the real engine (model snapshot, device probe, system RAM) and from
/// <c>fleet.toml</c> next to the app data root. This is the WinUI counterpart
/// of <c>prototype/backend/control_plane.py</c> — same policy weights,
/// same decision pipeline, same audit shape — so a decision made here and
/// one made by the bridge agree.
/// </summary>
public sealed class FleetService
{
    private static readonly Lazy<FleetService> _instance = new(() => new FleetService());
    public static FleetService Instance => _instance.Value;

    private readonly HttpClient _http = new();
    private readonly object _lock = new();
    private FleetRegistry? _registry;
    private AuditLog? _audit;

    private FleetService() { }

    /// <summary>
    /// The live registry, rebuilt from <c>fleet.toml</c> (when present) plus
    /// the local llama-server router. Rebuilds whenever <c>fleet.toml</c> is
    /// edited or the manager restarts; the registry is cheap, so callers
    /// just read <see cref="Registry"/> after <see cref="Reload"/> (or after
    /// the first <see cref="Registry"/> access, which builds it lazily).
    /// </summary>
    public FleetRegistry Registry
    {
        get
        {
            lock (_lock)
            {
                if (_registry is null)
                    _registry = BuildRegistry();
                return _registry;
            }
        }
    }

    public AuditLog Audit
    {
        get
        {
            lock (_lock)
            {
                if (_audit is null)
                {
                    _audit = new AuditLog();
                    RestoreAuditTail();
                }
                return _audit;
            }
        }
    }

    public RoutingService Router => new(Registry, Audit, Classifier);

    /// <summary>Rebuild the registry from disk + engine state and probe health.</summary>
    public async Task ReloadAsync(CancellationToken cancel = default)
    {
        lock (_lock) { _registry = BuildRegistry(); }
        await Registry.CheckAllAsync(_http, cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Decide where <paramref name="prompt"/> goes: forced keywords, then the
    /// LLM classifier (the loaded router model), then the heuristic; then a
    /// backend pick under the active policy. Records one audit entry and
    /// persists it. Cloud pins are only honoured when <c>AllowCloud</c> and
    /// the policy is not <c>private</c> — enforced in <see cref="RoutingService"/>.
    /// </summary>
    public async Task<RouteDecision> DecideAsync(
        string prompt,
        string policy,
        CloudPin? cloudPin = null,
        CancellationToken cancel = default)
    {
        var settings = new Aetherin.Engine.Router.Settings(
            Classifier: Settings.Current.UseClassifier,
            ForcedKeywords: Settings.Current.UseForcedKeywords);
        var models = await CandidatesAsync(cancel).ConfigureAwait(false);
        var decision = await Router.DecideAsync(prompt, models, settings, policy, cloudPin, cancel)
            .ConfigureAwait(false);
        PersistAudit(Audit.Recent(1).FirstOrDefault());
        return decision;
    }

    /// <summary>Health-probe every backend once (used by the Fleet panel).</summary>
    public Task CheckHealthAsync(CancellationToken cancel = default)
        => Registry.CheckAllAsync(_http, cancel);

    /// <summary>
    /// Best fit plan for a model file on this machine, from a live device
    /// probe + system RAM. Returns null when the probe fails (fail-open:
    /// the UI shows "no plan", never a guessed number).
    /// </summary>
    public async Task<Plan?> FitPlanAsync(
        string modelId, string? modelPath, string policy,
        CancellationToken cancel = default)
    {
        try
        {
            var info = new Dictionary<string, object?> { ["name"] = modelId };
            if (modelPath is not null && File.Exists(modelPath))
                info["size_bytes"] = new FileInfo(modelPath).Length;
            var probe = await LlamaManager.Shared.ProbeDevicesAsync(cancel).ConfigureAwait(false);
            if (!probe.Succeeded) return null;
            if (!SystemMemory.TryGet(out _, out var freeRam)) return null;
            using var hwDoc = BuildHardwareJson(probe.Devices, freeRam);
            using var modelDoc = System.Text.Json.JsonSerializer.SerializeToDocument(info);
            var configs = Registry.All.Select(s => s.Cfg).ToList();
            return Planner.ChoosePlan(modelDoc.RootElement.Clone(), hwDoc.RootElement.Clone(),
                configs, policy, Registry.AllowCloud);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Stream a chat completion for a decision. Local backends go through
    /// <see cref="LlamaManager.StreamChatAsync"/>; cloud decisions go
    /// through <see cref="CloudCatalog.StreamChatAsync"/> with DPAPI keys.
    /// Throws when the decision was blocked — callers surface
    /// <see cref="RouteDecision.Provenance"/>.
    /// </summary>
    public async IAsyncEnumerable<string> StreamAsync(
        RouteDecision decision, string prompt,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
    {
        if (decision.Blocked.Length > 0)
            throw new InvalidOperationException(decision.Blocked);
        if (decision.Backend.StartsWith("cloud:", StringComparison.Ordinal))
        {
            var parts = decision.Backend.Split(':', 2);
            var provider = await CloudCatalogProviderAsync(parts[1], cancel).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"cloud provider '{parts[1]}' not in catalog");
            var body = $$"""{"messages":[{"role":"user","content":{{System.Text.Json.JsonSerializer.Serialize(prompt)}}}] ,"stream":true}""";
            // CloudCatalog.StreamChatAsync is callback-based; accumulate the
            // deltas and yield the joined text once the stream completes.
            // Local backends stream incrementally below — cloud parity is a
            // follow-up, not a blocker for the decision path.
            var buffer = new StringBuilder();
            await CloudCatalog.StreamChatAsync(_http, provider, decision.Model, body,
                id => Settings.Current.CloudKeys.TryGetValue(id, out var key) ? key : null,
                async line =>
                {
                    if (line.StartsWith("data:", StringComparison.Ordinal)
                        && !line.Trim().Equals("data: [DONE]", StringComparison.Ordinal))
                    {
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(line[5..].Trim());
                            if (doc.RootElement.TryGetProperty("choices", out var choices)
                                && choices.GetArrayLength() > 0
                                && choices[0].TryGetProperty("delta", out var delta)
                                && delta.TryGetProperty("content", out var c)
                                && c.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                buffer.Append(c.GetString());
                            }
                        }
                        catch { /* partial SSE line: skip */ }
                    }
                    await Task.CompletedTask.ConfigureAwait(false);
                }, cancel).ConfigureAwait(false);
            yield return buffer.ToString();
        }
        else
        {
            await foreach (var chunk in LlamaManager.Shared.StreamChatAsync(prompt, decision.Model, cancel)
                .WithCancellation(cancel).ConfigureAwait(false))
                yield return chunk;
        }
    }

    // ---- internals -------------------------------------------------------

    private async Task<IReadOnlyList<Aetherin.Engine.Router.Candidate>> CandidatesAsync(CancellationToken cancel)
    {
        try
        {
            var models = await LlamaManager.Shared.GetModelsAsync(cancel).ConfigureAwait(false);
            return models.Select(m => new Aetherin.Engine.Router.Candidate(
                m.Id, m.Id, IsRouterModel(m.Id) ? Aetherin.Engine.Router.Role.Router : Aetherin.Engine.Router.Role.Big, m.IsLoaded)).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Router models are the ~1B class (LFM / 1.2B), matching the
    /// prototype's role derivation.</summary>
    internal static bool IsRouterModel(string id)
        => id.Contains("1.2B", StringComparison.OrdinalIgnoreCase)
           || id.Contains("LFM", StringComparison.OrdinalIgnoreCase);

    private Func<string, Task<string?>>? Classifier => async prompt =>
    {
        var router = LlamaManager.Shared.LastModelsSnapshot
            .FirstOrDefault(m => IsRouterModel(m.Id) && m.IsLoaded);
        return router is null
            ? null
            : await LlamaManager.Shared.ClassifyAsync(prompt, router.Id).ConfigureAwait(false);
    };

    private FleetRegistry BuildRegistry()
    {
        var configs = new List<BackendCfg>();
        var mgr = LlamaManager.Shared;
        configs.Add(new BackendCfg
        {
            Name = "local",
            Kind = "llamacpp",
            Url = $"http://{mgr.ConnectAddress}:{mgr.ServerPort}",
            Quality = 4,
            Watts = 150,
            Tags = ["local", "gpu_full"],
        });
        foreach (var cfg in FleetConfig.Load())
        {
            if (configs.All(c => !string.Equals(c.Name, cfg.Name, StringComparison.OrdinalIgnoreCase)))
                configs.Add(cfg);
        }
        return new FleetRegistry(configs, allowCloud: Settings.Current.AllowCloud);
    }

    private async Task<CloudCatalog.CloudProvider?> CloudCatalogProviderAsync(
        string providerId, CancellationToken cancel)
    {
        var json = await CloudCatalog.FetchAsync(_http, cancel).ConfigureAwait(false);
        return CloudCatalog.ParseProviders(json).FirstOrDefault(
            p => p.Id.Equals(providerId, StringComparison.OrdinalIgnoreCase));
    }

    private void PersistAudit(AuditEntry? entry)
    {
        if (entry is null) return;
        try
        {
            var dir = Path.Combine(AppData.Root, "audit");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "audit.jsonl"),
                System.Text.Json.JsonSerializer.Serialize(new
                {
                    entry.Time, entry.Requested, entry.Backend, entry.Model,
                    entry.Policy, entry.Privacy, entry.Cloud, entry.Status,
                    entry.LatencyMs, entry.Blocked,
                }) + "\n");
        }
        catch { /* audit persistence is best-effort */ }
    }

    private void RestoreAuditTail()
    {
        try
        {
            var path = Path.Combine(AppData.Root, "audit", "audit.jsonl");
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadLines(path).TakeLast(1000))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = System.Text.Json.JsonDocument.Parse(line);
                var r = doc.RootElement;
                Audit.Record(
                    r.GetProperty("Requested").GetString() ?? "",
                    r.GetProperty("Backend").GetString() ?? "",
                    r.GetProperty("Model").GetString() ?? "",
                    r.GetProperty("Policy").GetString() ?? "auto",
                    privacy: r.GetProperty("Privacy").GetString() ?? "cloud-allowed",
                    cloud: r.GetProperty("Cloud").GetBoolean(),
                    status: r.GetProperty("Status").GetInt32(),
                    latencyMs: r.GetProperty("LatencyMs").GetDouble(),
                    blocked: r.GetProperty("Blocked").GetString() ?? "");
            }
        }
        catch { /* corrupt tail: start fresh rather than crash the flyout */ }
    }

    private static System.Text.Json.JsonDocument BuildHardwareJson(
        IReadOnlyList<LlamaDevice> devices, ulong freeRamBytes)
    {
        var gpus = devices
            .Where(d => d.Kind is DeviceKind.Cuda or DeviceKind.Vulkan or DeviceKind.Metal)
            .Select(d => new { vram_total_mib = d.TotalBytes / (1024 * 1024), vram_free_mib = d.FreeBytes / (1024 * 1024) })
            .ToList();
        var vulkan = devices.Where(d => d.Kind == DeviceKind.Vulkan)
            .Select(d => new { vram_total_mib = d.TotalBytes / (1024 * 1024) }).ToList();
        return System.Text.Json.JsonSerializer.SerializeToDocument(new
        {
            gpus,
            vulkan,
            ram = new { free_gb = freeRamBytes / (1024.0 * 1024 * 1024) },
        });
    }
}
