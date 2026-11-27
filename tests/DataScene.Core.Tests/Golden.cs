using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataScene.Core.Data;

namespace DataScene.Core.Tests;

/// <summary>
/// Golden files written by the Python reference (tools/export_golden.py in the Python repo) and the comparisons
/// the plan sets: text exactly, numbers to 1e-9 relative, JSON structurally with key order ignored.
/// </summary>
public static class Golden
{
    public static string Dir { get; } = FindDir();

    public static string Inputs => Path.Combine(Dir, "inputs");
    public static string Fixtures => Path.Combine(Inputs, "fixtures");
    public static string Demo => Path.Combine(Inputs, "demo");

    private static readonly Dictionary<string, JsonNode> Cache = new();

    public static JsonNode Load(string name)
    {
        lock (Cache)
        {
            if (!Cache.TryGetValue(name, out var node))
            {
                node = JsonNode.Parse(File.ReadAllText(Path.Combine(Dir, name + ".json")))!;
                Cache[name] = node;
            }
            return node;
        }
    }

    private static string FindDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var g = Path.Combine(d.FullName, "tests", "golden");
            if (Directory.Exists(g)) return g;
        }
        throw new DirectoryNotFoundException("tests/golden not found above " + AppContext.BaseDirectory);
    }

    /// <summary>Structural JSON equality. Returns the differences (empty = equal), at most <paramref name="max"/>.</summary>
    public static List<string> Diff(JsonNode? expected, JsonNode? actual, string path = "$", int max = 20)
    {
        var diffs = new List<string>();
        Walk(expected, actual, path, diffs, max);
        return diffs;
    }

    public static void AssertSame(JsonNode? expected, JsonNode? actual, string what)
    {
        var diffs = Diff(expected, actual);
        if (diffs.Count > 0) Assert.Fail($"{what}: {diffs.Count}+ differences\n  " + string.Join("\n  ", diffs));
    }

    private static void Walk(JsonNode? e, JsonNode? a, string path, List<string> diffs, int max)
    {
        if (diffs.Count >= max) return;
        switch (e)
        {
            case null when a is null:
                return;
            case null:
                diffs.Add($"{path}: expected null, got {Short(a)}");
                return;
            case JsonObject eo when a is JsonObject ao:
                foreach (var (k, v) in eo)
                {
                    if (!ao.ContainsKey(k)) diffs.Add($"{path}.{k}: missing (expected {Short(v)})");
                    else Walk(v, ao[k], $"{path}.{k}", diffs, max);
                }
                foreach (var (k, v) in ao)
                {
                    if (!eo.ContainsKey(k)) diffs.Add($"{path}.{k}: unexpected {Short(v)}");
                }
                return;
            case JsonArray ea when a is JsonArray aa:
                if (ea.Count != aa.Count) diffs.Add($"{path}: expected {ea.Count} items, got {aa.Count}");
                for (var i = 0; i < Math.Min(ea.Count, aa.Count); i++) Walk(ea[i], aa[i], $"{path}[{i}]", diffs, max);
                return;
            case JsonValue ev when a is JsonValue av:
                if (!ScalarEqual(ev, av)) diffs.Add($"{path}: expected {Short(ev)}, got {Short(av)}");
                return;
            default:
                diffs.Add($"{path}: expected {Short(e)}, got {Short(a)}");
                return;
        }
    }

    private static bool ScalarEqual(JsonValue e, JsonValue a)
    {
        var ek = e.GetValueKind();
        var ak = a.GetValueKind();
        if (ek == JsonValueKind.Number && ak == JsonValueKind.Number)
            return Close(Num(e), Num(a));
        if (ek != ak) return false;
        return ek switch
        {
            JsonValueKind.String => e.GetValue<string>() == a.GetValue<string>(),
            _ => e.ToJsonString() == a.ToJsonString(),
        };
    }

    public static double Num(JsonNode n) => double.Parse(n.ToJsonString(), CultureInfo.InvariantCulture);

    public static bool Close(double e, double a)
    {
        if (double.IsNaN(e) || double.IsNaN(a)) return double.IsNaN(e) && double.IsNaN(a);
        if (e == a) return true;
        return Math.Abs(e - a) <= 1e-9 * Math.Max(Math.Abs(e), Math.Abs(a)) || Math.Abs(e - a) < 1e-12;
    }

    private static string Short(JsonNode? n)
    {
        var s = n?.ToJsonString() ?? "null";
        return s.Length > 120 ? s[..117] + "..." : s;
    }

    /// <summary>A column in the golden files' format: {kind, values} (dates as yyyy-MM-ddTHH:mm:ss.ffffff).</summary>
    public static JsonObject ColumnJson(Column c)
    {
        var values = new JsonArray();
        for (var i = 0; i < c.Length; i++)
        {
            values.Add(c.Kind switch
            {
                ColumnKind.Number => double.IsNaN(c.Numbers![i]) || double.IsInfinity(c.Numbers[i]) ? null : JsonValue.Create(c.Numbers[i]),
                ColumnKind.Date => c.Dates![i] is { } d ? JsonValue.Create(d.ToString("yyyy-MM-ddTHH:mm:ss.ffffff", CultureInfo.InvariantCulture)) : null,
                ColumnKind.Text => c.Texts![i] is { } t ? JsonValue.Create(t) : null,
                _ => c.Bools![i] is { } b ? JsonValue.Create(b) : null,
            });
        }
        var kind = c.Kind switch
        {
            ColumnKind.Number => "number", ColumnKind.Date => "date", ColumnKind.Text => "text", _ => "bool",
        };
        return new JsonObject { ["kind"] = kind, ["values"] = values };
    }

    /// <summary>Compare a golden column {kind, dtype, values} with a C# column.</summary>
    public static List<string> ColumnDiff(JsonNode expected, Column actual, string path)
    {
        var e = expected.AsObject().DeepClone().AsObject();
        e.Remove("dtype");
        return Diff(e, ColumnJson(actual), path);
    }
}
