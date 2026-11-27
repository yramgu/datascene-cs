using System.Text.Json.Nodes;
using DataScene.Core.Spec;

namespace DataScene.Core.State;

/// <summary>
/// Style templates: named sets of style options (text size, legend, gridlines, Y axis…). Applying one copies
/// its values into the plot, so a project never depends on a template another PC lacks. The user's own
/// templates are stored by the app (settings); the built-in ones are here.
/// </summary>
public static class StyleTemplates
{
    public const string Default = "Standard";

    public static IReadOnlyDictionary<string, JsonObject> Builtin { get; } = BuildBuiltin();

    private static Dictionary<string, JsonObject> BuildBuiltin()
    {
        JsonObject With(Action<Style> change)
        {
            var s = new Style();
            change(s);
            return s.Template();
        }
        return new()
        {
            ["Standard"] = new Style().Template(),
            ["Report"] = With(s => { s.FontSize = 13; s.LegendPos = "bottom"; s.YFromZero = true; }),
            ["Presentation"] = With(s => { s.FontSize = 16; s.LegendPos = "right"; s.Gridlines = false; }),
        };
    }

    public static bool IsBuiltin(string name) => Builtin.ContainsKey(name);

    /// <summary>A complete template from stored values; unknown keys (other app versions) are dropped.</summary>
    public static JsonObject Validated(JsonObject template)
    {
        var known = Builtin[Default];
        var merged = known.DeepClone().AsObject();
        foreach (var (k, v) in template)
        {
            if (known.ContainsKey(k)) merged[k] = v?.DeepClone();
        }
        return Style.FromJson(merged).Template();
    }

    /// <summary>A style with a template's values applied (the axis titles stay).</summary>
    public static Style Apply(Style style, JsonObject template)
    {
        var d = style.ToJson();
        foreach (var (k, v) in template) d[k] = v?.DeepClone();
        return Style.FromJson(d);
    }

    /// <summary>The name of the template this style is exactly, if any (built-ins first).</summary>
    public static string? Matching(Style style, IReadOnlyDictionary<string, JsonObject> all)
    {
        var t = style.Template();
        return all.FirstOrDefault(kv => JsonNode.DeepEquals(kv.Value, t)).Key;
    }
}
