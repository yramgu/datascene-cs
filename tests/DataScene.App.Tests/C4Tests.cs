using System.IO;
using DataScene.App.Services;
using DataScene.Core.Export;
using DataScene.Core.Spec;
using Microsoft.Extensions.DependencyInjection;

namespace DataScene.App.Tests;

/// <summary>Phase C4: filter editing, the table panel, the Add data source and calculated-field dialogs.</summary>
public partial class AppTests
{
    private AngleSharp.Dom.IElement Box(IRenderedComponent<Components.Main> cut, string scope) =>
        cut.Find($"[data-drop='filter:{scope}']");

    [Fact]
    public void Ticking_a_value_changes_the_dataset_filter_and_redraws_every_plot_of_the_dataset()
    {
        var cut = RenderDemo();
        var redrawn = new List<string>();
        state.SpecChanged += redrawn.Add;
        var b06 = Box(cut, "dataset").QuerySelectorAll(".fvalues label").First(l => l.TextContent == "B06");
        b06.QuerySelector("input")!.Change(true);
        Assert.Equal(["B01", "B02", "B03", "B04", "B05", "B06"], state.Project.DatasetFilters["lab"][0].Values);
        Assert.Equal("Change dataset filters", state.Undo.UndoText);
        Assert.Equal(["p1", "p2", "p3"], redrawn.Order());
        cut.WaitForAssertion(() => Assert.Equal("all", Box(cut, "dataset").QuerySelector(".fsum")!.TextContent));
        Box(cut, "dataset").QuerySelectorAll("button.link").First(b => b.TextContent == "None").Click();
        Assert.Empty(state.Project.DatasetFilters["lab"][0].Values);
    }

    [Fact]
    public void A_filter_can_switch_kind_and_a_text_filter_applies_on_change()
    {
        var cut = RenderDemo();
        Box(cut, "plot").QuerySelector(".fhead select")!.Change("text");
        Assert.Equal("text", state.Spec("p1")!.Filters[0].Kind);
        cut.WaitForAssertion(() => Box(cut, "plot").QuerySelector("input.fsearch")!.Change("Hi"));
        Assert.Equal("Hi", state.Spec("p1")!.Filters[0].Text);
    }

    [Fact]
    public void Added_range_filters_check_their_input()
    {
        var cut = RenderDemo();
        Box(cut, "plot").QuerySelector(".add-filter")!.Change("evm_pct");
        var f = state.Spec("p1")!.Filters[1];
        Assert.Equal(("evm_pct", "range"), (f.Field, f.Kind));  // a measure starts as a range
        var inputs = () => Box(cut, "plot").QuerySelectorAll(".frange input");
        cut.WaitForAssertion(() => Assert.Equal("1.45", inputs()[0].GetAttribute("placeholder")));
        Assert.Equal("3.31", inputs()[1].GetAttribute("placeholder"));
        var steps = state.Undo.Count;
        inputs()[0].Change("abc");
        cut.WaitForAssertion(() => Assert.Contains("invalid", inputs()[0].ClassList));
        Assert.Equal(steps, state.Undo.Count);  // not applied
        inputs()[0].Change("2");
        Assert.Equal(2.0, (double)state.Spec("p1")!.Filters[1].Min!);
        cut.WaitForAssertion(() => Assert.DoesNotContain("invalid", inputs()[0].ClassList));
        Assert.True(state.Session!.PlotData("p1").NRows > 0);
    }

    [Fact]
    public void Dates_in_a_range_are_stored_as_days_and_a_dropped_field_adds_a_filter()
    {
        var cut = RenderDemo();
        var drag = Services.GetRequiredService<DragService>();
        cut.InvokeAsync(() => drag.StartField("lab", "run_date"));
        cut.WaitForAssertion(() => Assert.Contains("accepts", Box(cut, "plot").ClassList));
        cut.InvokeAsync(() => drag.Drop("filter:plot"));
        Assert.Equal("run_date", state.Spec("p1")!.Filters[1].Field);
        Assert.Equal("values", state.Spec("p1")!.Filters[1].Kind);  // a date dimension starts as "is one of"
        cut.InvokeAsync(() => drag.StartField("lab", "run_date"));  // already filtered: refused
        cut.WaitForAssertion(() => Assert.DoesNotContain("accepts", Box(cut, "plot").ClassList));
        cut.InvokeAsync(() => drag.Cancel());
        Box(cut, "plot").QuerySelectorAll(".fhead select")[1].Change("range");
        cut.WaitForAssertion(() => Box(cut, "plot").QuerySelectorAll(".frange input")[0].Change("2026-11-04 13:00"));
        Assert.Equal("2026-11-04", (string)state.Spec("p1")!.Filters[1].Min!);
    }

