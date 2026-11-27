using System.Text.Json.Nodes;
using DataScene.Core.Data;
using DataScene.Core.Export;
using DataScene.Core.Figures;
using DataScene.Core.Pipeline;
using DataScene.Core.Projects;
using DataScene.Core.Sources;
using DataScene.Core.Spec;
using Microsoft.Data.Sqlite;

namespace DataScene.Core.Tests;

/// <summary>Python unit tests (no UI) whose behaviour the golden files don't already pin down.</summary>
public class PortedTests
{
    private static string Demo => Golden.Demo;
    private static string DemoPath => Path.Combine(Demo, "demo.dplot");

    // ---- test_sources.py ----

    [Fact]
    public void Sqlite_rejects_unknown_table_and_is_read_only()
    {
        var db = Path.Combine(Demo, "lab_results.sqlite");
        Assert.Contains("no table or view", Assert.Throws<SourceError>(() => SqliteSource.Read(db, table: "nope")).Message);
        Assert.Throws<ArgumentException>(() => SqliteSource.Read(db));
        using var con = SqliteSource.Open(db);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "DELETE FROM runs";
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public void Csv_matches_sqlite()
    {
        var csv = CsvSource.Read(Path.Combine(Demo, "rf_measurements.csv"));
        var sql = SqliteSource.Read(Path.Combine(Demo, "lab_results.sqlite"), table: "rf_measurements");
        Assert.Equal(sql.Names, csv.Names);
        foreach (var c in sql.Columns)
            Assert.Empty(Golden.Diff(Golden.ColumnJson(c), Golden.ColumnJson(csv[c.Name]), c.Name));
    }

    [Fact]
    public void Load_resolves_relative_paths()
    {
        var r = new DatasetRef { Id = "d", Name = "d", Kind = "sqlite", Path = "lab_results.sqlite", Table = "runs" };
        Assert.Equal(3, Loader.Load(r, Demo).RowCount);
        Assert.Throws<FileNotFoundException>(() => Loader.Load(r, Path.GetDirectoryName(Demo)));
    }

    // ---- test_project.py ----

    [Fact]
    public void Round_trip_is_lossless()
    {
        var dir = Directory.CreateTempSubdirectory("ds_test_");
        try
        {
            var p = ProjectFile.Load(DemoPath);
            var output = Path.Combine(dir.FullName, "copy.dplot");
            ProjectFile.Save(p, output);
            var expected = Project.FromJson(p.ToJson()).ToJson();
            var back = ProjectFile.Load(output).ToJson();
            // Only the dataset paths change (now relative to the new folder).
            foreach (var d in back["datasets"]!.AsArray().Concat(expected["datasets"]!.AsArray())) d!["path"] = "";
            Golden.AssertSame(expected, back, "round trip");
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Cross_filter_applies_only_to_other_linked_plots_of_the_same_dataset()
    {
        var s = Session.Open(DemoPath);
        s.Cross = new CrossFilter("p2", "lab", "band", "B7");
        var before = s.PlotData("p3").NRows;
        s.Project.Linked = true;
        var p3 = s.PlotData("p3");
        Assert.Equal(["B7"], p3.Rows.Select(r => s.Dataset("lab").Table["band"].Texts![r]).Distinct());
        Assert.Equal(5, s.PlotData("p2").XKeys.Count);  // the source keeps everything
        Assert.Equal(2430, s.PlotData("p4").NRows);     // other dataset (csv)
        Assert.True(p3.NRows < before);
    }

    [Fact]
    public void Dataset_filters_apply_to_every_plot_of_that_dataset()
    {
        var s = Session.Open(DemoPath);
        string[] Boards(string plot, string ds) =>
            s.PlotData(plot).Rows.Select(r => s.Dataset(ds).Table["board_id"].Texts![r]!).Distinct().ToArray();
        Assert.DoesNotContain("B06", Boards("p2", "lab"));
        Assert.Contains("B06", Boards("p4", "csv"));  // the csv dataset has no such filter
    }

    [Theory]
    [InlineData("version", "unsupported project version")]
    [InlineData("chart", "unknown chart type")]
    [InlineData("agg", "unknown aggregation")]
    [InlineData("dataset", "unknown dataset")]
    [InlineData("duplicate", "duplicate plot ids")]
    [InlineData("sql", "exactly one of 'table' or 'sql'")]
    [InlineData("filter", "unknown filter kind")]
    [InlineData("style", "unknown style keys")]
    public void Invalid_projects_are_rejected_with_a_clear_message(string mutation, string message)
    {
        var d = JsonNode.Parse(File.ReadAllText(DemoPath))!.AsObject();
        var plot = d["plots"]![0]!.AsObject();
        switch (mutation)
        {
            case "version": d["version"] = 99; break;
            case "chart": plot["chart"] = "pie"; break;
            case "agg": plot["agg"] = "avg"; break;
            case "dataset": plot["dataset"] = "zzz"; break;
            case "duplicate": d["plots"]!.AsArray().Add(plot.DeepClone()); break;
            case "sql": d["datasets"]![0]!["sql"] = "SELECT 1"; break;
            case "filter": plot["filters"]!.AsArray().Add(new JsonObject { ["field"] = "x", ["kind"] = "between" }); break;
            case "style": plot["style"]!["colour"] = "red"; break;
        }
        Assert.Contains(message, Assert.Throws<SpecError>(() => Project.FromJson(d)).Message);
    }

    [Fact]
    public void Not_json()
    {
        var bad = Path.Combine(Path.GetTempPath(), $"bad_{Guid.NewGuid():N}.dplot");
        File.WriteAllText(bad, "{nope");
        try
        {
            Assert.Contains("not a valid project file", Assert.Throws<SpecError>(() => ProjectFile.Load(bad)).Message);
        }
        finally
        {
            File.Delete(bad);
        }
    }

    [Fact]
    public void New_id_and_copy()
    {
        var p = ProjectFile.Load(DemoPath);
        var copy = p.Plots[0].Copy(p.NewId());
        Assert.Equal("p6", copy.Id);
        Assert.Equal(p.Plots[0].Filters[0].ToJson().ToJsonString(), copy.Filters[0].ToJson().ToJsonString());
        Assert.NotSame(p.Plots[0].Filters, copy.Filters);
        var f = new Filter { Field = "a", Kind = "range", Min = 1 };
        Assert.Equal(f.ToJson().ToJsonString(), Filter.FromJson(f.ToJson()).ToJson().ToJsonString());
    }

    // ---- test_figures.py ----

    private static JsonObject Build(Dataset ds, PlotSpec spec, params Filter[] extra) =>
        FigureBuilder.Build(Prepare.Run(spec, ds, null, extra));

    private static Dataset DemoDs()
    {
        var table = SqliteSource.Read(Path.Combine(Demo, "lab_results.sqlite"), table: "rf_measurements");
        return new Dataset(table, new() { ["channel"] = ["Low", "Mid", "High"] });
    }

    [Fact]
    public void Colours_follow_the_value_not_its_rank()
    {
        var ds = DemoDs();
        PlotSpec Spec() => new() { Id = "p", Dataset = "d", Chart = "bar", X = "temp_C", Y = "evm_pct", Color = "band" };
        Dictionary<string, string> Colors(JsonObject fig) => fig["data"]!.AsArray()
            .ToDictionary(t => t!["name"]!.GetValue<string>(), t => t!["marker"]!["color"]!.GetValue<string>());
        var full = Colors(Build(ds, Spec()));
        var part = Colors(Build(ds, Spec(), Filter.Of("band", "B7", "B28")));
        Assert.Equal(new Dictionary<string, string> { ["B7"] = full["B7"], ["B28"] = full["B28"] }, part);
    }

    [Fact]
    public void Compact_style_for_grid_cells_leaves_the_original_alone()
    {
        var fig = Build(DemoDs(), new PlotSpec { Id = "p", Dataset = "d", Chart = "bar", X = "band", Y = "current_mA", Color = "vbat_V" });
        var small = FigureBuilder.Compact(fig);
        Assert.Equal("v", small["layout"]!["legend"]!["orientation"]!.GetValue<string>());
        Assert.Equal(11, small["layout"]!["font"]!["size"]!.GetValue<int>());
        Assert.Equal("h", fig["layout"]!["legend"]!["orientation"]!.GetValue<string>());
        Assert.Equal(12, fig["layout"]!["font"]!["size"]!.GetValue<int>());
    }

    // ---- test_export.py ----

    [Fact]
    public void Script_breakout_is_escaped()
    {
        var fig = new JsonObject { ["data"] = new JsonArray(), ["layout"] = new JsonObject { ["title"] = new JsonObject { ["text"] = "</script><b>x" } } };
        var html = HtmlExport.HtmlDocument(fig, "T", "cdn");
        var body = html.Split("<body>")[1].Split("</script>\n</body>")[0];
        Assert.DoesNotContain("</script><b>", body);
    }

    [Fact]
    public void Html_offline_embeds_plotly_and_cdn_links_it()
    {
        var fig = FigureBuilder.MessageFigure("t", "m");
        var embed = HtmlExport.HtmlDocument(fig, "T", "embed");
        var cdn = HtmlExport.HtmlDocument(fig, "T", "cdn");
        Assert.True(embed.Length > 4_000_000 && embed.Contains("plotly.js v4.1.1"));
        Assert.True(cdn.Length < 10_000 && cdn.Contains("https://cdn.plot.ly/plotly-4.1.1.min.js"));
    }

    [Fact]
    public void Write_data_url()
    {
        var dir = Directory.CreateTempSubdirectory("ds_test_");
        try
        {
            var png = Path.Combine(dir.FullName, "a.png");
            HtmlExport.WriteDataUrl("data:image/png;base64," + Convert.ToBase64String("\x89PNG"u8.ToArray()), png);
            Assert.Equal("\x89PNG"u8.ToArray(), File.ReadAllBytes(png));
            var svg = Path.Combine(dir.FullName, "a.svg");
            HtmlExport.WriteDataUrl("data:image/svg+xml,%3Csvg%3E%3C%2Fsvg%3E", svg);
            Assert.Equal("<svg></svg>", File.ReadAllText(svg));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    // ---- test_phase6.py ----

    [Fact]
    public void Session_applies_calculated_fields_and_rereads_only_a_changed_source()
    {
        var dir = Directory.CreateTempSubdirectory("ds_test_");
        try
        {
            foreach (var f in Directory.GetFiles(Demo)) File.Copy(f, Path.Combine(dir.FullName, Path.GetFileName(f)));
            var s = Session.Open(Path.Combine(dir.FullName, "demo.dplot"));
            var r = s.Project.Dataset("lab");
            r.Calculated = [new CalcField("fail", "result == 'FAIL'"), new CalcField("p_mW", "undb(tx_power_dBm)")];
            var ds = s.Dataset("lab");
            Assert.Equal("bool", ds.Field("fail").Dtype);
            Assert.True(ds.Field("p_mW").IsMeasure);
            Assert.Equal(464, ds.Table["fail"].Bools!.Count(b => b == true));
            var rawBefore = s.Raw("lab");

            r.Calculated.Add(new CalcField("broken", "nope * 2"));
            s.Reload("lab", source: false);
            Assert.Contains("nope", s.Dataset("lab").CalcErrors["broken"]);
            Assert.Same(rawBefore, s.Raw("lab"));  // not read again

            s.Project.Plot("p2").Y = "p_mW";
            Assert.True(s.PlotData("p2").NRows > 0);
            (r.Table, r.Sql) = (null, "SELECT * FROM rf_measurements WHERE band = 'B7'");
            s.Reload("lab", source: false);
            Assert.True(s.Dataset("lab").RowCount < 2430);  // the source changed: read again
            Assert.NotSame(rawBefore, s.Raw("lab"));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
