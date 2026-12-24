using Aetherin.Views;
using Xunit;

namespace Aetherin.Tests;

/// <summary>fleet.toml parser used by <see cref="FleetService"/>.</summary>
public class FleetConfigTests
{
    [Fact]
    public void Parse_BackendTable()
    {
        const string toml = """
            [general]
            allow_cloud = false
            default_policy = "auto"

            [[backend]]
            name = "lan-peer"
            kind = "openai"
            url = "http://192.168.1.10:8903"
            model = "qwen2.5-9b"
            quality = 4
            watts = 30
            tags = ["lan", "remote"]
            """;
        var backends = FleetConfig.Parse(toml);
        var cfg = Assert.Single(backends);
        Assert.Equal("lan-peer", cfg.Name);
        Assert.Equal("http://192.168.1.10:8903", cfg.Url);
        Assert.Equal(4, cfg.Quality);
        Assert.Equal(30.0, cfg.Watts);
        Assert.Equal(new[] { "lan", "remote" }, cfg.Tags);
        Assert.False(cfg.IsCloud);
    }

    [Fact]
    public void Parse_CloudBackend()
    {
        const string toml = """
            [[backend]]
            name = "openrouter"
            kind = "cloud"
            url = "https://openrouter.ai/api/v1"
            api_key_env = "OPENROUTER_API_KEY"
            tags = ["cloud"]
            """;
        var cfg = Assert.Single(FleetConfig.Parse(toml));
        Assert.True(cfg.IsCloud);
        Assert.Equal("OPENROUTER_API_KEY", cfg.ApiKeyEnv);
    }

    [Fact]
    public void Parse_EmptyAndMalformed()
    {
        Assert.Empty(FleetConfig.Parse(""));
        Assert.Empty(FleetConfig.Parse("garbage line without equals"));
        Assert.Empty(FleetConfig.Parse("[[backend]]\nurl = \"http://x\""));
    }

    [Fact]
    public void Parse_MultipleBackends()
    {
        const string toml = """
            [[backend]]
            name = "a"
            [[backend]]
            name = "b"
            kind = "llamacpp"
            """;
        Assert.Equal(2, FleetConfig.Parse(toml).Count);
    }

    [Fact]
    public void IsRouterModel_RecognizesRouterClass()
    {
        Assert.True(FleetService.IsRouterModel("LFM2.5-1.2B-Instruct-Q4_K_M"));
        Assert.True(FleetService.IsRouterModel("qwen2.5-1.2b-instruct"));
        Assert.False(FleetService.IsRouterModel("Qwopus3.5-9B-coder-Exp-Q5_K_M"));
    }
}
