using System.Text.Json.Nodes;
using DataScene.Core.Export;
using DataScene.Core.Pipeline;
using DataScene.Core.Projects;
using DataScene.Core.Spec;

namespace DataScene.Core.Tests;

public class TableFormatTests
{
    private static JsonNode G => Golden.Load("tables");

    [Theory]
    [InlineData("p1")]
    [InlineData("p2")]
    [InlineData("p3")]
    [InlineData("p4")]
    [InlineData("p5")]
    public void Data_rows_csv_matches_pandas(string plot)
    {
        var s = Session.Open(Path.Combine(Golden.Demo, "demo.dplot"));
        var data = s.PlotData(plot);
        Assert.Equal(G["rows_csv"]![plot]!.GetValue<string>(), TableFormat.RowsCsv(data.Dataset.Table, data.Rows));
    }

    [Fact]
    public void Data_rows_csv_with_blanks_dates_times_and_bools_matches_pandas()
    {
        var spec = PlotSpec.FromJson(G["mixed_spec"]!.DeepClone());
        var ds = GoldenDatasets.Get("mixed");
        var data = Prepare.Run(spec, ds);
        Assert.Equal(G["rows_csv"]!["mixed"]!.GetValue<string>(), TableFormat.RowsCsv(ds.Table, data.Rows));
    }

    [Theory]
    [InlineData(1234.0, "1,234")]
    [InlineData(570.0177, "570.0")]
    [InlineData(22.625, "22.62")]  // as Python: 22.625 is stored just below .625
    [InlineData(0.005, "0.005")]
    [InlineData(0.0, "0")]
    [InlineData(-3.0, "-3")]
    [InlineData(12345.67, "12,346")]
    [InlineData(double.NaN, "—")]
    public void Cells_format_as_the_python_table_panel(double v, string expected) =>
        Assert.Equal(expected, TableFormat.Number(v));
}
