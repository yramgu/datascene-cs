using System.Globalization;
using System.Text.Json.Nodes;
using DataScene.Core.Pipeline;
using DataScene.Core.Spec;

namespace DataScene.Core.Tests;

public class FormatTests
{
    private static JsonNode G => Golden.Load("format");

    [Fact]
    public void Floats_format_as_python()
    {
        foreach (var c in G["floats"]!.AsArray())
        {
            var v = c!["float"]!.GetValue<double>();
            Assert.Equal(c["text"]!.GetValue<string>(), Keys.FormatNumber(v));
        }
    }

    [Fact]
    public void Timestamps_format_as_python()
    {
        foreach (var c in G["dates"]!.AsArray())
        {
            var d = DateTime.Parse(c!["iso"]!.GetValue<string>(), CultureInfo.InvariantCulture);
            Assert.Equal(c["text"]!.GetValue<string>(), Keys.FormatDate(d));
        }
    }

    [Fact]
    public void Natural_sort_matches_python()
    {
        var expected = G["natural_sorted"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
        // Python sorted the words in this original order; a stable sort must give the same result.
        string[] original = ["x10", "x2", "x1", "X3", "b", "B", "a10b2", "a10b10", "a2", "10", "9", "", "(blank)", "ab",
                             "a b", "B20", "B7", "B1", "B3", "b03", "b3"];
        Assert.Equal(expected, original.Order(Keys.Natural).ToList());
    }

    [Theory]
    [InlineData(0.1 + 0.2, "0.30000000000000004")]
    [InlineData(1e-5, "1e-05")]
    [InlineData(1e16, "1e+16")]
    [InlineData(123456789.125, "123456789.125")]
    [InlineData(-0.0, "-0.0")]
    [InlineData(2.5e-7, "2.5e-07")]
    [InlineData(1.5e300, "1.5e+300")]
    public void Float_repr(double v, string expected) => Assert.Equal(expected, Py.FloatRepr(v));

    [Theory]
    [InlineData("abc", "'abc'")]
    [InlineData("it's", "\"it's\"")]
    [InlineData("both ' and \"", "'both \\' and \"'")]
    [InlineData("tab\there", "'tab\\there'")]
    [InlineData("Zürich", "'Zürich'")]
    public void String_repr(string s, string expected) => Assert.Equal(expected, Py.Repr(s));
}

public class SpecTests
{
    private static JsonNode G => Golden.Load("spec");

    // The inputs Python validated; kept in the golden file only as names, so they are rebuilt here from the
    // golden "roundtrip" inputs where possible and otherwise from spec.json's own cases.
    [Fact]
    public void Validation_errors_match_python()
    {
        var inputs = SpecInputs.Bad();
        var errors = G["errors"]!.AsObject();
        Assert.Equal(errors.Count, inputs.Count);
        foreach (var (name, expected) in errors)
        {
            string? actual = null;
            try
            {
                Project.FromJson(inputs[name]);
            }
            catch (SpecError ex)
            {
                actual = ex.Message;
            }
            Assert.True(expected?.GetValue<string>() == actual, $"{name}: expected {expected}, got {actual}");
        }
    }

    [Fact]
    public void Roundtrip_matches_python_to_dict()
    {
        foreach (var (name, c) in G["roundtrip"]!.AsObject())
        {
            var p = Project.FromJson(c!["input"]!.DeepClone());
            Golden.AssertSame(c["to_dict"], p.ToJson(), name);
        }
    }

