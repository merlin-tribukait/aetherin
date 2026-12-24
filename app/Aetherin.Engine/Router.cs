using System.Text.Json;

namespace Aetherin.Engine;

/// <summary>
/// Pure routing logic: decide which model handles a prompt. Ported from the
/// prototype's <c>routeFor</c> / <c>routeHeuristic</c> / <c>classifyRoute</c>
/// (<c>prototype/index.html</c>) so the native app and the web shell share one
/// definition. No I/O here — the LLM classifier call is injected as a
/// delegate, keeping this class unit-testable and the golden tests comparable
/// against the Python/JS originals.
/// </summary>
public static class Router
{
    /// <summary>Roles used by the prototype's role-based model picking.</summary>
    public enum Role { Big, Router }

    /// <summary>A model candidate: server id plus its routing role.</summary>
    public sealed record Candidate(string Id, string Name, Role Role, bool IsLoaded);

    /// <summary>Routing decision: which model, why, and via which path.</summary>
    public sealed record Decision(
        string ModelId,
        string Display,
        string Via,
        string Note);

    /// <summary>Settings controlling routing behaviour (mirrors prototype defaults).</summary>
    public sealed record Settings(
        bool Classifier = true,
        bool ForcedKeywords = true);

    /// <summary>Word-boundary keyword match, case-insensitive. Mirrors the JS
    /// <c>/\b(code|python|...)\b/</c> checks on the lowercased prompt.</summary>
    public static bool MatchesKeyword(string text, params string[] keywords)
    {
        var t = text.ToLowerInvariant();
        foreach (var kw in keywords)
        {
            // Word-boundary check: not preceded/followed by a word char.
            var from = 0;
            while (from < t.Length)
            {
                var idx = t.IndexOf(kw, from, StringComparison.Ordinal);
                if (idx < 0) break;
                var beforeOk = idx == 0 || !char.IsLetterOrDigit(t[idx - 1]);
                var end = idx + kw.Length;
                var afterOk = end >= t.Length || !char.IsLetterOrDigit(t[end]);
                if (beforeOk && afterOk) return true;
                from = idx + 1;
            }
        }
        return false;
    }

    private static readonly string[] CodeKeywords =
        ["code", "python", "javascript", "function", "bug", "fix", "refactor", "regex", "api", "rust", "script", "implement"];

    private static readonly string[] ChatKeywords =
        ["hi", "hello", "hey", "who are you", "what can you do"];

    private static Candidate? Big(IReadOnlyList<Candidate> models)
        => models.FirstOrDefault(m => m.Role == Role.Big) ?? models.FirstOrDefault();

    private static Candidate? RouterModel(IReadOnlyList<Candidate> models, bool loadedOnly = false)
        => models.FirstOrDefault(m => m.Role == Role.Router && (!loadedOnly || m.IsLoaded));

    /// <summary>Heuristic fallback: code keywords → big, greeting → router,
    /// everything else → big. Used when the LLM classifier is off or fails.</summary>
    public static Decision Heuristic(string text, IReadOnlyList<Candidate> models)
    {
        var code = MatchesKeyword(text, CodeKeywords);
        var chat = MatchesKeyword(text, ChatKeywords);
        var big = Big(models);
        var router = RouterModel(models);
        var pick = code ? big : chat ? (router ?? big) : big;
        return pick is null
            ? new Decision("", "big · BIG", "llm-router+keyword", "no models available")
            : new Decision(pick.Id, $"{pick.Name} · {pick.Role.ToString().ToUpperInvariant()}",
                "llm-router+keyword",
                code ? "code keyword matched" : chat ? "short conversational turn" : "router confidence 0.87");
    }

    /// <summary>Full route decision. <paramref name="classifier"/> is the LLM
    /// call: given the prompt it returns the classifier label (CODE/CHAT/GENERAL)
    /// or null on any failure — the caller (LlamaManager) owns the HTTP.</summary>
    public static async Task<Decision> RouteAsync(
        string text,
        IReadOnlyList<Candidate> models,
        Settings settings,
        Func<string, Task<string?>>? classifier = null)
    {
        if (settings.ForcedKeywords)
        {
            if (MatchesKeyword(text, CodeKeywords))
            {
                var big = Big(models);
                if (big is not null)
                    return new Decision(big.Id, $"{big.Name} · BIG", "llm-router+keyword", "forced keyword: code");
            }
            if (MatchesKeyword(text, ChatKeywords))
            {
                var pick = RouterModel(models, loadedOnly: true) ?? RouterModel(models) ?? Big(models);
                if (pick is not null)
                    return new Decision(pick.Id, $"{pick.Name} · {pick.Role.ToString().ToUpperInvariant()}",
                        "llm-router+keyword", "forced keyword: greeting");
            }
        }

        if (settings.Classifier && classifier is not null)
        {
            var label = await classifier(text);
            if (!string.IsNullOrWhiteSpace(label))
            {
                var big = Big(models);
                if (label.Trim().StartsWith("CODE", StringComparison.OrdinalIgnoreCase))
                    return big is not null
                        ? new Decision(big.Id, $"{big.Name} · BIG", "llm-classifier", "classifier: CODE")
                        : Heuristic(text, models);
                if (label.Trim().StartsWith("CHAT", StringComparison.OrdinalIgnoreCase))
                {
                    var router = RouterModel(models, loadedOnly: true) ?? RouterModel(models) ?? big;
                    return router is not null
                        ? new Decision(router.Id, $"{router.Name} · {router.Role.ToString().ToUpperInvariant()}",
                            "llm-classifier", "classifier: CHAT")
                        : Heuristic(text, models);
                }
                if (label.Trim().StartsWith("GENERAL", StringComparison.OrdinalIgnoreCase))
                    return big is not null
                        ? new Decision(big.Id, $"{big.Name} · BIG", "llm-classifier", "classifier: GENERAL")
                        : Heuristic(text, models);
                // Unrecognized label: fall through to heuristic.
            }
            return Heuristic(text, models);
        }

        return Heuristic(text, models);
    }

    /// <summary>System prompt for the LLM classifier. Exact copy of the
    /// prototype's, so golden behaviour matches.</summary>
    public const string ClassifierSystemPrompt =
        "You are a routing classifier. Reply with exactly one word: CODE, CHAT, or GENERAL. " +
        "CODE = programming, debugging, APIs, scripts. CHAT = greetings, identity, small talk. " +
        "GENERAL = everything else.";

    /// <summary>Build the OpenAI-compatible request body for the classifier
    /// call (temperature 0, system + user messages).</summary>
    public static string BuildClassifierBody(string routerModelId, string prompt)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("{\"model\":").Append(JsonSerializer.Serialize(routerModelId))
          .Append(",\"temperature\":0,\"messages\":[")
          .Append("{\"role\":\"system\",\"content\":").Append(JsonSerializer.Serialize(ClassifierSystemPrompt)).Append("},")
          .Append("{\"role\":\"user\",\"content\":").Append(JsonSerializer.Serialize(prompt)).Append("}]}");
        return sb.ToString();
    }

    /// <summary>Extract the classifier label from a chat-completion response
    /// body. Returns null on any parse failure (caller falls back to heuristic).</summary>
    public static string? ParseClassifierLabel(string responseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            var choices = doc.RootElement.GetProperty("choices");
            if (choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return null;
            var content = choices[0]
                .GetProperty("message").GetProperty("content").GetString();
            return string.IsNullOrWhiteSpace(content) ? null : content.Trim();
        }
        catch (JsonException)
        {
            return null;
        }
        catch (KeyNotFoundException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}
