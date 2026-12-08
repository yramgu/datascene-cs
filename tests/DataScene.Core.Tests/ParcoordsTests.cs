using System.Text.Json.Nodes;
using DataScene.Core.Data;
using DataScene.Core.Figures;
using DataScene.Core.Pipeline;
using DataScene.Core.Spec;
using DataScene.Core.State;

namespace DataScene.Core.Tests;

/// <summary>Parallel coordinates plots (C# only: the Python app has no such chart type).</summary>
public sealed class ParcoordsTests : IDisposable
{
    /// <summary>2 gout × 2 waveforms × 4 rows; adc and inl have 16 distinct values each, so they are measures.</summary>
    private static Dataset Ds()
    {
        var gout = new List<double>();
        var wave = new List<string?>();
        var adc = new List<double>();
        foreach (var g in new[] { 10.0, 11.0 })
        {
            foreach (var w in new[] { "NR_A_x", "NR_B_x" })
            {
                for (var k = 0; k < 4; k++)
                {
                    gout.Add(g);
                    wave.Add(w);
                    adc.Add(g * 10 + (w == "NR_B_x" ? 5 : 0) + k);
                }
            }
        }
        return new Dataset(new Table([
            Column.FromNumbers("gout", [.. gout], isInteger: true), Column.FromTexts("wave", [.. wave]),
            Column.FromNumbers("adc", [.. adc]), Column.FromNumbers("inl", adc.Select(a => a / 8).ToArray()),
        ]));
    }

    private static PlotSpec Spec() => new()
    {
        Id = "p", Dataset = "d", Chart = "parcoords", Axes = ["gout", "wave", "inl"], AggregateAxes = ["inl"], Y = "adc", Agg = "mean",
    };

    [Fact]
    public void One_line_per_combination_of_the_splitting_axes()
    {
        var data = Prepare.Run(Spec(), Ds());
        Assert.Equal(["gout", "wave", "inl", ""], data.ParAxes!.Select(a => a.Field));
        Assert.Equal(["gout", "wave", "mean(inl)", "mean(adc)"], data.ParAxes!.Select(a => a.Label));
        Assert.Equal([true, true, false, false], data.ParAxes!.Select(a => a.Split));
        Assert.Null(data.ParAxes![0].Keys);  // a number: placed at its value
        Assert.Equal(["NR_A_x", "NR_B_x"], data.ParAxes![1].Keys!);  // text: placed at its key's index
        Assert.Equal(4, data.Lines!.Count);
        // (gout 10, wave A): adc 100..103.
        Assert.Equal([10, 0, 101.5 / 8, 101.5], data.Lines![0].Coords);
        Assert.Equal([11, 1, 116.5 / 8, 116.5], data.Lines![3].Coords);
        Assert.All(data.Lines!, l => Assert.Equal(4, l.N));
        Assert.All(data.Lines!, l => Assert.True(l.Selected));
        Assert.Equal("mean(adc)", data.YLabel);
    }

    [Fact]
    public void Brushes_select_lines_and_the_table_lists_them_largest_first()
    {
        var spec = Spec();
        spec.Brushes =
        [
            new Brush { Field = "wave", Values = ["NR_B_x"] },
            new Brush { Field = "", Ranges = [(100, 112), (115, 200)] },
            new Brush { Field = "gone", Values = ["x"] },  // not an axis: ignored
        ];
        var data = Prepare.Run(spec, Ds());
        Assert.Equal([false, true, false, true], data.Lines!.Select(l => l.Selected));

        var t = Prepare.Pivot(spec, Ds());
        Assert.Equal("gout · wave", t.IndexName);
        Assert.Equal(["11 · NR_B_x", "10 · NR_B_x"], t.Index);
        Assert.Equal(["mean(inl)", "mean(adc)", "rows"], t.Columns);
        Assert.Equal([116.5 / 8, 116.5, 4], t.Values[0]);
        Assert.True(t.IsInteger(2));
        Assert.False(t.IsInteger(1));
    }

    [Fact]
    public void Without_category_axes_every_row_is_a_line()
    {
        var spec = Spec();
        spec.Axes = ["inl"];
        var data = Prepare.Run(spec, Ds());
        Assert.Equal(16, data.Lines!.Count);
        Assert.Equal(["inl", "adc"], data.ParAxes!.Select(a => a.Label));
        Assert.Equal([100 / 8.0, 100], data.Lines![0].Coords);
        Assert.Equal("line", Prepare.Pivot(spec, Ds()).IndexName);
    }

