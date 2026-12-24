namespace Aetherin.Fleet;

/// <summary>
/// Routing audit ring (PocketFleet <c>app.state.audit</c> in server.py):
/// what was routed, where, under which policy, and whether it was blocked.
/// In-memory, newest last; bounded so a long session cannot grow it
/// without limit (PocketFleet: 1000 entries). The shell persists the tail
/// to <c>audit.jsonl</c> on demand; the ring itself never writes disk.
/// </summary>
public sealed class AuditLog
{
    private readonly List<AuditEntry> _entries = [];
    private readonly int _capacity;

    public AuditLog(int capacity = 1000)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    /// <summary>Record one routing decision. <paramref name="blocked"/>
    /// explains a refusal (e.g. cloud when <c>allowCloud</c> is off); empty
    /// when the request was served.</summary>
    public void Record(
        string requested, string backend, string model, string policy,
        string privacy = "cloud-allowed", bool cloud = false, int status = 0,
        double latencyMs = 0, string blocked = "")
    {
        _entries.Add(new AuditEntry(
            Time: DateTimeOffset.UtcNow, Requested: requested, Backend: backend,
            Model: model, Policy: policy, Privacy: privacy, Cloud: cloud,
            Status: status, LatencyMs: latencyMs, Blocked: blocked));
        if (_entries.Count > _capacity)
            _entries.RemoveRange(0, _entries.Count - _capacity);
    }

    /// <summary>Newest-first, at most <paramref name="limit"/> entries
    /// (PocketFleet <c>/pocketfleet/audit</c>).</summary>
    public IReadOnlyList<AuditEntry> Recent(int limit = 50)
    {
        if (limit < 1 || limit > 1000) throw new ArgumentOutOfRangeException(nameof(limit));
        return _entries.TakeLast(Math.Min(limit, _entries.Count)).Reverse().ToList();
    }

    public int Count => _entries.Count;

    public void Clear() => _entries.Clear();
}

/// <summary>One audit record (PocketFleet entry shape).</summary>
public sealed record AuditEntry(
    DateTimeOffset Time,
    string Requested,
    string Backend,
    string Model,
    string Policy,
    string Privacy,
    bool Cloud,
    int Status,
    double LatencyMs,
    string Blocked);
