using System.Text.Json;
using System.Text.Json.Serialization;
using Aetherin.Common;

namespace Aetherin.Views;

/// <summary>
/// One native-chat message. <see cref="Provenance"/> is set on assistant
/// turns from the routing decision (backend · model · policy · via · why)
/// so every answer shows where it came from (PLAN.md definition of done #2).
/// </summary>
public sealed record ChatMessage(string Role, string Content, string Provenance = "");

/// <summary>
/// One conversation thread. Title is derived from the first user message.
/// Immutable-ish: <see cref="WithMessage"/> returns a new instance, matching
/// the <c>DeviceProfile</c> append-only style used by Profiles.
/// </summary>
public sealed record ChatThread(
    string Id,
    DateTimeOffset Created,
    DateTimeOffset Updated,
    IReadOnlyList<ChatMessage> Messages)
{
    public string Title =>
        Messages.FirstOrDefault(m => m.Role == "user")?.Content.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "New chat";

    public ChatThread WithMessage(ChatMessage message) =>
        this with
        {
            Updated = DateTimeOffset.UtcNow,
            Messages = [.. Messages, message],
        };

    public ChatThread WithMessages(IReadOnlyList<ChatMessage> messages) =>
        this with { Updated = DateTimeOffset.UtcNow, Messages = messages };
}

/// <summary>
/// JSON persistence for native-chat threads under
/// <c>%LOCALAPPDATA%\Aetherin\chat\threads.json</c>. Pure file I/O (no
/// WinUI), so the store is unit-testable; the window only binds.
/// History cap mirrors the prototype (40 messages per thread, 20 threads).
/// </summary>
public static class ChatHistory
{
    public const int MaxMessagesPerThread = 40;
    public const int MaxThreads = 20;

    public static string Path { get; internal set; } =
        System.IO.Path.Combine(AppData.Root, "chat", "threads.json");

    /// <summary>Load all threads, newest first. Empty (never throws) on any
    /// missing/corrupt file — chat history is a nicety, not a gate.</summary>
    public static IReadOnlyList<ChatThread> Load()
    {
        try
        {
            if (!File.Exists(Path)) return [];
            var doc = JsonDocument.Parse(File.ReadAllText(Path));
            var threads = new List<ChatThread>();
            if (doc.RootElement.TryGetProperty("threads", out var arr))
            {
                foreach (var el in arr.EnumerateArray())
                {
                    var messages = new List<ChatMessage>();
                    if (el.TryGetProperty("messages", out var msgs))
                    {
                        foreach (var m in msgs.EnumerateArray())
                        {
                            messages.Add(new ChatMessage(
                                m.GetProperty("role").GetString() ?? "user",
                                m.GetProperty("content").GetString() ?? "",
                                m.TryGetProperty("provenance", out var p) && p.ValueKind == JsonValueKind.String
                                    ? p.GetString() ?? "" : ""));
                        }
                    }
                    threads.Add(new ChatThread(
                        el.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N"),
                        el.GetProperty("created").GetDateTimeOffset(),
                        el.GetProperty("updated").GetDateTimeOffset(),
                        messages));
                }
            }
            return threads.OrderByDescending(t => t.Updated).ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Append a message (capping at <see cref="MaxMessagesPerThread"/>)
    /// and persist. Returns the updated thread.</summary>
    public static ChatThread Append(ChatThread thread, ChatMessage message)
    {
        var updated = thread.WithMessage(message);
        if (updated.Messages.Count > MaxMessagesPerThread)
            updated = updated.WithMessages(updated.Messages.Skip(updated.Messages.Count - MaxMessagesPerThread).ToList());
        Save(updated, Load().Where(t => t.Id != updated.Id).ToList());
        return updated;
    }

    public static ChatThread NewThread()
    {
        var thread = new ChatThread(
            Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, []);
        Save(thread, Load());
        return thread;
    }

    public static void Delete(string id)
    {
        var remaining = Load().Where(t => t.Id != id).ToList();
        SaveAll(remaining);
    }

    private static void Save(ChatThread updated, IEnumerable<ChatThread> others) =>
        SaveAll([updated, .. others]);

    private static void SaveAll(IEnumerable<ChatThread> threads)
    {
        try
        {
            var capped = threads.OrderByDescending(t => t.Updated).Take(MaxThreads).ToList();
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, JsonSerializer.Serialize(
                new ChatFileDto(capped.Select(t => new ChatThreadDto(
                    t.Id, t.Created, t.Updated,
                    t.Messages.Select(m => new ChatMessageDto(m.Role, m.Content, m.Provenance)).ToList())).ToList()),
                ChatHistoryJsonContext.Default.ChatFileDto));
        }
        catch
        {
            // History is best-effort; a failed write must never break chat.
        }
    }

    internal sealed record ChatFileDto(
        [property: JsonPropertyName("threads")] IReadOnlyList<ChatThreadDto> Threads);

    internal sealed record ChatThreadDto(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("created")] DateTimeOffset Created,
        [property: JsonPropertyName("updated")] DateTimeOffset Updated,
        [property: JsonPropertyName("messages")] IReadOnlyList<ChatMessageDto> Messages);

    internal sealed record ChatMessageDto(
        [property: JsonPropertyName("role")] string Role,
        [property: JsonPropertyName("content")] string Content,
        [property: JsonPropertyName("provenance")] string Provenance);
}

/// <summary>Source-generated JSON metadata for <see cref="ChatHistory"/>.</summary>
[JsonSerializable(typeof(ChatHistory.ChatFileDto))]
[JsonSerializable(typeof(ChatHistory.ChatThreadDto))]
[JsonSerializable(typeof(ChatHistory.ChatMessageDto))]
internal partial class ChatHistoryJsonContext : JsonSerializerContext
{
}
