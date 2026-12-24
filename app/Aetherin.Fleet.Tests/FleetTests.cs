using System.Net;
using Aetherin.Fleet;
using Xunit;

namespace Aetherin.Fleet.Tests;

/// <summary>
/// Golden tests for <see cref="Fleet"/>: mirror PocketFleet's
/// <c>backends.py</c> selection rules and <c>planner.py</c> profiles.
/// </summary>
public class FleetTests
{
    private static BackendCfg Gpu(string name, string model, int quality = 4, double watts = 150) =>
        new() { Name = name, Url = "http://127.0.0.1:9931", Model = model, Quality = quality, Watts = watts };

    private static BackendCfg Cloud(string name, string model, double cost = 0.5) =>
        new() { Name = name, Url = "https://api.example.com/v1", Model = model, Kind = "cloud", Tags = ["cloud"], CostPer1k = cost, Quality = 5 };

    [Theory]
    [InlineData("cloud", true, "cloud")]
    [InlineData("gpu", false, "gpu_full")]
    public void PlanKind_MapsTagsAndCloud(string tag, bool isCloud, string expected)
    {
        var cfg = new BackendCfg { Name = "x", Url = "http://h", Kind = isCloud ? "cloud" : "openai", Tags = [tag] };
        Assert.Equal(expected, Fleet.PlanKind(cfg));
    }

    [Theory]
    [InlineData("http://h:9931", "/v1/chat/completions", "http://h:9931/v1/chat/completions")]
    [InlineData("http://h:9931/v1", "/v1/chat/completions", "http://h:9931/v1/chat/completions")]
    [InlineData("http://h:9931/v1/", "chat/completions", "http://h:9931/v1/chat/completions")]
    [InlineData("http://h:9931/", "/health", "http://h:9931/health")]
    public void Endpoint_ToleratesTrailingV1(string baseUrl, string path, string expected)
    {
        Assert.Equal(expected, Fleet.Endpoint(baseUrl, path));
    }

    [Fact]
    public void Candidates_CloudExcludedUnlessAllowed()
    {
        var reg = new FleetRegistry([Gpu("local", "big"), Cloud("cloud1", "gpt")], allowCloud: false);
        Assert.Single(reg.Candidates());
        Assert.Single(reg.Candidates("private"));

        var reg2 = new FleetRegistry([Gpu("local", "big"), Cloud("cloud1", "gpt")], allowCloud: true);
        Assert.Equal(2, reg2.Candidates().Count);
        Assert.Single(reg2.Candidates("private")); // private never selects cloud
    }

    [Fact]
    public void Pick_Fast_PicksFastest()
    {
        var slow = Gpu("slow", "big", watts: 150);
        var fast = Gpu("fast", "big", watts: 150) with { Speed = 80 };
        var reg = new FleetRegistry([slow, fast]);
        Assert.Equal("fast", reg.Pick("fast")!.Cfg.Name);
    }

    [Fact]
    public void Pick_Quality_PicksHighestQuality()
    {
        var reg = new FleetRegistry([Gpu("low", "m", quality: 2), Gpu("high", "m", quality: 5)]);
        Assert.Equal("high", reg.Pick("quality")!.Cfg.Name);
    }

    [Fact]
    public void Pick_Green_PicksLowestWatts()
    {
        var reg = new FleetRegistry([Gpu("hog", "m", watts: 300), Gpu("sip", "m", watts: 30)]);
        Assert.Equal("sip", reg.Pick("green")!.Cfg.Name);
    }

    [Fact]
    public void Pick_Spread_PicksLeastLoaded()
    {
        var reg = new FleetRegistry([Gpu("a", "m"), Gpu("b", "m")]);
        reg.Get("a")!.Inflight = 2;
        Assert.Equal("b", reg.Pick("spread")!.Cfg.Name);
    }

    [Fact]
    public void Pick_Auto_PrefersLocalOverCloudWhenAllowed()
    {
        // Utility penalizes cloud by 6 + privacy; a local 4-quality backend
        // should beat a 5-quality cloud one under 'auto'.
        var reg = new FleetRegistry([Gpu("local", "big", quality: 4), Cloud("cloud1", "gpt", cost: 0.1)], allowCloud: true);
        Assert.Equal("local", reg.Pick("auto")!.Cfg.Name);
    }

    [Fact]
    public void Pick_NoPool_ReturnsNull()
    {
        var reg = new FleetRegistry([]);
        Assert.Null(reg.Pick());
    }

    [Fact]
    public void Rank_ChosenFirst()
    {
        var reg = new FleetRegistry([Gpu("a", "m", quality: 3), Gpu("b", "m", quality: 5)]);
        var rank = reg.Rank("quality");
        Assert.Equal("b", rank[0].Cfg.Name);
        Assert.Equal(2, rank.Count);
    }

    [Fact]
    public async Task CheckAsync_HealthyOn200()
    {
        var handler = new StubHandler(HttpStatusCode.OK);
        using var http = new HttpClient(handler);
        var reg = new FleetRegistry([Gpu("local", "big")]);
        await reg.CheckAllAsync(http);
        Assert.True(reg.Get("local")!.Healthy);
        Assert.Equal("", reg.Get("local")!.LastError);
    }

    [Fact]
    public async Task CheckAsync_UnhealthyOn5xx()
    {
        var handler = new StubHandler(HttpStatusCode.InternalServerError);
        using var http = new HttpClient(handler);
        var reg = new FleetRegistry([Gpu("local", "big")]);
        await reg.CheckAllAsync(http);
        Assert.False(reg.Get("local")!.Healthy);
        Assert.Contains("500", reg.Get("local")!.LastError);
    }

    [Fact]
    public async Task CheckAsync_UnreachableMarksUnhealthy()
    {
        var handler = new StubHandler(null, throwOnSend: true);
        using var http = new HttpClient(handler);
        var reg = new FleetRegistry([Gpu("local", "big")]);
        await reg.CheckAllAsync(http);
        Assert.False(reg.Get("local")!.Healthy);
        Assert.NotEmpty(reg.Get("local")!.LastError);
    }

    private sealed class StubHandler(HttpStatusCode? status, bool throwOnSend = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (throwOnSend) throw new HttpRequestException("connection refused");
            return Task.FromResult(new HttpResponseMessage(status ?? HttpStatusCode.OK));
        }
    }
}
