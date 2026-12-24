using Aetherin.Engine;
using Xunit;

namespace Aetherin.Engine.Tests;

/// <summary>
/// Golden tests for <see cref="Router"/>: cases mirror the prototype's
/// routeHeuristic / routeFor behaviour (prototype/index.html:1043-1099),
/// so a regression here means the native app and the web shell diverge.
/// </summary>
public class RouterTests
{
    private static readonly Router.Candidate Big =
        new("Jackrong/Qwopus3.5-9B-Coder-GGUF:Q4_K_M", "Qwopus3.5 9B Coder", Router.Role.Big, true);

    private static readonly Router.Candidate RouterModel =
        new("LFM2.5-1.2B-Instruct-Q4_K_M", "LFM2.5 1.2B", Router.Role.Router, true);

    private static readonly Router.Candidate[] Both = [Big, RouterModel];

    private static readonly Router.Settings Default = new();

    [Theory]
    [InlineData("write a python function to parse JSON")]
    [InlineData("debug this rust code")]
    [InlineData("how do I fix the regex?")]
    [InlineData("implement the API endpoint")]
    public async Task ForcedKeyword_Code_GoesToBig(string prompt)
    {
        var d = await Router.RouteAsync(prompt, Both, Default);
        Assert.Equal(Big.Id, d.ModelId);
        Assert.Equal("forced keyword: code", d.Note);
    }

    [Theory]
    [InlineData("hi")]
    [InlineData("hello there")]
    [InlineData("hey, who are you?")]
    [InlineData("what can you do?")]
    public async Task ForcedKeyword_Greeting_GoesToRouter(string prompt)
    {
        var d = await Router.RouteAsync(prompt, Both, Default);
        Assert.Equal(RouterModel.Id, d.ModelId);
        Assert.Equal("forced keyword: greeting", d.Note);
    }

    [Fact]
    public async Task ForcedKeywordsOff_ClassifierOff_Heuristic()
    {
        // "script" matches the code heuristic when forced keywords are off.
        var d = await Router.RouteAsync("write a script", Both, new Router.Settings(Classifier: false, ForcedKeywords: false));
        Assert.Equal(Big.Id, d.ModelId);
        Assert.Equal("code keyword matched", d.Note);
    }

    [Fact]
    public async Task Heuristic_Unknown_GoesToBig()
    {
        var d = await Router.RouteAsync("what is the weather like?", Both, new Router.Settings(Classifier: false, ForcedKeywords: false));
        Assert.Equal(Big.Id, d.ModelId);
        Assert.Equal("router confidence 0.87", d.Note);
    }

    [Fact]
    public async Task Heuristic_NoModels_ReturnsEmptyModel()
    {
        var d = await Router.RouteAsync("hello", [], new Router.Settings(Classifier: false, ForcedKeywords: false));
        Assert.Equal("", d.ModelId);
    }

    [Fact]
    public async Task Classifier_Code_Label_GoesToBig()
    {
        var d = await Router.RouteAsync("explain quicksort", Both, Default, _ => Task.FromResult<string?>("CODE"));
        Assert.Equal(Big.Id, d.ModelId);
        Assert.Equal("llm-classifier", d.Via);
        Assert.Equal("classifier: CODE", d.Note);
    }

    [Fact]
    public async Task Classifier_Chat_Label_GoesToRouter()
    {
        var d = await Router.RouteAsync("good morning", Both, Default, _ => Task.FromResult<string?>("CHAT"));
        Assert.Equal(RouterModel.Id, d.ModelId);
        Assert.Equal("classifier: CHAT", d.Note);
    }

    [Fact]
    public async Task Classifier_General_Label_GoesToBig()
    {
        var d = await Router.RouteAsync("tell me a story", Both, Default, _ => Task.FromResult<string?>("GENERAL"));
        Assert.Equal(Big.Id, d.ModelId);
        Assert.Equal("classifier: GENERAL", d.Note);
    }

    [Fact]
    public async Task Classifier_Null_FallsBackToHeuristic()
    {
        var d = await Router.RouteAsync("hello", Both, Default, _ => Task.FromResult<string?>(null));
        Assert.Equal(RouterModel.Id, d.ModelId);
        Assert.Equal("llm-router+keyword", d.Via);
    }

    [Fact]
    public async Task Classifier_UnrecognizedLabel_FallsBackToHeuristic()
    {
        var d = await Router.RouteAsync("hello", Both, Default, _ => Task.FromResult<string?>("MAYBE"));
        Assert.Equal(RouterModel.Id, d.ModelId);
    }

    [Fact]
    public async Task ForcedKeywordsWinOverClassifier()
    {
        // Code keyword must never reach the router, even when the classifier
        // would say CHAT.
        var called = false;
        var d = await Router.RouteAsync("write a python function", Both, Default,
            _ => { called = true; return Task.FromResult<string?>("CHAT"); });
        Assert.False(called);
        Assert.Equal(Big.Id, d.ModelId);
    }

    [Fact]
    public void MatchesKeyword_RespectsWordBoundaries()
    {
        Assert.True(Router.MatchesKeyword("fix the bug", "fix"));
        Assert.False(Router.MatchesKeyword("prefix the bug", "fix")); // "fix" inside "prefix"
        Assert.False(Router.MatchesKeyword("fixed it", "fix")); // "fixed" is a different word
        Assert.True(Router.MatchesKeyword("FIX IT", "fix")); // case-insensitive
        Assert.True(Router.MatchesKeyword("who are you", "who are you"));
    }

    [Fact]
    public void BuildClassifierBody_MatchesPrototypeShape()
    {
        var body = Router.BuildClassifierBody("router-id", "hello");
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("router-id", root.GetProperty("model").GetString());
        Assert.Equal(0, root.GetProperty("temperature").GetDouble());
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal("hello", messages[1].GetProperty("content").GetString());
    }

    [Fact]
    public void ParseClassifierLabel_ExtractsContent()
    {
        const string body = """{"choices":[{"message":{"content":"CODE"}}]}""";
        Assert.Equal("CODE", Router.ParseClassifierLabel(body));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"other":1}""")]
    public void ParseClassifierLabel_BadBody_ReturnsNull(string body)
    {
        Assert.Null(Router.ParseClassifierLabel(body));
    }
}
