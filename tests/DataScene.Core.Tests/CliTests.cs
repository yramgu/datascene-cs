using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DataScene.Cli;

namespace DataScene.Core.Tests;

/// <summary>The C# CLI against what `python -m datascene.cli` printed and wrote for the demo project (cli.json).</summary>
public sealed class CliTests : IDisposable
{
    private static JsonNode G => Golden.Load("cli");
    private static readonly DateTime Now = new(2026, 11, 26, 9, 30, 0);
    private readonly DirectoryInfo outDir = Directory.CreateTempSubdirectory("ds_cli_");

    public void Dispose() => outDir.Delete(true);

    private (int Code, string Stdout, string Stderr) Run(JsonNode golden)
    {
        var args = golden["args"]!.AsArray().Select(a => a!.GetValue<string>()
            .Replace("<DEMO>", Path.GetFullPath(Golden.Demo)).Replace("<OUT>", outDir.FullName)).ToArray();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = CliApp.Run(args, stdout, stderr, Now);
        string Norm(StringWriter w) => w.ToString().Replace("\r\n", "\n")
            .Replace(Path.GetFullPath(Golden.Demo), "<DEMO>").Replace(outDir.FullName, "<OUT>");
        return (code, Norm(stdout), Norm(stderr));
    }

    private (int, string, string) RunAndCheck(JsonNode golden)
    {
        var (code, stdout, stderr) = Run(golden);
        Assert.Equal(golden["stdout"]!.GetValue<string>(), stdout);
        Assert.Equal(golden["stderr"]!.GetValue<string>(), stderr);
        Assert.Equal(golden["code"]!.GetValue<int>(), code);
        return (code, stdout, stderr);
    }

    private static readonly Regex Figs = new(@"(?<=const fig = |\(f => \[f\.data, f\.layout, Object\.assign\(\{responsive: true\}, f\.config \|\| \{\}\)\]\)\()(\{.*?\})(?=;\n|\)\);)");

    /// <summary>HTML text exactly, embedded figure JSON structurally.</summary>
    private static void AssertSameHtml(string expected, string actual, string what)
    {
        var e = Figs.Matches(expected).Select(m => m.Value).ToList();
        var a = Figs.Matches(actual).Select(m => m.Value).ToList();
        Assert.Equal(e.Count, a.Count);
        for (var i = 0; i < e.Count; i++)
            Golden.AssertSame(JsonNode.Parse(e[i].Replace("<\\/", "</")), JsonNode.Parse(a[i].Replace("<\\/", "</")), $"{what} figure {i}");
        Assert.Equal(Figs.Replace(expected, "FIG"), Figs.Replace(actual, "FIG"));
    }

    [Fact]
    public void Info_matches_python() => RunAndCheck(G["info"]!);

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    [InlineData("p3")]
    [InlineData("p4")]
    [InlineData("p5")]
    public void Pivot_printed_and_csv_match_python(string plot)
    {
        var g = G["pivots"]![plot]!;
        RunAndCheck(g["printed"]!);
        RunAndCheck(g["saved"]!);
        Assert.Equal(g["csv"]!.GetValue<string>(), File.ReadAllText(Path.Combine(outDir.FullName, plot + ".csv")));
    }

    [Fact]
    public void Export_html_matches_python()
    {
        var g = G["export_html_cdn"]!;
        RunAndCheck(g);
        foreach (var (name, html) in g["files"]!.AsObject())
            AssertSameHtml(html!.GetValue<string>(), File.ReadAllText(Path.Combine(outDir.FullName, "html", name)), name);
        var sub = G["export_subset"]!;
        RunAndCheck(sub);
        Assert.Equal(sub["files"]!.AsArray().Select(f => f!.GetValue<string>()),
                     Directory.GetFiles(Path.Combine(outDir.FullName, "sub")).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("report", "report.html")]
    [InlineData("report_default_title", "report2.html")]
    public void Report_matches_python(string golden, string file)
    {
        var g = G[golden]!;
        RunAndCheck(g);
        AssertSameHtml(g["html"]!.GetValue<string>(), File.ReadAllText(Path.Combine(outDir.FullName, file)), golden);
    }

    [Fact]
    public void Errors_match_python()
    {
        RunAndCheck(G["unknown_plot"]!);
        File.WriteAllText(Path.Combine(outDir.FullName, "bad.dplot"), """{"version": 7}""");
        RunAndCheck(G["bad_project"]!);
    }

    [Fact]
    public void Images_are_left_to_the_app_and_usage_errors_exit_2()
    {
        var err = new StringWriter();
        var demo = Path.Combine(Golden.Demo, "demo.dplot");
        Assert.Equal(2, CliApp.Run(["export", demo, "--format", "png", "--out", outDir.FullName], new StringWriter(), err));
        Assert.Contains("export it from the DataScene app", err.ToString());
        Assert.Equal(2, CliApp.Run(["pivot", demo], new StringWriter(), err));
        Assert.Contains("the following arguments are required: --plot", err.ToString());
        Assert.Equal(2, CliApp.Run(["export", demo, "--bogus"], new StringWriter(), err));
        Assert.Contains("unrecognized arguments: --bogus", err.ToString());
        Assert.Equal(2, CliApp.Run(["info", Path.Combine(outDir.FullName, "missing.dplot")], new StringWriter(), err));
        Assert.Contains("No such file or directory", err.ToString());
        var help = new StringWriter();
        Assert.Equal(0, CliApp.Run(["--help"], help, err));
        Assert.Contains("datascene-cli pivot", help.ToString());
    }
}
