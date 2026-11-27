using System.Text.Json.Nodes;
using DataScene.Core.Figures;
using DataScene.Core.Pipeline;
using DataScene.Core.Spec;

namespace DataScene.Core.Tests;

/// <summary>Every plot case of plots.json: prepared data, figure, compact figure and pivot table, or the error.</summary>
public class PlotTests
{
    private static JsonNode G => Golden.Load("plots");

    public static TheoryData<string> Cases() =>
        new(G["cases"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));

    [Theory]
    [MemberData(nameof(Cases))]
    public void Plot_matches_python(string name)
    {
        var c = G["cases"]!.AsArray().First(x => x!["name"]!.GetValue<string>() == name)!;
        var spec = PlotSpec.FromJson(c["spec"]!.DeepClone());
        var ds = GoldenDatasets.Get(c["dataset"]!.GetValue<string>());
        var dsFilters = c["dataset_filters"]!.AsArray().Select(Filter.FromJson).ToList();
        var extra = c["extra_filters"]!.AsArray().Select(Filter.FromJson).ToList();

        PlotData data;
        try
        {
            data = Prepare.Run(spec, ds, dsFilters, extra);
        }
        catch (PlotError ex) when (c["error"] is not null)
        {
            Assert.Equal(c["error"]!.GetValue<string>(), ex.Message);
            return;
        }
        Assert.Null(c["error"]);

        (string, string)? hl = c["highlight"] is JsonArray h ? (h[0]!.GetValue<string>(), h[1]!.GetValue<string>()) : null;
        var fig = FigureBuilder.Build(data, hl, c["note"]?.GetValue<string>());
        var diffs = new List<string>();

        var e = c["prepared"]!;
        var prepared = new JsonObject
        {
            ["n_rows"] = data.NRows,
            ["x_keys"] = Strings(data.XKeys), ["color_keys"] = Strings(data.ColorKeys), ["facet_keys"] = Strings(data.FacetKeys),
            ["x_label"] = data.XLabel, ["y_label"] = data.YLabel, ["warnings"] = Strings(data.Warnings),
        };
        var ep = e.DeepClone().AsObject();
        var expectedTable = ep["table"];
        ep.Remove("table");
        diffs.AddRange(Golden.Diff(ep, prepared, "prepared"));
        diffs.AddRange(TableDiff(expectedTable, data.Table));
        diffs.AddRange(Golden.Diff(c["figure"], fig, "figure"));
        diffs.AddRange(Golden.Diff(c["compact"], FigureBuilder.Compact(fig), "compact"));

        if (c["pivot"] is { } pivot) diffs.AddRange(Golden.Diff(pivot, PivotJson(Prepare.Pivot(spec, ds, dsFilters, extra)), "pivot"));
        if (c["pivot_error"] is { } pe)
        {
            var ex = Assert.Throws<PlotError>(() => Prepare.Pivot(spec, ds, dsFilters, extra));
            Assert.Equal(pe.GetValue<string>(), ex.Message);
        }
        Assert.True(diffs.Count == 0, string.Join("\n", diffs.Take(15)));
    }

    [Fact]
    public void Message_figure() =>
        Golden.AssertSame(G["message_figure"], FigureBuilder.MessageFigure("Title", "Choose a field for X"), "message");

    internal static JsonArray Strings(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)s).ToArray());

    /// <summary>The aggregated table, compared as a set of (facet, colour, x) rows (pandas' row order is incidental).</summary>
    private static List<string> TableDiff(JsonNode? expected, List<AggRow>? actual)
    {
        if (expected is null) return actual is null ? [] : ["table: expected none"];
        if (actual is null) return ["table: missing"];
        var e = expected.AsArray().ToDictionary(r => (r!["__facet"]!.GetValue<string>(), r["__color"]!.GetValue<string>(), r["__x"]!.GetValue<string>()));
        var diffs = new List<string>();
        if (e.Count != actual.Count) diffs.Add($"table: expected {e.Count} rows, got {actual.Count}");
        foreach (var r in actual)
        {
            if (!e.TryGetValue((r.Facet, r.Color, r.X), out var er))
            {
                diffs.Add($"table: unexpected row {r}");
                continue;
            }
            var ev = er!["value"];
            var ok = ev is null ? double.IsNaN(r.Value) : Golden.Close(Golden.Num(ev), r.Value);
            if (!ok || er["n"]!.GetValue<int>() != r.N) diffs.Add($"table {r.Facet}/{r.Color}/{r.X}: expected {er.ToJsonString()}, got {r.Value} n={r.N}");
        }
        return diffs;
    }

    internal static JsonObject PivotJson(PivotTable t) => new()
    {
        ["index_name"] = t.IndexName, ["columns_name"] = t.ColumnsName,
        ["index"] = Strings(t.Index), ["columns"] = Strings(t.Columns),
        ["values"] = new JsonArray(t.Values.Select(row =>
            (JsonNode?)new JsonArray(row.Select(v => double.IsNaN(v) ? null : JsonValue.Create(v)).ToArray<JsonNode?>())).ToArray()),
    };
}
