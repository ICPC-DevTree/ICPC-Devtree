using System.Net.Http.Json;
using System.Text.Json;
using DevTree.Application;
using Microsoft.Extensions.Configuration;

namespace DevTree.Infrastructure.Llm;

// Limits that apply to every provider: how long one call may take and how much the model may write back.
public static class LlmSettings
{
    public static TimeSpan CallTimeout(IConfiguration config) => TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Llm:TimeoutSeconds", 60.0), 5, 300));
    public static TimeSpan TotalTimeout(IConfiguration config) => TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Llm:TotalTimeoutSeconds", 100.0), 10, 600));
    public static int MaxOutputTokens(IConfiguration config) => Math.Clamp(config.GetValue("Llm:MaxOutputTokens", 6000), 256, 16_000);
    public const int MaxResponseBytes = 1024 * 1024;
}

// Both providers are called with plain prompts; the reply is validated by UnderstandingParser,
// so nothing depends on provider-specific JSON-mode options.
public class GeminiProvider(HttpClient http, IConfiguration config) : ILlmProvider
{
    public string Name => "gemini";

    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var model = Uri.EscapeDataString(config["Gemini:Model"] ?? "gemini-flash-latest");
        var body = new
        {
            systemInstruction = new { parts = new[] { new { text = system } } },
            contents = new[] { new { role = "user", parts = new[] { new { text = user } } } },
            generationConfig = new { temperature = 0.2, maxOutputTokens = LlmSettings.MaxOutputTokens(config), responseMimeType = "application/json", thinkingConfig = new { thinkingBudget = 0 } },
        };
        var doc = await Post.SendAsync(http, $"v1beta/models/{model}:generateContent", body, "Gemini", ct);
        using (doc)
        {
            string? text = null;
            if (doc.RootElement.TryGetProperty("candidates", out var c) && c.GetArrayLength() > 0
                && c[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            {
                var sb = new System.Text.StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True) continue;
                    if (part.TryGetProperty("text", out var t) && t.GetString() is { } piece) sb.Append(piece);
                }
                if (sb.Length > 0) text = sb.ToString();
            }
            return text ?? throw new LlmException("Gemini returned no text.");
        }
    }
}

public class GroqProvider(HttpClient http, IConfiguration config) : ILlmProvider
{
    public string Name => "groq";

    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = new
        {
            model = config["Groq:Model"] ?? "llama-3.3-70b-versatile",
            temperature = 0.2,
            max_tokens = LlmSettings.MaxOutputTokens(config),
            response_format = new { type = "json_object" },
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        var doc = await Post.SendAsync(http, "openai/v1/chat/completions", body, "Groq", ct);
        using (doc)
        {
            string? text = null;
            if (doc.RootElement.TryGetProperty("choices", out var c) && c.GetArrayLength() > 0 && c[0].TryGetProperty("message", out var m))
            {
                if (m.TryGetProperty("content", out var t) && t.ValueKind == JsonValueKind.String) text = t.GetString();
                // Some reasoning models leave "content" empty and put the answer after their thinking.
                if (string.IsNullOrWhiteSpace(text) && m.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String) text = rc.GetString();
            }
            return text ?? throw new LlmException("Groq returned no text.");
        }
    }
}

// Abliterator (and any other OpenAI-compatible service): POST {base}/chat/completions with a Bearer key.
// These models have their default refusals removed, so every guardrail lives in our code (see UnderstandingService).
public class OpenAiCompatibleProvider(HttpClient http, IConfiguration config) : ILlmProvider
{
    public string Name => "abliterator";

    public async Task<string> CompleteAsync(string system, string user, CancellationToken ct)
    {
        var body = new
        {
            model = config["Abliterator:Model"] ?? "deepseek-v4.1-flash-abliterated",
            temperature = 0.2,
            max_tokens = LlmSettings.MaxOutputTokens(config),
            messages = new[] { new { role = "system", content = system }, new { role = "user", content = user } },
        };
        var doc = await Post.SendAsync(http, "chat/completions", body, "Abliterator", ct);
        using (doc)
        {
            string? text = null;
            if (doc.RootElement.TryGetProperty("choices", out var c) && c.GetArrayLength() > 0 && c[0].TryGetProperty("message", out var m))
            {
                if (m.TryGetProperty("content", out var t) && t.ValueKind == JsonValueKind.String) text = t.GetString();
                // Some reasoning models leave "content" empty and put the answer after their thinking.
                if (string.IsNullOrWhiteSpace(text) && m.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String) text = rc.GetString();
            }
            return text ?? throw new LlmException("Abliterator returned no text.");
        }
    }
}

internal static class Post
{
    public static async Task<JsonDocument> SendAsync(HttpClient http, string path, object body, string name, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(path, body, ct);
            // The status is logged, never the response body (it may echo the prompt).
            if (!response.IsSuccessStatusCode) throw new LlmException($"{name} returned {(int)response.StatusCode}.");
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            var reason = e switch
            {
                TaskCanceledException => "timed out",
                HttpRequestException h => h.InnerException?.Message ?? h.Message,
                _ => "unreadable reply",
            };
            throw new LlmException($"{name} request failed ({reason}).", e);
        }
    }
}
