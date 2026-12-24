using Aetherin.Engine;
using Aetherin.Fleet;
using Aetherin.Routing;
using Xunit;

namespace Aetherin.Routing.Tests;

/// <summary>Tests for <see cref="RoutingService"/>: the composition of
/// Router + Fleet + audit, including the private-never-cloud rule.</summary>
public class RoutingServiceTests
{
    private static readonly Router.Candidate Big =
        new("big.gguf", "Big 9B", Router.Role.Big, true);

    private static readonly Router.Candidate RouterModel =
        new("router.gguf", "Router 1.2B", Router.Role.Router, true);

    private static readonly Router.Settings Default = new();

    // A local llama-server router serves any model — no fixed Model pin.
    private static FleetRegistry LocalPool() => new(
        [new BackendCfg { Name = "local", Url = "http://127.0.0.1:9931", Quality = 4, Watts = 150 }],
        allowCloud: false);

    [Fact]
    public async Task Decide_Code_RoutesToLocalBig()
    {
        var audit = new AuditLog();
        var svc = new RoutingService(LocalPool(), audit);
        var d = await svc.DecideAsync("write a python function", [Big, RouterModel], Default);
        Assert.Equal("local", d.Backend);
        Assert.Equal("big.gguf", d.Model);
        Assert.Equal("llm-router+keyword", d.Via);
        Assert.Equal(1, audit.Count);
        Assert.Equal("local", audit.Recent()[0].Backend);
    }

    [Fact]
    public async Task Decide_Greeting_UsesRouterModelOnLocalBackend()
    {
        var audit = new AuditLog();
        var svc = new RoutingService(LocalPool(), audit);
        var d = await svc.DecideAsync("hello", [Big, RouterModel], Default);
        Assert.Equal("router.gguf", d.Model); // local backend has no pinned model
        Assert.Equal("forced keyword: greeting", d.Note);
    }

    [Fact]
    public async Task Decide_CloudPin_WinsWhenAllowed()
    {
        var registry = new FleetRegistry(
            [new BackendCfg { Name = "local", Url = "http://127.0.0.1:9931", Model = "big.gguf" }],
            allowCloud: true);
        var svc = new RoutingService(registry, new AuditLog());
        var d = await svc.DecideAsync("anything", [Big, RouterModel], Default,
            cloudPin: new CloudPin("openai", "gpt-5"));
        Assert.Equal("cloud:openai:gpt-5", d.Backend);
        Assert.Equal("cloud-pin", d.Via);
    }

    [Fact]
    public async Task Decide_CloudPin_IgnoredWhenPrivate()
    {
        var registry = new FleetRegistry(
            [new BackendCfg { Name = "local", Url = "http://127.0.0.1:9931", Model = "big.gguf" }],
            allowCloud: true);
        var svc = new RoutingService(registry, new AuditLog());
        var d = await svc.DecideAsync("anything", [Big, RouterModel], Default,
            policy: "private", cloudPin: new CloudPin("openai", "gpt-5"));
        Assert.Equal("local", d.Backend);
    }

    [Fact]
    public async Task Decide_CloudPin_IgnoredWhenCloudDisabled()
    {
        var svc = new RoutingService(LocalPool(), new AuditLog());
        var d = await svc.DecideAsync("anything", [Big, RouterModel], Default,
            cloudPin: new CloudPin("openai", "gpt-5"));
        Assert.Equal("local", d.Backend);
    }

    [Fact]
    public async Task Decide_NoBackend_RecordsBlockedAudit()
    {
        var audit = new AuditLog();
        var svc = new RoutingService(new FleetRegistry([]), audit);
        var d = await svc.DecideAsync("hello", [Big, RouterModel], Default);
        Assert.Equal("", d.Backend);
        Assert.Equal("no fleet backend available", d.Blocked);
        Assert.Equal("no fleet backend available", audit.Recent()[0].Blocked);
    }

    [Fact]
    public async Task Decide_PinnedRemoteBackend_OverridesRouterModel()
    {
        var registry = new FleetRegistry(
            [new BackendCfg { Name = "peer", Url = "http://192.168.1.50:9931", Model = "peer-7b", Quality = 5 }],
            allowCloud: false);
        var svc = new RoutingService(registry, new AuditLog());
        var d = await svc.DecideAsync("write a python function", [Big, RouterModel], Default);
        Assert.Equal("peer", d.Backend);
        Assert.Equal("peer-7b", d.Model); // peer advertises one model
    }

    [Fact]
    public async Task Decide_ClassifierStub_DrivesVia()
    {
        var svc = new RoutingService(LocalPool(), new AuditLog(),
            classifier: _ => Task.FromResult<string?>("CHAT"));
        var d = await svc.DecideAsync("tell me something", [Big, RouterModel], Default);
        Assert.Equal("llm-classifier", d.Via);
        Assert.Equal("router.gguf", d.Model);
    }

    [Fact]
    public void Provenance_IncludesPolicyAndVia()
    {
        var d = new RouteDecision("local", "big.gguf", "llm-classifier", "classifier: CODE", "auto", "");
        Assert.Contains("local", d.Provenance);
        Assert.Contains("auto", d.Provenance);
        Assert.Contains("llm-classifier", d.Provenance);
    }
}
