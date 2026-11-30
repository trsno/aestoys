using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Aestoys.Features.Tools;

/// <summary>
/// Optional Gemini step for the Text Extractor (off unless the user turns it on and enters their own
/// API key): sends the selected area as a PNG to the Gemini API's generateContent and returns the
/// text it reads. Any language; it can also correct what Windows OCR read, or follow extra
/// instructions such as "translate to English".
/// </summary>
internal static class GeminiOcr
{
    private const string Endpoint = "https://generativelanguage.googleapis.com/v1beta/models/";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private const string Rules =
        "Output only the text itself: no explanations, no notes, no markdown formatting and no code fences. " +
        "Keep the original language (often English or Indonesian, but it can be any language); do not translate unless told to below. " +
        "Keep the line breaks and the reading order; put table cells on one line separated by tabs. " +
        "If the image contains no text, output nothing.";

    public static async Task<string> ReadAsync(byte[] png, string apiKey, string model, string? ocrText, string instructions, CancellationToken cancel)
    {
        string prompt = ocrText is null
            ? "Transcribe all of the text in this screenshot exactly as written. " + Rules
            : "Transcribe all of the text in this screenshot exactly as written. A local OCR engine read it as follows; " +
              "use the image to fix its mistakes (wrong letters, missing accents, broken words, lost line breaks):\n<<<\n" + ocrText + "\n>>>\n" + Rules;
        if (!string.IsNullOrWhiteSpace(instructions)) prompt += "\n\nAdditional instructions from the user: " + instructions.Trim();

        var body = new JsonObject
        {
            ["contents"] = new JsonArray(new JsonObject
            {
                ["parts"] = new JsonArray(
                    new JsonObject { ["text"] = prompt },
                    new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = "image/png", ["data"] = Convert.ToBase64String(png) } }),
            }),
            ["generationConfig"] = new JsonObject { ["temperature"] = 0 },
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint + Uri.EscapeDataString(model.Trim()) + ":generateContent")
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Add("x-goog-api-key", apiKey);
        using var res = await Http.SendAsync(req, cancel).ConfigureAwait(false);
        string json = await res.Content.ReadAsStringAsync(cancel).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(json);
        if (!res.IsSuccessStatusCode)
        {
            string msg = doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            throw new InvalidOperationException($"HTTP {(int)res.StatusCode}{(msg.Length > 0 ? ": " + msg : "")}");
        }

        var sb = new StringBuilder();
        if (doc.RootElement.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0
            && cands[0].TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            foreach (var p in parts.EnumerateArray())
                if (p.TryGetProperty("text", out var t) && !(p.TryGetProperty("thought", out var th) && th.ValueKind == JsonValueKind.True))
                    sb.Append(t.GetString());
        return StripFences(sb.ToString()).Trim();
    }

    private static string StripFences(string s)
    {
        s = s.Trim();
        if (!s.StartsWith("```")) return s;
        int nl = s.IndexOf('\n');
        if (nl < 0) return s;
        s = s[(nl + 1)..];
        int end = s.LastIndexOf("```", StringComparison.Ordinal);
        return end >= 0 ? s[..end] : s;
    }
}
