using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DataScene.Core.Export;

namespace DataScene.Core.Tests;

public class ExportTests
{
    private static JsonNode G => Golden.Load("export");
    private static JsonNode Project => Golden.Load("project");

    /// <summary>Compare an HTML export: the text exactly, the embedded figure JSON structurally.</summary>
    private static void AssertSameHtml(string expected, string actual)
    {
        var figs = new Regex(@"(?<=const fig = |\.\.\.\(f => \[f\.data, f\.layout, Object\.assign\(\{responsive: true\}, f\.config \|\| \{\}\)\]\)\()(\{.*?\})(?=;\n|\)\);)");
        var e = figs.Matches(expected).Select(m => m.Value).ToList();
        var a = figs.Matches(actual).Select(m => m.Value).ToList();
        Assert.Equal(e.Count, a.Count);
        for (var i = 0; i < e.Count; i++)
            Golden.AssertSame(JsonNode.Parse(e[i].Replace("<\\/", "</")), JsonNode.Parse(a[i].Replace("<\\/", "</")), $"figure {i}");
        Assert.Equal(figs.Replace(expected, "FIG"), figs.Replace(actual, "FIG"));
    }

    [Fact]
    public void Plotly_version() => Assert.Equal(G["plotly_version"]!.GetValue<string>(), HtmlExport.PlotlyJsVersion());

    [Fact]
    public void Html_document_matches_python()
    {
        var fig = Project["figures"]!["p2"]!.DeepClone().AsObject();
        AssertSameHtml(G["html_cdn"]!.GetValue<string>(), HtmlExport.HtmlDocument(fig, "Supply current <by band>", "cdn"));
    }

    [Fact]
    public void Report_matches_python()
    {
        var p2 = Project["figures"]!["p2"]!.DeepClone().AsObject();
        var p1 = Project["figures"]!["p1"]!.DeepClone().AsObject();
        var pivot = Project["pivots"]!["p2"]!;
        var table = new Pipeline.PivotTable(
            pivot["index_name"]!.GetValue<string>(), pivot["columns_name"]?.GetValue<string>(),
            pivot["index"]!.AsArray().Select(x => x!.GetValue<string>()).ToList(),
            pivot["columns"]!.AsArray().Select(x => x!.GetValue<string>()).ToList(),
            pivot["values"]!.AsArray().Select(r => r!.AsArray().Select(v => v is null ? double.NaN : Golden.Num(v)).ToArray()).ToList());
        var html = HtmlExport.ReportDocument("Demo & report",
            [new("Supply current", p2, table), new("Tx </script> power", p1)], "cdn", new DateTime(2026, 11, 26, 9, 30, 0));
        AssertSameHtml(G["report_cdn"]!.GetValue<string>(), html);
    }

    [Fact]
    public void Slugs_match_python()
    {
        foreach (var (text, slug) in G["slug"]!.AsObject())
            Assert.Equal(slug!.GetValue<string>(), HtmlExport.Slug(text));
    }

    [Theory]
    [InlineData(570.0177777777777, "570")]
    [InlineData(523.3333, "523.3")]
    [InlineData(12345.6, "1.235e+04")]
    [InlineData(0.000012345, "1.234e-05")]
    [InlineData(0.0001234, "0.0001234")]
    [InlineData(1.0, "1")]
    [InlineData(-2.5, "-2.5")]
    public void Format_g(double v, string expected) => Assert.Equal(expected, HtmlExport.FormatG(v, 4));
}
