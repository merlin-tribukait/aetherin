using System.Text.Json;
using Aetherin.Common;
using Aetherin.Views;
using Xunit;

namespace Aetherin.Tests;

/// <summary>
/// Save → Load round-trip for <see cref="ChatHistory"/>. The store writes
/// JSON with lowercase property names (<c>id</c>, <c>messages</c>, …) and
/// <c>Load</c> reads exactly those — a PascalCase regression here silently
/// drops every thread, so this pins the contract both directions.
/// </summary>
public class ChatHistoryTests : IDisposable
{
    private readonly string _originalPath;
    private readonly string _tempDir;

    public ChatHistoryTests()
    {
        // Isolate to a per-instance temp file: xunit runs test classes in
        // parallel, and the real %LOCALAPPDATA% file must never be touched.
        _originalPath = ChatHistory.Path;
        _tempDir = Path.Combine(Path.GetTempPath(), "aetherin-chat-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        ChatHistory.Path = Path.Combine(_tempDir, "threads.json");
    }

    public void Dispose()
    {
        ChatHistory.Path = _originalPath;
        Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void SaveLoad_RoundTrip_PreservesThreadsMessagesAndProvenance()
    {
        var thread = ChatHistory.NewThread();
        thread = ChatHistory.Append(thread, new ChatMessage("user", "write a python function"));
        thread = ChatHistory.Append(thread, new ChatMessage("assistant", "Here is a function.", "local · big · auto"));

        var loaded = ChatHistory.Load();
        var restored = Assert.Single(loaded);
        Assert.Equal(thread.Id, restored.Id);
        Assert.Equal(2, restored.Messages.Count);
        Assert.Equal("write a python function", restored.Messages[0].Content);
        Assert.Equal("Here is a function.", restored.Messages[1].Content);
        Assert.Equal("local · big · auto", restored.Messages[1].Provenance);
    }

    [Fact]
    public void Save_WritesLowercasePropertyNames()
    {
        var thread = ChatHistory.NewThread();
        ChatHistory.Append(thread, new ChatMessage("user", "hello"));

        using var doc = JsonDocument.Parse(File.ReadAllText(ChatHistory.Path));
        Assert.True(doc.RootElement.TryGetProperty("threads", out _));
        var first = doc.RootElement.GetProperty("threads")[0];
        Assert.True(first.TryGetProperty("id", out _));
        Assert.True(first.TryGetProperty("messages", out _));
        Assert.False(first.TryGetProperty("Messages", out _), "PascalCase leaked into the file");
    }

    [Fact]
    public void Append_CapsAtMaxMessagesPerThread()
    {
        var thread = ChatHistory.NewThread();
        for (var i = 0; i < ChatHistory.MaxMessagesPerThread + 5; i++)
            thread = ChatHistory.Append(thread, new ChatMessage("user", $"msg {i}"));
        var restored = Assert.Single(ChatHistory.Load());
        Assert.Equal(ChatHistory.MaxMessagesPerThread, restored.Messages.Count);
        Assert.Equal($"msg 5", restored.Messages[0].Content);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmpty()
    {
        Assert.Empty(ChatHistory.Load());
    }
}