    [Fact]
    public void Style_template_and_new_id()
    {
        Golden.AssertSame(G["style_template"], new Style { FontSize = 14, XTitle = "x" }.Template(), "template");
        Golden.AssertSame(G["style_template_colormap"], new Style { Colormap = "jet" }.Template(), "template colormap");
        var p = new Project
        {
            Plots = [new PlotSpec { Id = "p1", Dataset = "d" }, new PlotSpec { Id = "p3", Dataset = "d" }],
            Datasets = [new DatasetRef { Id = "p2", Name = "n", Kind = "csv", Path = "x" }],
        };
        Assert.Equal(G["new_id"]!["result"]!.GetValue<string>(), p.NewId());
    }
}

/// <summary>The malformed projects of export_golden.py's export_spec, written again in JSON.</summary>
internal static class SpecInputs
{
    public static Dictionary<string, JsonNode?> Bad()
    {
        const string ds = """{"id": "d", "kind": "csv", "path": "x.csv"}""";
        const string plot = """{"id": "p1", "dataset": "d"}""";
        string P(string plots) => $$"""{"version": 1, "datasets": [{{ds}}], "plots": [{{plots}}]}""";
        string PlotWith(string extra) => P($$"""{"id": "p1", "dataset": "d", {{extra}}}""");
        string D(string dataset) => $$"""{"version": 1, "datasets": [{{dataset}}]}""";
        string DsWith(string extra) => D($$"""{"id": "d", "kind": "csv", "path": "x.csv", {{extra}}}""");
        var texts = new Dictionary<string, string>
        {
            ["not_object"] = "[1, 2]",
            ["no_version"] = """{"datasets": []}""",
            ["version_2"] = """{"version": 2}""",
            ["version_text"] = """{"version": "1"}""",
            ["bad_layout"] = """{"version": 1, "layout": "stack"}""",
            ["unknown_dataset"] = P("""{"id": "p1", "dataset": "zz"}"""),
            ["dup_datasets"] = $$"""{"version": 1, "datasets": [{{ds}}, {{ds}}]}""",
            ["dup_plots"] = P($"{plot}, {plot}"),
            ["datasets_not_list"] = """{"version": 1, "datasets": {}}""",
            ["plot_not_object"] = P("\"p1\""),
            ["plot_missing_keys"] = P("""{"title": "t"}"""),
            ["plot_empty_id"] = P("""{"id": "", "dataset": "d"}"""),
            ["plot_bad_chart"] = PlotWith("\"chart\": \"pie\""),
            ["plot_bad_agg"] = PlotWith("\"agg\": \"avg\""),
            ["plot_x_number"] = PlotWith("\"x\": 3"),
            ["plot_filters_not_list"] = PlotWith("\"filters\": {}"),
            ["filter_bad_kind"] = PlotWith("""
                "filters": [{"field": "a", "kind": "regex"}]
                """),
            ["filter_missing_kind"] = PlotWith("""
                "filters": [{"field": "a"}]
                """),
            ["filter_values_not_list"] = PlotWith("""
                "filters": [{"field": "a", "kind": "values", "values": "x"}]
                """),
            ["style_unknown_key"] = PlotWith("""
                "style": {"colour": 1}
                """),
            ["style_bad_legend"] = PlotWith("""
                "style": {"legend_pos": "left"}
                """),
            ["style_font_float"] = PlotWith("""
                "style": {"font_size": 12.0}
                """),
            ["style_font_big"] = PlotWith("""
                "style": {"font_size": 30}
                """),
            ["style_not_object"] = PlotWith("\"style\": []"),
            ["style_bad_colormap"] = PlotWith("\"style\": {\"colormap\": \"magma\"}"),
            ["style_colormap_number"] = PlotWith("\"style\": {\"colormap\": 3}"),
            ["ds_bad_kind"] = D("""{"id": "d", "kind": "xlsx", "path": "x.csv"}"""),
            ["ds_missing_path"] = D("""{"id": "d", "kind": "csv"}"""),
            ["ds_sqlite_both"] = D("""{"id": "d", "kind": "sqlite", "path": "x.csv", "table": "t", "sql": "q"}"""),
            ["ds_sqlite_neither"] = D("""{"id": "d", "kind": "sqlite", "path": "x.csv"}"""),
            ["ds_bad_column_type"] = DsWith("""
                "csv": {"column_types": {"a": "int"}}
                """),
            ["ds_csv_unknown_key"] = DsWith("""
                "csv": {"sep": ";"}
                """),
            ["ds_dup_calc"] = DsWith("""
                "calculated": [{"name": "a", "expr": "1"}, {"name": "a", "expr": "2"}]
                """),
            ["ds_calc_missing_expr"] = DsWith("""
                "calculated": [{"name": "a"}]
                """),
            ["ds_category_order_not_list"] = DsWith("""
                "category_orders": {"a": "x"}
                """),
            ["ds_filters_not_list"] = $$$"""{"version": 1, "datasets": [{{{ds}}}], "dataset_filters": {"d": {} } }""",
            ["active_plot_number"] = """{"version": 1, "active_plot": 3}""",
            ["plot_hover_not_list"] = PlotWith("\"hover\": \"a\""),
            ["plot_hover_empty_name"] = PlotWith("\"hover\": [\"a\", \"\"]"),
            ["plot_hover_number"] = PlotWith("\"hover\": [3]"),
        };
        return texts.ToDictionary(kv => kv.Key, kv => JsonNode.Parse(kv.Value));
    }
}
