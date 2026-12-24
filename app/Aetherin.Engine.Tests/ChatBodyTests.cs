using System.Text.Json;
using Aetherin.Engine;
using Xunit;

namespace Aetherin.Engine.Tests;

/// <summary>
/// The native chat surface sends a full message history; the body shape
/// must stay valid JSON with the right model, stream flag, and ordered
/// messages — and a quote in user text must not break out of the string.
/// </summary>
public sealed class ChatBodyTests
{
    [Fact]
    public void BuildChatBody_HistoryInOrder()
    {
        var body = LlamaManager.BuildChatBody("big.gguf",
            [("user", "hello"), ("assistant", "hi there"), ("user", "again")]);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("big.gguf", doc.RootElement.GetProperty("model").GetString());
        Assert.True(doc.RootElement.GetProperty("stream").GetBoolean());
        var messages = doc.RootElement.GetProperty("messages");
        Assert.Equal(3, messages.GetArrayLength());
        Assert.Equal("user", messages[0].GetProperty("role").GetString());
        Assert.Equal("assistant", messages[1].GetProperty("role").GetString());
        Assert.Equal("again", messages[2].GetProperty("content").GetString());
    }

    [Fact]
    public void BuildChatBody_EscapesQuotesAndNewlines()
    {
        var body = LlamaManager.BuildChatBody("m\"odel",
            [("user", "say \"hi\"\nnow")]);
        using var doc = JsonDocument.Parse(body); // throws if escaping is wrong
        Assert.Equal("m\"odel", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal("say \"hi\"\nnow",
            doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString());
    }
}
