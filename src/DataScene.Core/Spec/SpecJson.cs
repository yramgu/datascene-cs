using System.Text.Json.Nodes;

namespace DataScene.Core.Spec;

/// <summary>A project or spec that is malformed; the message is the Python app's, word for word.</summary>
public sealed class SpecError(string message) : Exception(message);

/// <summary>Validation helpers shared by the spec classes (Python spec.py's _require_keys, _str, …).</summary>
internal static class SpecJson
{
    public static JsonObject RequireKeys(JsonNode? d, string what, params string[] keys)
    {
        if (d is not JsonObject o) throw new SpecError($"{what} must be an object, got {Py.TypeName(d)}");
        var missing = keys.Where(k => !o.ContainsKey(k)).ToList();
        if (missing.Count > 0) throw new SpecError($"{what} is missing {string.Join(", ", missing)}");
        return o;
    }

    public static void CheckChoice(JsonNode? value, IReadOnlyList<string> choices, string what)
    {
        if (value is JsonValue v && v.TryGetValue<string>(out var s) && choices.Contains(s)) return;
        throw new SpecError($"unknown {what} {Py.Repr(value)} (expected one of {string.Join(", ", choices)})");
    }

    public static string Str(JsonNode? v, string what) =>
        v is JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length > 0
            ? s
            : throw new SpecError($"{what} must be a non-empty string");

    public static string? OptStr(JsonNode? v, string what)
    {
        if (v is null) return null;
        if (v is JsonValue jv && jv.TryGetValue<string>(out var s)) return s.Length == 0 ? null : s;
        throw new SpecError($"{what} must be a string");
    }

    public static JsonArray List(JsonNode? v, string what) =>
        v as JsonArray ?? throw new SpecError($"{what} must be a list");

    /// <summary>A flat dataclass from a dict: unknown keys are an error.</summary>
    public static JsonObject FlatDict(JsonNode? d, string what, IReadOnlyCollection<string> known)
    {
        if (d is not JsonObject o) throw new SpecError($"{what} must be an object");
        var unknown = o.Select(kv => kv.Key).Where(k => !known.Contains(k)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) throw new SpecError($"unknown {what} keys: {Py.ListRepr(unknown)}");
        return o;
    }

    /// <summary>d.get(key, default) where the default is an empty object or list.</summary>
    public static JsonNode? Get(JsonObject o, string key, JsonNode? fallback) =>
        o.TryGetPropertyValue(key, out var v) ? v : fallback;

    public static string GetString(JsonObject o, string key, string fallback) =>
        o.TryGetPropertyValue(key, out var v) ? Py.Str(v) : fallback;

    public static JsonNode? Clone(JsonNode? n) => n?.DeepClone();

    public static string ChoiceValue(JsonNode? v) =>
        v is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : "";
}
