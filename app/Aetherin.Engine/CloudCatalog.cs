using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Aetherin.Engine;

/// <summary>
/// Cloud (models.dev) provider catalog + OpenAI-compatible chat proxy.
/// Ported from <c>prototype/backend/serve.py</c> (<c>cloud_providers</c> /
/// <c>_proxy_cloud</c>) so the native app speaks the same contract as the
/// web shell: providers are only usable when their models.dev entry carries
/// an explicit <c>api</c> base URL (plus the three verified OpenAI-compatible
/// fallbacks), keys live DPAPI-protected in settings, never in the browser,
/// and <c>allowCloud</c> gates every chat request server-side.
/// </summary>
public static class CloudCatalog
{
    public const string ModelsDevUrl = "https://models.dev/api.json";

    /// <summary>Providers whose models.dev entry has no explicit <c>api</c>
    /// but serve the OpenAI-compatible chat endpoint at the canonical host.
    /// Small and explicit — do not guess SDK-only providers.</summary>
    public static readonly IReadOnlyDictionary<string, string> OpenAiCompatFallback =
        new Dictionary<string, string>
        {
            ["mistral"] = "https://api.mistral.ai/v1",
            ["deepseek"] = "https://api.deepseek.com/v1",
            ["openrouter"] = "https://openrouter.ai/api/v1",
        };

    /// <summary>One cloud model from the catalog.</summary>
    public sealed record CloudModel(string Id, string Name, long? Context, JsonElement? Cost);

    /// <summary>One OpenAI-compatible provider with its (capped) model list.</summary>
    public sealed record CloudProvider(
        string Id, string Name, string Api, string? Env,
        int ModelCount, IReadOnlyList<CloudModel> Models);

    /// <summary>Build the usable-provider list from a models.dev payload.
    /// Pure: mirrors the Python <c>cloud_providers()</c> filter exactly
    /// (explicit <c>api</c> required, else fallback, else skip; models
    /// capped at 200, sorted by provider id).</summary>
    public static IReadOnlyList<CloudProvider> ParseProviders(string modelsDevJson)
    {
        using var doc = JsonDocument.Parse(modelsDevJson);
        var root = doc.RootElement;
        var providers = new List<CloudProvider>();
        if (root.ValueKind != JsonValueKind.Object) return providers;

        foreach (var prop in root.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            var p = prop.Value;
            var api = p.TryGetProperty("api", out var apiEl) && apiEl.ValueKind == JsonValueKind.String
                ? apiEl.GetString() : null;
            if (string.IsNullOrEmpty(api) || !api.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                if (!OpenAiCompatFallback.TryGetValue(prop.Name, out api))
                    continue; // SDK-only providers (Anthropic, Google, ...) need adapters
            }
            var modelsEl = p.TryGetProperty("models", out var m) && m.ValueKind == JsonValueKind.Object ? m : default;
            var models = new List<CloudModel>();
            if (modelsEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in modelsEl.EnumerateObject().Take(200))
                {
                    var mv = entry.Value;
                    var name = mv.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() : entry.Name;
                    long? context = null;
                    if (mv.TryGetProperty("limit", out var limit) && limit.ValueKind == JsonValueKind.Object
                        && limit.TryGetProperty("context", out var ctx) && ctx.ValueKind == JsonValueKind.Number)
                        context = ctx.GetInt64();
                    JsonElement? cost = mv.TryGetProperty("cost", out var c) ? c.Clone() : null;
                    models.Add(new CloudModel(entry.Name, name ?? entry.Name, context, cost));
                }
            }
            var env = p.TryGetProperty("env", out var envEl) && envEl.ValueKind == JsonValueKind.Array
                && envEl.GetArrayLength() > 0 && envEl[0].ValueKind == JsonValueKind.String
                ? envEl[0].GetString() : null;
            var name2 = p.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                ? nameEl.GetString() : prop.Name;
            providers.Add(new CloudProvider(
                prop.Name, name2 ?? prop.Name, api, env,
                modelsEl.ValueKind == JsonValueKind.Object ? modelsEl.GetPropertyCount() : 0,
                models));
        }
        return providers;
    }

    /// <summary>Chat-completion URL for a provider base URL.</summary>
    public static string ChatUrl(string apiBase)
        => apiBase.TrimEnd('/') + "/chat/completions";

    /// <summary>Force the request body to use <paramref name="model"/> —
    /// never trust a client-supplied model for a keyed provider. Returns
    /// the rewritten body, or null when the input is not valid JSON.</summary>
    public static string? ForceModel(string requestBody, string model)
    {
        try
        {
            using var doc = JsonDocument.Parse(requestBody);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.NameEquals("model")) continue;
                    prop.WriteTo(writer);
                }
                writer.WriteString("model", model);
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Fetch the models.dev catalog (cached 24 h by the caller).
    /// Uses a browser-like User-Agent: models.dev rejects urllib's default
    /// with 403. Callers fall back to their cache on failure.</summary>
    public static async Task<string> FetchAsync(HttpClient http, CancellationToken cancel = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, ModelsDevUrl);
        req.Headers.UserAgent.ParseAdd("Aetherin/1.0");
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseContentRead, cancel);
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(cancel);
    }

    /// <summary>Stream a chat request to a cloud provider, forwarding SSE
    /// chunks verbatim. <paramref name="getKey"/> resolves the DPAPI-backed
    /// provider key; null key → <see cref="CloudProxyException"/> 401.
    /// Returns the upstream status code. The caller streams
    /// <paramref name="onChunk"/> to the UI; response headers are consumed
    /// by the upstream call, not re-emitted.</summary>
    public static async Task<int> StreamChatAsync(
        HttpClient http,
        CloudProvider provider,
        string model,
        string requestBody,
        Func<string, string?> getKey,
        Func<string, Task> onChunk,
        CancellationToken cancel = default)
    {
        var key = getKey(provider.Id);
        if (string.IsNullOrEmpty(key))
            throw new CloudProxyException(401, $"no API key for provider {provider.Id} — add one in Settings");
        var forced = ForceModel(requestBody, model)
            ?? throw new CloudProxyException(400, "invalid JSON body");
        using var req = new HttpRequestMessage(HttpMethod.Post, ChatUrl(provider.Api))
        {
            Content = new StringContent(forced, Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancel);
        if (!resp.IsSuccessStatusCode)
            throw new CloudProxyException((int)resp.StatusCode, await resp.Content.ReadAsStringAsync(cancel));
        await using var stream = await resp.Content.ReadAsStreamAsync(cancel);
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(cancel) is { } line)
            await onChunk(line + "\n");
        return (int)resp.StatusCode;
    }
}

/// <summary>Cloud proxy failure carrying the HTTP status to report upstream
/// (401 no key, 404 unknown provider, 400 bad body, 502 catalog/network).</summary>
public sealed class CloudProxyException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}