    [Fact]
    public void The_pivot_table_follows_the_plot_and_copies_and_saves()
    {
        var cut = RenderDemo();
        cut.WaitForAssertion(() => Assert.Equal("temp_C ╲ band", cut.Find("table.pivot th").TextContent));
        Assert.Contains("Rows: temp_C · Columns: band · Values: mean(tx_power_dBm) · 675 rows", cut.Find(".tcaption").TextContent);
        var lastRow = cut.FindAll("table.pivot tr.total td").Select(td => td.TextContent).ToList();
        Assert.Equal(["All", "22.63", "22.41", "21.99", "22.87", "22.80", "22.54"], lastRow);
        ButtonWithText(cut, ".table-head .tb-btn", "Copy").Click();
        Assert.StartsWith("temp_C ╲ band\tB1\tB3", host.Clipboard);
        var csv = Path.Combine(dir.FullName, "pivot.csv");
        host.SaveAnswers.Enqueue(csv);
        ButtonWithText(cut, ".table-head .tb-btn", "Save as CSV…").Click();
        Assert.Equal(PivotFormat.Csv(state.Session!.Pivot("p1")), File.ReadAllText(csv));
        state.UpdateSpec("p1", s => s.Color = null);
        cut.WaitForAssertion(() => Assert.Equal("temp_C", cut.Find("table.pivot th").TextContent));
    }

