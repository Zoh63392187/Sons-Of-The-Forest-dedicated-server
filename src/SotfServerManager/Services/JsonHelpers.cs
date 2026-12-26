using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SotfServerManager.Services;

public static class JsonHelpers
{
    public static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    public static string? GetString(JsonNode? node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
        return node?.ToJsonString();
    }

    public static bool? GetBool(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<bool>(out var b)) return b;
        if (v.TryGetValue<string>(out var s) && bool.TryParse(s, out b)) return b;
        return null;
    }

    public static long? GetLong(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (long)d;
        if (v.TryGetValue<string>(out var s) && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out l)) return l;
        return null;
    }

    public static double? GetDouble(JsonNode? node)
    {
        if (node is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return d;
        return null;
    }

    /// <summary>The game stores several sub-documents as JSON strings inside JSON. Parses such a string.</summary>
    public static JsonObject ParseEmbedded(JsonNode? node, string what)
    {
        var text = GetString(node) ?? throw new InvalidDataException($"'{what}' is missing.");
        try
        {
            return JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException($"'{what}' is not a JSON object.");
        }
        catch (JsonException)
        {
            // Some float fields can be written as bare NaN/Infinity, which is not valid JSON. Quote them and retry.
            var fixedText = System.Text.RegularExpressions.Regex.Replace(text, @":(-?)(NaN|Infinity)\b", ":\"$1$2\"");
            return JsonNode.Parse(fixedText) as JsonObject ?? throw new InvalidDataException($"'{what}' is not a JSON object.");
        }
    }
}
