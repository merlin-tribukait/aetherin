using System.Text.Json;
using Aetherin.Engine;
using Xunit;

namespace Aetherin.Engine.Tests;

/// <summary>
/// Golden tests for <see cref="CloudCatalog"/>: mirror the Python
/// <c>cloud_providers</c> / <c>_proxy_cloud</c> behaviour in
/// <c>prototype/backend/serve.py</c>.
/// </summary>
public class CloudCatalogTests
{
    private const string CatalogJson = """
        {
          "openai": {"name": "OpenAI", "api": "https://api.openai.com/v1",
            "env": ["OPENAI_API_KEY"],
            "models": {
              "gpt-5": {"name": "GPT-5", "limit": {"context": 400000}, "cost": {"input": 1.25}},
              "gpt-5-mini": {"name": "GPT-5 Mini", "limit": {"context": 400000}}
            }},
          "mistral": {"name": "Mistral", "models": {"mistral-large": {"name": "Mistral Large"}}},
          "anthropic": {"name": "Anthropic", "models": {"claude-opus": {"name": "Opus"}}},
          "badapi": {"name": "Bad", "api": "ftp://nope", "models": {}}
        }
        """;

    [Fact]
    public void ParseProviders_KeepsExplicitApiAndFallbacks()
    {
        var providers = CloudCatalog.ParseProviders(CatalogJson);
        Assert.Equal(["mistral", "openai"], providers.Select(p => p.Id).OrderBy(x => x).ToArray());
        var openai = providers.Single(p => p.Id == "openai");
        Assert.Equal("https://api.openai.com/v1", openai.Api);
        Assert.Equal("OPENAI_API_KEY", openai.Env);
        Assert.Equal(2, openai.ModelCount);
        var gpt5 = openai.Models.Single(m => m.Id == "gpt-5");
        Assert.Equal(400000, gpt5.Context);
        Assert.NotNull(gpt5.Cost);
        var mistral = providers.Single(p => p.Id == "mistral");
        Assert.Equal("https://api.mistral.ai/v1", mistral.Api); // fallback, no explicit api
    }

    [Fact]
    public void ParseProviders_SkipsSdkOnlyAndBadApi()
    {
        var providers = CloudCatalog.ParseProviders(CatalogJson);
        Assert.DoesNotContain(providers, p => p.Id == "anthropic");
        Assert.DoesNotContain(providers, p => p.Id == "badapi");
    }

    [Fact]
    public void ParseProviders_EmptyPayload_ReturnsEmpty()
    {
        Assert.Empty(CloudCatalog.ParseProviders("{}"));
        Assert.Empty(CloudCatalog.ParseProviders("[]"));
    }

    [Fact]
    public void ChatUrl_StripsTrailingSlash()
    {
        Assert.Equal("https://api.openai.com/v1/chat/completions", CloudCatalog.ChatUrl("https://api.openai.com/v1/"));
        Assert.Equal("https://api.openai.com/v1/chat/completions", CloudCatalog.ChatUrl("https://api.openai.com/v1"));
    }

    [Fact]
    public void ForceModel_ReplacesClientSuppliedModel()
    {
        var forced = CloudCatalog.ForceModel("""{"model":"evil","messages":[]}""", "gpt-5");
        using var doc = JsonDocument.Parse(forced!);
        Assert.Equal("gpt-5", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(JsonValueKind.Array, doc.RootElement.GetProperty("messages").ValueKind);
    }

    [Fact]
    public void ForceModel_AddsModelWhenMissing()
    {
        var forced = CloudCatalog.ForceModel("""{"messages":[]}""", "gpt-5");
        using var doc = JsonDocument.Parse(forced!);
        Assert.Equal("gpt-5", doc.RootElement.GetProperty("model").GetString());
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[]")]
    public void ForceModel_BadBody_ReturnsNull(string body)
    {
        Assert.Null(CloudCatalog.ForceModel(body, "gpt-5"));
    }

    [Fact]
    public async Task StreamChatAsync_MissingKey_Throws401()
    {
        using var http = new HttpClient();
        var provider = new CloudCatalog.CloudProvider("openai", "OpenAI", "https://api.openai.com/v1", null, 0, []);
        var ex = await Assert.ThrowsAsync<CloudProxyException>(() =>
            CloudCatalog.StreamChatAsync(http, provider, "gpt-5", """{"messages":[]}""",
                _ => null, _ => Task.CompletedTask));
        Assert.Equal(401, ex.Status);
    }

    [Fact]
    public async Task StreamChatAsync_StreamsSseChunks()
    {
        var handler = new StubHandler("data: {\"choices\":[{\"delta\":{\"content\":\"hi\"}}]}\n\n");
        using var http = new HttpClient(handler);
        var provider = new CloudCatalog.CloudProvider("openai", "OpenAI", "https://api.openai.com/v1", null, 0, []);
        var chunks = new List<string>();
        var status = await CloudCatalog.StreamChatAsync(http, provider, "gpt-5", """{"messages":[]}""",
            _ => "sk-test", line => { chunks.Add(line); return Task.CompletedTask; });
        Assert.Equal(200, status);
        Assert.Contains(chunks, c => c.Contains("hi"));
        Assert.Equal("sk-test", handler.LastAuthorization);
        using var sent = JsonDocument.Parse(handler.LastBody!);
        Assert.Equal("gpt-5", sent.RootElement.GetProperty("model").GetString());
    }

    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        public string? LastAuthorization { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastAuthorization = request.Headers.Authorization?.Parameter;
            LastBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }
}