    [Fact]
    public void Data_rows_sort_and_save_like_the_python_table_and_the_panel_collapses()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".ttab", "Data rows").Click();
        cut.WaitForAssertion(() => Assert.Equal("675 rows after filters", cut.Find(".tcaption").TextContent));
        cut.FindAll("table.rows th").First(th => th.TextContent.Trim() == "evm_pct").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("▲", cut.FindAll("table.rows th").First(th => th.TextContent.Contains("evm_pct")).TextContent.Trim()));
        var csv = Path.Combine(dir.FullName, "rows.csv");
        host.SaveAnswers.Enqueue(csv);
        ButtonWithText(cut, ".table-head .tb-btn", "Save as CSV…").Click();
        var data = state.Session!.PlotData("p1");
        var expected = TableFormat.RowsCsv(data.Dataset.Table, data.Rows);  // the data's order
        Assert.Equal(expected, ReadWhenWritten(csv, expected));
        cut.InvokeAsync(() => cut.Instance.OnKey("Ctrl+Shift+T"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".table-body")));
    }

    [Fact]
    public void Add_data_source_previews_a_csv_and_keeps_a_type_override()
    {
        var cut = RenderDemo();
        cut.FindAll(".tb-btn").First(b => b.TextContent.Contains("Add data source")).Click();
        cut.WaitForAssertion(() => Assert.Equal("Add data source", cut.Find("#src-title").TextContent));
        cut.Find("#src-csv-path").Change(Path.Combine(dir.FullName, "rf_measurements.csv"));
        cut.WaitForAssertion(() => Assert.StartsWith("Showing 8 of 2,430 rows and 10 columns.", cut.Find(".pvnote").TextContent));
        Assert.Contains("Auto-detect (comma)", cut.Find("#src-delim").TextContent);
        cut.Find("select[aria-label='Type of column temp_C']").Change("category");
        cut.WaitForAssertion(() => Assert.Equal("category", cut.Find("select[aria-label='Type of column temp_C'] option[selected]").GetAttribute("value")));
        ButtonWithText(cut, ".dialog .btn", "Add source").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, state.Project.Datasets.Count));
        var added = state.Project.Datasets[2];
        Assert.Equal(("rf_measurements.csv", "category"), (added.Name, added.Csv.ColumnTypes["temp_C"]));
        Assert.Equal("category", state.Schema(added.Id).Schema!["temp_C"].Dtype);
        Assert.Equal("Add data source rf_measurements.csv", state.Undo.UndoText);
    }

    [Fact]
    public void Add_data_source_reads_a_sqlite_table_or_query()
    {
        var cut = RenderDemo();
        cut.InvokeAsync(() => Services.GetRequiredService<AppCommands>().AddSource());
        cut.WaitForAssertion(() => ButtonWithText(cut, ".segtabs button", "SQLite database").Click());
        cut.Find("#src-db-path").Change(Path.Combine(dir.FullName, "lab_results.sqlite"));
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".tcards button"), b => b.TextContent.Contains("rf_measurements") && b.TextContent.Contains("view · 2,430 rows")));
        cut.FindAll(".tcards button").First(b => b.TextContent.Contains("runs")).Click();
        cut.WaitForAssertion(() => Assert.Contains("Table runs, opened read-only", cut.Find(".pvnote").TextContent));
        cut.FindAll(".modes input")[1].Change(true);
        cut.Find("textarea.sql").Input("SELECT band, count(*) AS n FROM rf_measurements GROUP BY band");
        cut.WaitForAssertion(() => Assert.Contains("Query result", cut.Find(".pvnote").TextContent), TimeSpan.FromSeconds(3));
        ButtonWithText(cut, ".dialog .btn", "Add source").Click();
        cut.WaitForAssertion(() => Assert.Equal(3, state.Project.Datasets.Count));
        Assert.Equal("lab_results.sqlite › query", state.Project.Datasets[2].Name);
        Assert.Equal(5, state.NRows(state.Project.Datasets[2].Id));
    }

    [Fact]
    public void A_calculated_field_previews_and_is_added_and_a_bad_one_cannot_be_saved()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".menubar .mwrap > button", "Data").Click();
        cut.FindAll(".menu-pop .mi").First(e => e.TextContent.Contains("Add calculated field")).Click();
        cut.WaitForAssertion(() => Assert.StartsWith("Add calculated field", cut.Find("#calc-title").TextContent));
        cut.Find("#calc-name").Input("p_mW");
        cut.Find("#calc-expr").Input("nope * 2");
        cut.WaitForAssertion(() => Assert.Contains("There is no field named 'nope'", cut.Find(".cpreview").TextContent), TimeSpan.FromSeconds(2));
        Assert.True(ButtonWithText(cut, ".dialog .btn", "OK").HasAttribute("disabled"));
        cut.Find("#calc-expr").Input("undb(tx_power_dBm)");
        cut.WaitForAssertion(() => Assert.Contains("number measure", cut.Find(".cpreview").TextContent), TimeSpan.FromSeconds(2));
        ButtonWithText(cut, ".dialog .btn", "OK").Click();
        cut.WaitForAssertion(() => Assert.NotNull(state.Project.Dataset("lab").Calc("p_mW")));
        Assert.Contains("p_mW", state.Schema("lab").Schema!.Keys);
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".fr .fname.calc"), e => e.TextContent.StartsWith("p_mW")));
    }

    [Fact]
    public void A_used_calculated_field_cannot_be_removed_and_double_click_edits_it()
    {
        var cut = RenderDemo();
        cut.InvokeAsync(() => state.SetCalcField("lab", null, new CalcField("p_mW", "undb(tx_power_dBm)")));
        cut.InvokeAsync(() => state.UpdateSpec("p1", s => s.Y = "p_mW"));
        var row = () => cut.FindAll(".fr").First(e => e.QuerySelector(".fname")!.TextContent.StartsWith("p_mW"));
        cut.WaitForAssertion(() => row().ContextMenu());
        cut.WaitForAssertion(() => ButtonWithText(cut, ".ctx-pop .mi", "Remove calculated field").Click());
        cut.WaitForAssertion(() => Assert.Equal("Field in use", cut.Find(".dialog h2").TextContent));
        Assert.Contains("plot “Tx power vs temperature”", cut.Find(".dialog .db").TextContent);
        ButtonWithText(cut, ".dialog .btn", "OK").Click();
        row().DoubleClick();
        cut.WaitForAssertion(() => Assert.StartsWith("Edit calculated field", cut.Find("#calc-title").TextContent));
        cut.Find("#calc-name").Input("power mW");
        cut.WaitForAssertion(() => Assert.DoesNotContain("err", cut.Find(".cpreview").InnerHtml), TimeSpan.FromSeconds(2));
        ButtonWithText(cut, ".dialog .btn", "OK").Click();
        cut.WaitForAssertion(() => Assert.Equal("power mW", state.Spec("p1")!.Y));  // the plot follows the rename
    }
}