    [Fact]
    public void A_number_axis_with_many_values_splits_the_lines_unless_set_to_aggregate()
    {
        // inl has 16 distinct values (a "measure" elsewhere in the app): on an axis it still splits the lines.
        var spec = Spec();
        spec.Axes = ["wave", "inl"];
        spec.AggregateAxes = [];
        var data = Prepare.Run(spec, Ds());
        Assert.Equal(16, data.Lines!.Count);
        Assert.Equal("inl", data.ParAxes![1].Label);
        Assert.All(data.Lines!, l => Assert.Equal(1, l.N));
        var t = Prepare.Pivot(spec, Ds());
        Assert.Equal("wave · inl", t.IndexName);
        Assert.Equal("NR_B_x · 14.75", t.Index[0]);  // largest adc (118) first; inl = 118 / 8

        spec.AggregateAxes = ["inl"];
        data = Prepare.Run(spec, Ds());
        Assert.Equal(2, data.Lines!.Count);
        Assert.Equal("mean(inl)", data.ParAxes![1].Label);

        spec.AggregateAxes = ["wave"];  // only number axes aggregate: a text axis still splits
        data = Prepare.Run(spec, Ds());
        Assert.Equal(16, data.Lines!.Count);
        Assert.Equal(["NR_A_x", "NR_B_x"], data.ParAxes![0].Keys!);
        Assert.Equal(16, Prepare.Run(new PlotSpec { Id = "p", Dataset = "d", Chart = "parcoords", Axes = ["inl"], Y = "adc" }, Ds()).Lines!.Count);
    }

    [Fact]
    public void Only_number_fields_with_many_values_start_aggregated()
    {
        Assert.False(Prepare.AggregatesByDefault(new FieldInfo("pin_dbm", "number", "measure", 21)));
        Assert.True(Prepare.AggregatesByDefault(new FieldInfo("inl_db", "number", "measure", 459)));
        Assert.False(Prepare.AggregatesByDefault(new FieldInfo("waveform", "category", "dimension", 459)));
        var spec = Spec();
        spec.AddAxis("adc", aggregate: true);
        spec.AddAxis("adc", aggregate: false);  // already there: unchanged
        Assert.Equal(["inl", "adc"], spec.AggregateAxes);
        spec.Brushes = [new Brush { Field = "adc", Ranges = [(0, 1)] }];
        spec.RemoveAxis("adc");
        Assert.Equal(["gout", "wave", "inl"], spec.Axes);
        Assert.Equal(["inl"], spec.AggregateAxes);
        Assert.Empty(spec.Brushes);
    }

    [Fact]
    public void Needs_an_axis_but_no_X()
    {
        var spec = Spec();
        spec.Axes = ["adc"];  // the value axis does not count
        spec.X = "not there";  // kept for other chart types, not checked
        var ex = Assert.Throws<PlotError>(() => Prepare.Run(spec, Ds()));
        Assert.Equal("Choose at least one field for Axes", ex.Message);
        spec.Axes = ["gout", "nope"];
        spec.AggregateAxes = [];
        Assert.Equal("Axes field 'nope' is not in the data", Assert.Throws<PlotError>(() => Prepare.Run(spec, Ds())).Message);
    }

    [Fact]
    public void Figure_has_one_dimension_per_axis_with_short_tick_labels_and_brushes()
    {
        var spec = Spec();
        spec.Brushes = [new Brush { Field = "wave", Values = ["NR_B_x"] }, new Brush { Field = "", Ranges = [(110, 120)] }];
        var fig = FigureBuilder.Build(Prepare.Run(spec, Ds()));
        var trace = fig["data"]![0]!;
        Assert.Equal("parcoords", trace["type"]!.GetValue<string>());
        var dims = trace["dimensions"]!.AsArray();
        Assert.Equal(["gout", "wave", "inl", ""], dims.Select(d => d!["name"]!.GetValue<string>()));
        Assert.Equal([10.0, 11.0], dims[0]!["tickvals"]!.AsArray().Select(x => x!.GetValue<double>()));
        Assert.Null(dims[2]!["tickvals"]);  // aggregated: plotly's own ticks
        Assert.Equal(["A", "B"], dims[1]!["ticktext"]!.AsArray().Select(x => x!.GetValue<string>()));  // NR and x are shared
        Assert.True(JsonNode.DeepEquals(new JsonArray(0.75, 1.25), dims[1]!["constraintrange"]));
        Assert.True(JsonNode.DeepEquals(new JsonArray(110.0, 120.0), dims[3]!["constraintrange"]));
        Assert.Null(dims[0]!["constraintrange"]);
        Assert.Equal(101.5, trace["line"]!["cmin"]!.GetValue<double>());
        Assert.Equal(116.5, trace["line"]!["cmax"]!.GetValue<double>());
        Assert.True(FigureBuilder.Compact(fig)["layout"]!["margin"]!["t"]!.GetValue<int>() >= 80);
    }

