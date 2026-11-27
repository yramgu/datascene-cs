using System.Text.Json.Nodes;
using DataScene.Core.Projects;

namespace DataScene.Core.Tests;

public class SessionTests
{
    private static JsonNode G => Golden.Load("project");
    private static string DemoPath => Path.Combine(Golden.Demo, "demo.dplot");

    [Fact]
    public void Demo_figures_and_pivots_match_python()
    {
        var s = Session.Open(DemoPath);
        foreach (var p in s.Project.Plots)
        {
            Golden.AssertSame(G["figures"]![p.Id], s.Figure(p.Id), $"figure {p.Id}");
            Golden.AssertSame(G["pivots"]![p.Id], PlotTests.PivotJson(s.Pivot(p.Id)), $"pivot {p.Id}");
        }
    }

    [Fact]
    public void Saved_project_text_matches_python()
    {
        var s = Session.Open(DemoPath);
        Assert.Equal(G["saved"]!["same_folder"]!.GetValue<string>(),
                     ProjectFile.Text(s.Project, Path.Combine(Golden.Demo, "_saved.dplot")));
    }

    [Fact]
    public void Save_as_reanchors_relative_paths()
    {
        var dir = Directory.CreateTempSubdirectory("ds_test_");
        try
        {
            var s = Session.Open(DemoPath);
            var target = Path.Combine(dir.FullName, "sub", "copy.dplot");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            s.Save(target);
            var reopened = Session.Open(target);
            // The datasets still load from the original folder.
            Assert.Equal(s.Dataset("lab").RowCount, reopened.Dataset("lab").RowCount);
            Assert.DoesNotContain('\\', reopened.Project.Dataset("lab").Path);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void Clicks_select_like_python()
    {
        var s = Session.Open(DemoPath);
        s.Project.Linked = true;
        foreach (var (plot, cases) in G["clicks"]!.AsObject())
        {
            foreach (var c in cases!.AsArray())
            {
                var points = c!["points"]!.AsArray().Select(p => new ClickPoint(
                    p!["series"]?.GetValue<string>(), p["x"]?.DeepClone(), p["y"]?.DeepClone(), p["key"]?.DeepClone())).ToList();
                var cross = s.CrossFromClick(plot, points);
                var actual = cross is null ? null : new JsonObject
                {
                    ["source_plot"] = cross.SourcePlot, ["dataset"] = cross.Dataset, ["field"] = cross.Field, ["value"] = cross.Value,
                };
                Golden.AssertSame(c["cross"], actual, $"click {plot} {c["points"]!.ToJsonString()}");
            }
        }
    }

    [Fact]
    public void Contour_click_maps_the_number_back_to_its_x_key()
    {
        var s = Session.Open(DemoPath);
        s.Project.Linked = true;
        var p1 = s.Project.Plot("p1");  // line: x temp_C
        p1.Chart = "contour";
        p1.Color = "vbat_V";
        var row = new JsonArray("-40", "25", "85");
        var c = s.CrossFromClick("p1", [new ClickPoint("", JsonValue.Create(85.0), JsonValue.Create(3.8), row)]);
        Assert.Equal(("temp_C", "85"), (c!.Field, c.Value));
        Assert.Null(s.CrossFromClick("p1", [new ClickPoint("", JsonValue.Create(12.5), JsonValue.Create(3.8), null)]));
    }

    [Theory]
    [InlineData("cross_band_B7", "p2", "lab", "band", "B7")]
    [InlineData("cross_temp_85", "p4", "csv", "temp_C", "85")]
    public void Linked_figures_match_python(string golden, string source, string dataset, string field, string value)
    {
        var s = Session.Open(DemoPath);
        s.Project.Linked = true;
        s.Cross = new CrossFilter(source, dataset, field, value);
        foreach (var p in s.Project.Plots)
        {
            var e = G[golden]![p.Id]!;
            Assert.Equal(e["role"]?.GetValue<string>(), s.CrossRole(p));
            Golden.AssertSame(e["figure"], s.Figure(p.Id), $"{golden} {p.Id}");
        }
    }
}
