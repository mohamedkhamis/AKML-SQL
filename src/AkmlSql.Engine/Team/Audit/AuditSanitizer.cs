using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AkmlSql.Engine.Team.Audit;

/// <summary>Defense at the audit boundary, shared by initial writes and completion details.</summary>
internal static partial class AuditSanitizer
{
    [GeneratedRegex("\\b(password|pwd)\\s*=\\s*(?:\"(?:[^\"]|\"\")*\"|'(?:[^']|'')*'|[^;\\r\\n]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Credentials();

    internal static string? Text(string? value) => value == null ? null : Credentials().Replace(value, "$1=[redacted]");

    internal static string? Details(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var node = JsonNode.Parse(value);
            if (node is JsonValue v && v.TryGetValue<string>(out var text)) node = JsonValue.Create(Text(text));
            Clean(node);
            var result = node?.ToJsonString();
            // Details remain valid JSON; oversized details are omitted rather than cut through a JSON token.
            return result != null && Encoding.UTF8.GetByteCount(result) <= 65_536 ? result : null;
        }
        catch (JsonException) { return null; }
    }

    private static void Clean(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToArray())
            {
                if (new[] { "password", "secret", "token", "passphrase" }.Any(s => key.Contains(s, StringComparison.OrdinalIgnoreCase))) obj.Remove(key);
                else if (obj[key] is JsonValue v && v.TryGetValue<string>(out var text)) obj[key] = Text(text);
                else Clean(obj[key]);
            }
        }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                if (array[i] is JsonValue v && v.TryGetValue<string>(out var text)) array[i] = Text(text);
                else Clean(array[i]);
    }

    internal static string? Limit(string? value, int bytes, out bool shortened)
    {
        shortened = value != null && Encoding.UTF8.GetByteCount(value) > bytes;
        if (!shortened) return value;
        var result = new StringBuilder();
        var used = 0;
        foreach (var rune in value!.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > bytes) break;
            result.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }
        return result.ToString();
    }
}