    [Fact]
    public void Short_keys_stay_whole_when_parts_would_collide()
    {
        Assert.Equal(["x", "y"], FigureBuilder.ShortKeys(["a_x", "a_y"]));
        Assert.Equal(["a_q_x", "b_q_x", "a_x_q"], FigureBuilder.ShortKeys(["a_q_x", "b_q_x", "a_x_q"]));  // "a" twice
        Assert.Equal(["x_y", "y_x"], FigureBuilder.ShortKeys(["x_y", "y_x"]));  // every part shared: nothing left
        Assert.Equal(["p_q", "p"], FigureBuilder.ShortKeys(["p_q", "p"]));  // one key has no "_": unchanged
    }

    [Fact]
    public void Axes_and_brushes_round_trip_and_are_left_out_when_unused()
    {
        var spec = Spec();
        spec.Brushes = [new Brush { Field = "wave", Values = ["NR_B_x"] }, new Brush { Field = "", Ranges = [(1, 2)] }];
        var json = spec.ToJson();
        Assert.True(JsonNode.DeepEquals(json, PlotSpec.FromJson(json.DeepClone()).ToJson()));
        Assert.Equal("""[{"field":"wave","values":["NR_B_x"]},{"field":"","ranges":[[1,2]]}]""", json["brushes"]!.ToJsonString());
        var plain = new PlotSpec { Id = "p", Dataset = "d" }.ToJson();
        Assert.False(plain.ContainsKey("axes"));
        Assert.False(plain.ContainsKey("brushes"));
        Assert.Throws<SpecError>(() => PlotSpec.FromJson(JsonNode.Parse("""{"id":"p","dataset":"d","brushes":[{"field":"a","ranges":[[1]]}]}""")));
    }

    // ---- the plot page reporting brushes and axis moves (ProjectState) ----

    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ds_par_");
    private readonly ProjectState state = new();

    public ParcoordsTests()
    {
        foreach (var f in Directory.GetFiles(Golden.Demo)) File.Copy(f, Path.Combine(dir.FullName, Path.GetFileName(f)));
        state.Open(Path.Combine(dir.FullName, "demo.dplot"));
    }

    public void Dispose() => dir.Delete(true);

    [Fact]
    public void Page_brushes_become_keys_on_category_axes_and_axis_moves_are_kept()
    {
        var spec = state.Spec("p1")!;
        var ds = state.Session!.Dataset(spec.Dataset);
        var cat = ds.Schema.Values.First(f => !f.IsNumber).Name;  // a category axis: brushes keep keys
        var other = ds.Schema.Values.First(f => f.IsNumber && !f.IsMeasure).Name;  // a number axis that splits: ranges
        var measure = ds.Schema.Values.First(f => f.IsNumber && f.IsMeasure).Name;
        state.UpdateSpec("p1", s =>
        {
            s.Chart = "parcoords";
            s.Axes = [cat, other];
            s.Y = measure;
            s.Agg = "mean";
        });
        var keys = state.Session.PlotData("p1").ParAxes![0].Keys!;

        state.ParcoordsChanged("p1", [other, cat, ""], new Dictionary<string, List<(double, double)>>
        {
            [cat] = [(-0.2, 0.3)], [other] = [(-1e9, 1e9)], [""] = [(0, 1e9)],
        });
        spec = state.Spec("p1")!;
        Assert.Equal([other, cat], spec.Axes);
        Assert.Equal("Move axis", state.Undo.UndoText);
        Assert.Equal([keys[0]], spec.Brushes.Single(b => b.Field == cat).Values!);
        Assert.Equal([(0.0, 1e9)], spec.Brushes.Single(b => b.Field == "").Ranges);
        Assert.Equal([(-1e9, 1e9)], spec.Brushes.Single(b => b.Field == other).Ranges);

        state.UpdateSpec("p1", s => s.Agg = "max");  // the value axis means something else now: its brush goes
        Assert.Equal([cat, other], state.Spec("p1")!.Brushes.Select(b => b.Field));

        state.UndoStep();
        state.UndoStep();
        Assert.Empty(state.Spec("p1")!.Brushes);
    }
}
