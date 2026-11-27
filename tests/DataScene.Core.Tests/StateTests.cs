using DataScene.Core.Projects;
using DataScene.Core.Spec;
using DataScene.Core.State;

namespace DataScene.Core.Tests;

/// <summary>ProjectState and undo/redo (Python tests/test_phase6.py "undo / redo" and ui/state.py behaviour).</summary>
public sealed class StateTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ds_state_");
    private readonly ProjectState state = new();

    public StateTests()
    {
        foreach (var f in Directory.GetFiles(Golden.Demo)) File.Copy(f, Path.Combine(dir.FullName, Path.GetFileName(f)));
        state.Open(Path.Combine(dir.FullName, "demo.dplot"));
    }

    public void Dispose() => dir.Delete(true);

    [Fact]
    public void Undo_redo_spec_change_and_dirty_follows_the_saved_state()
    {
        var seen = new List<string>();
        state.SpecChanged += seen.Add;
        state.UpdateSpec("p1", s => s.Chart = "bar");
        Assert.True(state.Dirty);
        Assert.Equal("Change chart type", state.Undo.UndoText);
        state.UndoStep();
        Assert.Equal("line", state.Spec("p1")!.Chart);
        Assert.False(state.Dirty);
        Assert.Equal(["p1", "p1"], seen);
        state.RedoStep();
        Assert.Equal("bar", state.Spec("p1")!.Chart);
        Assert.True(state.Dirty);
        state.Save();
        state.UndoStep();
        Assert.True(state.Dirty);  // away from the saved state again
        state.RedoStep();
        Assert.False(state.Dirty);
    }

    [Fact]
    public void Undo_shows_the_plot_it_changes_and_restores_deleted_plots_in_place()
    {
        var original = state.Spec("p3")!.Title;
        state.UpdateSpec("p3", s => s.Title = "Renamed");
        state.SetActive("p1");
        var plotsChanged = 0;
        state.PlotsChanged += () => plotsChanged++;
        state.UndoStep();
        Assert.Equal("p3", state.ActiveId);
        Assert.Equal(original, state.Spec("p3")!.Title);
        Assert.True(plotsChanged > 0);  // the tab title changes back
        state.DeletePlot("p2");
        Assert.Equal(["p1", "p3", "p4", "p5"], state.PlotIds());
        state.UndoStep();
        Assert.Equal(["p1", "p2", "p3", "p4", "p5"], state.PlotIds());
        Assert.Equal("p2", state.ActiveId);
        state.RedoStep();
        Assert.DoesNotContain("p2", state.PlotIds());
        Assert.Contains(state.ActiveId!, state.PlotIds());
    }

    [Fact]
    public void Tab_drags_merge_into_one_step_and_new_source_with_its_plot_is_one_step()
    {
        var n = state.Undo.Count;
        state.MovePlot(0, 1, notify: false);
        state.MovePlot(1, 2, notify: false);
        Assert.Equal(n + 1, state.Undo.Count);
        Assert.Equal("p1", state.PlotIds()[2]);
        state.UndoStep();
        Assert.Equal(["p1", "p2", "p3", "p4", "p5"], state.PlotIds());

        var fresh = new ProjectState();
        fresh.New();
        fresh.AddDataset(new DatasetRef { Id = "", Name = "csv", Kind = "csv", Path = Path.Combine(dir.FullName, "rf_measurements.csv") });
        Assert.Equal(1, fresh.Undo.Count);
        Assert.Single(fresh.Project.Plots);
        fresh.UndoStep();
        Assert.Empty(fresh.Project.Datasets);
        Assert.Empty(fresh.Project.Plots);
        Assert.False(fresh.Dirty);
    }

    [Fact]
    public void A_drag_back_to_the_start_leaves_no_step_and_slow_moves_are_separate()
    {
        var n = state.Undo.Count;
        state.MovePlot(0, 1);
        state.MovePlot(1, 0);
        Assert.Equal(n, state.Undo.Count);  // merged into nothing

        var now = DateTime.UtcNow;
        state.Undo.Clock = () => now;
        state.MovePlot(0, 1);
        now += TimeSpan.FromSeconds(3);
        state.MovePlot(1, 2);
        Assert.Equal(n + 2, state.Undo.Count);
    }

    [Fact]
    public void Undo_dataset_filters_layout_and_link()
    {
        var redrawn = new List<string>();
        var layouts = new List<string>();
        var links = new List<bool>();
        state.SpecChanged += redrawn.Add;
        state.LayoutChanged += layouts.Add;
        state.LinkedChanged += links.Add;
        state.SetFilters("dataset", []);
        redrawn.Clear();
        state.UndoStep();
        Assert.Equal("board_id", state.Project.DatasetFilters["lab"][0].Field);
        Assert.Equal(["p1", "p2", "p3"], redrawn.Order());  // every plot of the dataset, no others
        state.SetLayout("grid");
        state.SetLinked(true);
        state.UndoStep();
        state.UndoStep();
        Assert.Equal("tabs", state.Project.Layout);
        Assert.False(state.Project.Linked);
        Assert.Equal(["grid", "tabs"], layouts);
        Assert.Equal([true, false], links);
    }

    [Fact]
    public void Calculated_field_edit_rename_undo_and_removal_rules()
    {
        state.SetCalcField("lab", null, new CalcField("p_mW", "undb(tx_power_dBm)"));
        state.UpdateSpec("p2", s => s.Y = "p_mW");
        state.SetFilters("plot", [], "p2");
        Assert.True(state.Session!.PlotData("p2").NRows > 0);
        state.SetCalcField("lab", null, new CalcField("p_W", "p_mW / 1000"));
        var ex = Assert.Throws<InvalidOperationException>(() => state.RemoveCalcField("lab", "p_mW"));
        Assert.Matches("Used by: plot .*calculated field “p_W”", ex.Message);
        state.SetCalcField("lab", "p_mW", new CalcField("power mW", "undb(tx_power_dBm)"));
        var r = state.Project.Dataset("lab");
        Assert.Equal("power mW", state.Spec("p2")!.Y);
        Assert.Equal("`power mW` / 1000", r.Calc("p_W")!.Expr);
        Assert.Contains("p_W", state.Schema("lab").Schema!.Keys);
        state.UndoStep();
        Assert.Equal("p_mW", state.Spec("p2")!.Y);
        Assert.Equal("p_mW / 1000", state.Project.Dataset("lab").Calc("p_W")!.Expr);
        Assert.Contains("p_mW", state.Schema("lab").Schema!.Keys);
        Assert.DoesNotContain("power mW", state.Schema("lab").Schema!.Keys);
        state.RemoveCalcField("lab", "p_W");
        Assert.Null(state.Project.Dataset("lab").Calc("p_W"));
        state.UndoStep();
        Assert.NotNull(state.Project.Dataset("lab").Calc("p_W"));
    }

    [Fact]
    public void Hover_fields_follow_renames_removals_and_dataset_changes()
    {
        state.SetCalcField("lab", null, new CalcField("p_mW", "undb(tx_power_dBm)"));
        state.UpdateSpec("p2", s => s.Hover = ["board_id", "p_mW"]);
        Assert.Equal("Change hover fields", state.Undo.UndoText);
        state.SetCalcField("lab", "p_mW", new CalcField("power mW", "undb(tx_power_dBm)"));
        Assert.Equal(["board_id", "power mW"], state.Spec("p2")!.Hover);
        var redrawn = new List<string>();
        state.SpecChanged += redrawn.Add;
        state.RemoveCalcField("lab", "power mW");  // hover alone does not keep a field: it leaves the label
        Assert.Equal(["board_id"], state.Spec("p2")!.Hover);
        Assert.Contains("p2", redrawn);
        state.UndoStep();
        Assert.Equal(["board_id", "power mW"], state.Spec("p2")!.Hover);
        var csv = state.Schema("csv").Schema!;
        state.UpdateSpec("p2", s => s.Dataset = "csv");  // keeps the hover fields the new dataset also has
        Assert.Equal(new[] { "board_id", "power mW" }.Where(csv.ContainsKey).ToList(), state.Spec("p2")!.Hover);
        Assert.True(state.Spec("p2")!.ToJson().ContainsKey("hover"));
        state.UpdateSpec("p2", s => s.Hover = []);
        Assert.False(state.Spec("p2")!.ToJson().ContainsKey("hover"));  // not written when unused
    }

    [Fact]
    public void Apply_style_to_all_plots_is_one_step_and_keeps_axis_titles()
    {
        state.UpdateSpec("p1", s => s.Style.XTitle = "Temperature");
        var n = state.Undo.Count;
        state.ApplyStyle(StyleTemplates.Builtin["Presentation"], state.PlotIds(), "Presentation");
        Assert.Equal(n + 1, state.Undo.Count);
        Assert.All(state.PlotIds(), p => Assert.Equal(16, state.Spec(p)!.Style.FontSize));
        Assert.Equal("Temperature", state.Spec("p1")!.Style.XTitle);
        state.UndoStep();
        Assert.All(state.PlotIds(), p => Assert.Equal(12, state.Spec(p)!.Style.FontSize));
        Assert.Equal("Presentation", StyleTemplates.Matching(
            StyleTemplates.Apply(new Style(), StyleTemplates.Builtin["Presentation"]), StyleTemplates.Builtin));
    }

    [Fact]
    public void New_plot_starts_drawable_and_duplicate_goes_next_to_its_source()
    {
        var pid = state.AddPlot("lab")!;
        var spec = state.Spec(pid)!;
        Assert.Equal("p6", pid);
        Assert.Equal("Plot 6", spec.Title);
        Assert.Equal(("run_date", "tx_power_dBm", "mean", "scatter"), (spec.X, spec.Y, spec.Agg, spec.Chart));
        Assert.Equal(pid, state.ActiveId);
        var copy = state.DuplicatePlot("p2")!;
        Assert.Equal(copy, state.PlotIds()[2]);
        Assert.Equal("Supply current by band (copy)", state.Spec(copy)!.Title);
        state.UndoStep();
        state.UndoStep();
        Assert.Equal(["p1", "p2", "p3", "p4", "p5"], state.PlotIds());
    }

    [Fact]
    public void Changing_colour_shows_every_series_and_changing_dataset_keeps_shared_fields()
    {
        state.UpdateSpec("p2", s => s.Hidden = ["3.8"]);
        state.UpdateSpec("p2", s => s.Color = "temp_C");
        Assert.Empty(state.Spec("p2")!.Hidden);
        Assert.Equal("Set Color", state.Undo.UndoText);
        state.UpdateSpec("p1", s => s.Dataset = "csv");
        var p1 = state.Spec("p1")!;
        Assert.Equal(("temp_C", "tx_power_dBm", "band"), (p1.X, p1.Y, p1.Color));  // the CSV has the same columns
        Assert.Empty(p1.Filters);
        Assert.Equal("Change dataset", state.Undo.UndoText);
    }

    [Fact]
    public void Clicks_and_legend_clicks_cross_filter_only_when_linked()
    {
        var points = new List<ClickPoint> { new("3.3", System.Text.Json.Nodes.JsonValue.Create("B7"), null, System.Text.Json.Nodes.JsonValue.Create("B7")) };
        state.PlotClicked("p2", points);
        Assert.Null(state.Cross);
        state.LegendClicked("p2", "3.8");
        Assert.Equal(["3.8"], state.Spec("p2")!.Hidden);  // not linked: hides the series

        state.SetLinked(true);
        state.PlotClicked("p2", points);
        Assert.Equal(new CrossFilter("p2", "lab", "band", "B7"), state.Cross);
        state.PlotClicked("p2", points);
        Assert.Null(state.Cross);  // the same value again clears it
        state.LegendClicked("p2", "3.3");
        Assert.Equal(new CrossFilter("p2", "lab", "vbat_V", "3.3"), state.Cross);
        state.DeletePlot("p2");
        Assert.Null(state.Cross);  // deleting the source plot clears it
    }

    [Fact]
    public void Removing_a_used_source_is_refused()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => state.RemoveDataset("csv"));
        Assert.StartsWith("Used by: ", ex.Message);
        state.DeletePlot("p4");
        state.DeletePlot("p5");
        state.RemoveDataset("csv");
        Assert.DoesNotContain(state.Project.Datasets, d => d.Id == "csv");
    }
}
