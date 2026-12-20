using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace DevTree.Application;

// Limits the app asks Judge0 for. They are clamped to the server-side maximums (MAX_* in docker-compose.judge0.yml)
// so a long problem limit is never refused with a 422 - which used to make the client retry WITHOUT any limits.
public record Judge0Limits(double MaxCpuSeconds = 10, double MaxWallSeconds = 20, int MaxMemoryKb = 524_288)
{
    public const double MinCpuSeconds = 0.1;
    public const int MinMemoryKb = 16 * 1024;

    public double Cpu(double requested) =>
        Math.Round(Math.Clamp(double.IsFinite(requested) ? requested : MinCpuSeconds, MinCpuSeconds, Math.Min(MaxCpuSeconds, MaxWallSeconds)), 3);

    public double Wall(double cpuSeconds) => Math.Round(Math.Clamp(cpuSeconds * 2 + 1, cpuSeconds, MaxWallSeconds), 3);

    public int Memory(int requestedKb) => Math.Clamp(requestedKb, MinMemoryKb, Math.Max(MaxMemoryKb, MinMemoryKb));
}

// Everything that comes back from Judge0 is treated as untrusted text: size-bounded before decoding, stripped of
// terminal/bidi control characters, with sandbox-internal paths removed. Nothing here ever touches test data.
public static partial class Judge0Sanitizer
{
    public const string CutMarker = "\n… (output cut)";

    [GeneratedRegex(@"(?:/var/local/lib/isolate/\d+)?/box/")] private static partial Regex BoxPath();
    [GeneratedRegex(@"/(?:api|run/isolate|usr/local/etc/isolate|var/local/lib/isolate)(?:/[^\s:'""]*)?")] private static partial Regex InternalPath();
    [GeneratedRegex(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|[@-_])")] private static partial Regex TerminalEscape();

    // Judge0 base64 is wrapped at 60 columns. Decodes at most roughly maxChars characters (the rest is never decoded).
    public static string? DecodeBase64(string? b64, int maxChars)
    {
        if (string.IsNullOrEmpty(b64)) return null;
        var sb = new StringBuilder(Math.Min(b64.Length, maxChars * 2));
        foreach (var ch in b64) if (!char.IsWhiteSpace(ch)) sb.Append(ch);
        var maxB64 = Math.Max(4, maxChars * 4 / 3 * 4); // multiple of 4, enough bytes for maxChars of UTF-8
        var cut = sb.Length > maxB64;
        var clean = sb.Length > maxB64 ? sb.ToString(0, maxB64) : sb.ToString();
        var buffer = new byte[clean.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(clean, buffer, out var written)) return null;
        var text = Encoding.UTF8.GetString(buffer, 0, written);
        return Clean(text, maxChars, forceCutMarker: cut);
    }

    public static string? Clean(string? text, int maxChars, bool forceCutMarker = false)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var withoutTerminalEscapes = TerminalEscape().Replace(text, "");
        var redacted = InternalPath().Replace(BoxPath().Replace(withoutTerminalEscapes, ""), "…");
        var sb = new StringBuilder(Math.Min(redacted.Length, maxChars + 32));
        var cut = forceCutMarker;
        for (var i = 0; i < redacted.Length; i++)
        {
            var c = redacted[i];
            if (c == '\r') { if (i + 1 < redacted.Length && redacted[i + 1] == '\n') continue; c = '\n'; }
            if (c is '\n' or '\t') { /* keep */ }
            else if (char.IsControl(c) || c is >= '\u200E' and <= '\u200F' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' or '\uFEFF') continue;
            if (sb.Length >= maxChars) { cut = true; break; }
            sb.Append(c);
        }
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--;
        if (cut) sb.Append(CutMarker);
        return sb.Length == 0 ? null : sb.ToString();
    }

    public static double? ParseSeconds(string? time) =>
        double.TryParse(time, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) && double.IsFinite(t) && t is >= 0 and <= 3600 ? t : null;

    public static int? SafeMemoryKb(int? kb) => kb is >= 0 and <= 16 * 1024 * 1024 ? kb : null;

    // 0 = no status yet (keep polling). Anything outside Judge0's documented 1..14 is treated as a judge error (13).
    public static int SafeStatusId(int? id) => id is null ? 0 : id is >= 1 and <= 14 ? id.Value : 13;
}
