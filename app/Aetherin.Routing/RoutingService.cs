using Aetherin.Engine;
using Aetherin.Fleet;

namespace Aetherin.Routing;

/// <summary>
/// Decision layer composing the two ports: <see cref="Router"/> picks a
/// model (big vs router) and <see cref="FleetRegistry"/> picks a backend.
/// The decision is then recorded in an <see cref="AuditLog"/> so every
/// answer shows provenance (PLAN.md definition of done #2). The LLM
/// classifier call is injected — the shell wires it to
/// <c>LlamaManager.ClassifyAsync</c>; tests inject a stub.
/// </summary>
public sealed class RoutingService(
    FleetRegistry registry,
    AuditLog audit,
    Func<string, Task<string?>>? classifier = null)
{
    private readonly FleetRegistry _registry = registry;
    private readonly AuditLog _audit = audit;
    private readonly Func<string, Task<string?>>? _classifier = classifier;

    /// <summary>Decide where a prompt goes. Pipeline:</summary>
    /// <list type="number">
    /// <item>Cloud pin (explicit user choice) — only when the pin is
    /// present and cloud is allowed; never for <c>private</c> policy.</item>
    /// <item>Router: forced keywords, then LLM classifier, then heuristic.</item>
    /// <item>Fleet: pick a backend under the policy, cloud excluded
    /// unless allowed and policy is not <c>private</c>.</item>
    /// </list>
    /// <para>Every call records one audit entry, including blocks.</para>
    public async Task<RouteDecision> DecideAsync(
        string prompt,
        IReadOnlyList<Router.Candidate> models,
        Router.Settings settings,
        string policy = "auto",
        CloudPin? cloudPin = null,
        CancellationToken cancel = default)
    {
        var started = DateTimeOffset.UtcNow;
        var decision = await Router.RouteAsync(prompt, models, settings, _classifier);

        // Cloud pin: explicit choice wins, but only with allowCloud and not
        // under the private policy (the "private never selects cloud" rule).
        if (cloudPin is not null && _registry.AllowCloud
            && !policy.Equals("private", StringComparison.OrdinalIgnoreCase))
        {
            var pinDecision = new RouteDecision(
                Backend: $"cloud:{cloudPin.Provider}:{cloudPin.Model}",
                Model: cloudPin.Model,
                Via: "cloud-pin", Note: "pinned cloud model",
                Policy: policy, Blocked: "");
            _audit.Record(prompt, pinDecision.Backend, pinDecision.Model, policy,
                privacy: "cloud-allowed", cloud: true, status: 200,
                latencyMs: (DateTimeOffset.UtcNow - started).TotalMilliseconds);
            return pinDecision;
        }

        var backend = _registry.Pick(policy);
        if (backend is null)
        {
            _audit.Record(prompt, "", decision.ModelId, policy,
                status: 503, blocked: "no fleet backend available");
            return new RouteDecision("", decision.ModelId, decision.Via,
                decision.Note, policy, Blocked: "no fleet backend available");
        }

        // The router chose a model; if the picked backend serves a
        // different model, prefer the backend's model (the pool is the
        // source of truth for what is actually resident). Local backends
        // without a model pinned serve whatever the router chose.
        var model = string.IsNullOrEmpty(backend.Cfg.Model) ? decision.ModelId : backend.Cfg.Model;
        var result = new RouteDecision(
            Backend: backend.Cfg.Name, Model: model, Via: decision.Via,
            Note: decision.Note, Policy: policy, Blocked: "",
            LatencyMs: (DateTimeOffset.UtcNow - started).TotalMilliseconds);
        _audit.Record(prompt, result.Backend, result.Model, policy,
            privacy: backend.Cfg.IsCloud ? "cloud" : "local",
            cloud: backend.Cfg.IsCloud, status: 200, latencyMs: result.LatencyMs);
        return result;
    }
}

/// <summary>Explicit cloud-model pin from the user (provider:model).</summary>
public sealed record CloudPin(string Provider, string Model);

/// <summary>Full routing decision: backend, model, provenance, policy.</summary>
public sealed record RouteDecision(
    string Backend,
    string Model,
    string Via,
    string Note,
    string Policy,
    string Blocked,
    double LatencyMs = 0)
{
    /// <summary>Provenance line shown under every answer (UI.md).</summary>
    public string Provenance => Blocked.Length > 0
        ? $"{Backend} · {Model} · {Policy} · BLOCKED: {Blocked}"
        : $"{Backend} · {Model} · {Policy} · {Via} · {Note}";
}
