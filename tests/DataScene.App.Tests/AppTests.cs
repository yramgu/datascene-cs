using System.IO;
using AngleSharp.Dom;
using DataScene.App.Components;
using DataScene.App.Services;
using DataScene.Core.Projects;
using DataScene.Core.Spec;
using DataScene.Core.State;
using Microsoft.Extensions.DependencyInjection;

namespace DataScene.App.Tests;

/// <summary>A stand-in for the WPF window: scripted file-dialog answers, and a record of what the page asked.</summary>
public sealed class FakeHost : INativeHost
{
    public Func<Task>? CloseRequested { get; set; }
    public string Title { get; set; } = "";
    public Queue<string?> OpenAnswers { get; } = new();
    public Queue<string?> SaveAnswers { get; } = new();
    public List<string> Asked { get; } = [];
    public List<string?> StartDirs { get; } = [];  // where each Open / Save dialog started
    public bool Closed { get; private set; }

    public string? AskOpenFile(string title, string filter, string? startDir = null)
    {
        Asked.Add(title);
        StartDirs.Add(startDir);
        return OpenAnswers.Count > 0 ? OpenAnswers.Dequeue() : null;
    }

    public string? AskSaveFile(string title, string filter, string fileName, string? startDir = null)
    {
        Asked.Add(title);
        StartDirs.Add(startDir);
        return SaveAnswers.Count > 0 ? SaveAnswers.Dequeue() : null;
    }

    public void CloseWindow() => Closed = true;

    public void Quit(int code = 0) => Closed = true;

    public Task PrintPageToPdf(string path, int width, int height) => Task.CompletedTask;

    public string? Clipboard { get; private set; }

    public void SetClipboardText(string text) => Clipboard = text;

    public byte[]? ClipboardImage { get; private set; }

    public void SetClipboardImage(byte[] png) => ClipboardImage = png;

    public Queue<string?> FolderAnswers { get; } = new();

    public string? AskFolder(string title, string? startDir = null)
    {
        Asked.Add(title);
        return FolderAnswers.Count > 0 ? FolderAnswers.Dequeue() : null;
    }

    public List<string> OpenedFolders { get; } = [];

    public void OpenFolder(string path) => OpenedFolders.Add(path);
}

/// <summary>The whole page (Main.razor and its panels) on the demo project, driven as a user would.</summary>
public partial class AppTests : BunitContext
{
    private readonly FakeHost host = new();
    private readonly ProjectState state = new();
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("ds_app_");

    public AppTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<INativeHost>(host);
        Services.AddSingleton(state);
        Services.AddSingleton<Dialogs>();
        Services.AddSingleton<UiState>();
        Services.AddSingleton<AppCommands>();
        Services.AddSingleton<DragService>();
        Services.AddSingleton(new Settings(Path.Combine(dir.FullName, "settings.json")));
        Services.AddSingleton<Modal<object?, DatasetRef>>();
        Services.AddSingleton<Modal<CalcRequest, CalcField>>();
        Services.AddSingleton<UserPrefs>();
        Services.AddSingleton(new Autosave(Path.Combine(dir.FullName, "autosave")));
        Services.AddSingleton<PlotEngine>();
        Services.AddSingleton<Exporter>();
        Services.AddSingleton<Modal<string, ExportRequest>>();
        foreach (var f in Directory.GetFiles(AppPaths.DemoDir)) File.Copy(f, Path.Combine(dir.FullName, Path.GetFileName(f)));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) dir.Delete(true);
    }

    private string DemoCopy => Path.Combine(dir.FullName, "demo.dplot");

    private IRenderedComponent<Main> RenderDemo()
    {
        var cut = Render<Main>();
        cut.InvokeAsync(() => state.Open(DemoCopy));
        cut.WaitForAssertion(() => Assert.Equal(5, cut.FindAll(".tab").Count));
        return cut;
    }

    private static IElement ButtonWithText(IRenderedComponent<Main> cut, string selector, string text) =>
        cut.FindAll(selector).First(e => e.TextContent.Trim() == text);

    [Fact]
    public void The_demo_shows_its_plots_fields_and_settings()
    {
        var cut = RenderDemo();
        Assert.Equal("Tx power vs temperature", cut.Find(".tab.on button.t").TextContent);
        var tx = cut.FindAll(".fr").First(e => e.QuerySelector(".fname")!.TextContent == "tx_power_dBm");
        Assert.Equal("Y", tx.QuerySelector(".use")!.TextContent);
        Assert.Equal("19.39–24.51", tx.QuerySelector(".info")!.TextContent);
        Assert.Contains("m", tx.QuerySelector(".badge")!.ClassList);  // a measure: green
        Assert.Equal("temp_C", cut.Find("#well-x option[selected]").GetAttribute("value"));
        Assert.Contains("Tabs · 5 plots", cut.Find(".status").TextContent);
        Assert.StartsWith("demo.dplot — DataScene", host.Title);
    }

    [Fact]
    public void A_chart_type_click_is_one_undo_step_and_the_title_shows_unsaved_changes()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".charts button", "Bar").Click();
        Assert.Equal("bar", state.Spec("p1")!.Chart);
        cut.WaitForAssertion(() => Assert.StartsWith("• demo.dplot", host.Title));
        Assert.Contains("Unsaved changes", cut.Find(".status").TextContent);
        cut.InvokeAsync(() => cut.Instance.OnKey("Ctrl+Z"));
        Assert.Equal("line", state.Spec("p1")!.Chart);
        cut.WaitForAssertion(() => Assert.StartsWith("demo.dplot", host.Title));
    }

    [Fact]
    public void More_opens_every_chart_type_and_shows_the_one_picked()
    {
        var cut = RenderDemo();
        Assert.Equal(["Scatter", "Bar", "Contour", "Line", "More"], cut.FindAll(".charts button").Select(b => b.TextContent.Trim()));
        ButtonWithText(cut, ".charts button", "More").Click();
        Assert.Equal(["Scatter", "Bar", "Contour", "Line", "Box", "Heatmap", "Parallel"],
                     cut.FindAll(".chart-picker .picker-grid button b").Select(b => b.TextContent));
        Assert.Equal("Line", cut.Find(".picker-grid button.on b").TextContent);  // the plot's type
        cut.FindAll(".picker-grid button").First(b => b.QuerySelector("b")!.TextContent == "Heatmap").Click();
        Assert.Equal("heatmap", state.Spec("p1")!.Chart);
        Assert.Empty(cut.FindAll(".chart-picker"));
        var more = cut.Find(".charts button.more");
        Assert.Contains("on", more.ClassList);
        Assert.Equal("Heatmap…", more.TextContent.Trim());
        Assert.Equal("Rows", cut.Find("label[for=well-color]").TextContent);

        more.Click();  // Esc closes without a change
        cut.InvokeAsync(() => cut.Instance.OnKey("Escape"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".chart-picker")));
        Assert.Equal("heatmap", state.Spec("p1")!.Chart);

        ButtonWithText(cut, ".charts button", "Contour").Click();
        Assert.Equal("contour", state.Spec("p1")!.Chart);
        Assert.Equal("More", cut.Find(".charts button.more").TextContent.Trim());
        Assert.True(cut.Find("#well-facet").HasAttribute("disabled"));
    }

    [Fact]
    public void Parallel_coordinates_take_axes_and_a_value_instead_of_x_color_and_facet()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".charts button", "More").Click();
        cut.FindAll(".picker-grid button").First(b => b.QuerySelector("b")!.TextContent == "Parallel").Click();
        Assert.Equal("parcoords", state.Spec("p1")!.Chart);
        Assert.Equal("Parallel…", cut.Find(".charts button.more").TextContent.Trim());
        Assert.Empty(cut.FindAll("#well-x"));
        Assert.Empty(cut.FindAll("#well-color"));
        Assert.Empty(cut.FindAll("#well-facet"));
        Assert.Equal("Value", cut.Find("label[for=well-y]").TextContent);
        Assert.False(cut.Find("#colormap").HasAttribute("disabled"));

        cut.Find("#well-axes").Click();
        var fields = cut.FindAll(".hover-menu .mi .label").Select(e => e.TextContent).ToList();
        cut.FindAll(".hover-menu .mi")[1].Click();
        cut.FindAll(".hover-menu .mi")[0].Click();
        Assert.Equal([fields[1], fields[0]], state.Spec("p1")!.Axes);  // in the order ticked
        Assert.DoesNotContain(cut.FindAll("button"), b => b.TextContent == "Clear selection");

        state.UpdateSpec("p1", s => s.Brushes = [new Brush { Field = fields[0], Values = [] }]);
        cut.FindAll(".hover-menu .mi").First(b => b.TextContent.Contains(fields[0])).Click();  // unticking drops its brush
        Assert.Equal([fields[1]], state.Spec("p1")!.Axes);
        Assert.Empty(state.Spec("p1")!.Brushes);
    }

    [Fact]
    public void The_colour_map_is_offered_for_heatmap_and_contour_only()
    {
        var cut = RenderDemo();
        Assert.True(cut.Find("#colormap").HasAttribute("disabled"));  // p1 is a line chart
        ButtonWithText(cut, ".charts button", "Contour").Click();
        Assert.False(cut.Find("#colormap").HasAttribute("disabled"));
        Assert.Equal(["Blues", "viridis", "hot_r", "jet", "RdBu_r"], cut.FindAll("#colormap option").Select(o => o.TextContent));
        cut.Find("#colormap").Change("hot_r");
        Assert.Equal("hot_r", state.Spec("p1")!.Style.Colormap);
        Assert.StartsWith("background: linear-gradient(to right, #ffffff 0%, #ffff00 25.3968%",
                          cut.Find(".cmap-bar").GetAttribute("style"));
    }

    [Fact]
    public void Fields_dropped_on_a_slot_replace_it_and_a_text_field_is_refused_on_y()
    {
        var cut = RenderDemo();
        var drag = Services.GetRequiredService<DragService>();
        var band = cut.FindAll(".fr").First(e => e.QuerySelector(".fname")!.TextContent == "band");
        Assert.Equal("field", band.GetAttribute("data-drag"));
        cut.InvokeAsync(() => drag.StartField(band.GetAttribute("data-ds")!, band.GetAttribute("data-field")!));
        cut.WaitForAssertion(() => Assert.Contains("accepts", cut.Find("[data-drop='slot:x']").ClassList));
        Assert.DoesNotContain("accepts", cut.Find("[data-drop='slot:y']").ClassList);  // Y takes numbers only
        Assert.Contains("dragging", cut.Find(".shell").ClassList);
        cut.InvokeAsync(() => drag.Drop("slot:y"));
        Assert.Equal("tx_power_dBm", state.Spec("p1")!.Y);
        cut.InvokeAsync(() => drag.StartField("lab", "band"));
        cut.InvokeAsync(() => drag.Drop("slot:x"));
        Assert.Equal("band", state.Spec("p1")!.X);
        Assert.Equal("Set X", state.Undo.UndoText);
        cut.InvokeAsync(() => drag.StartField("csv", "band"));  // a field of another dataset
        cut.WaitForAssertion(() => Assert.DoesNotContain("accepts", cut.Find("[data-drop='slot:color']").ClassList));
        cut.InvokeAsync(() => drag.Drop("slot:color"));
        Assert.Equal("band", state.Spec("p1")!.Color);  // unchanged: it was band already, and the drop was refused
        cut.WaitForAssertion(() => Assert.DoesNotContain("dragging", cut.Find(".shell").ClassList));
    }

    [Fact]
    public void A_tab_dropped_on_another_takes_its_place()
    {
        var cut = RenderDemo();
        var drag = Services.GetRequiredService<DragService>();
        cut.InvokeAsync(() => drag.StartTab(0));
        cut.WaitForAssertion(() => Assert.Contains("accepts", cut.Find("[data-drop='tab:2']").ClassList));
        cut.InvokeAsync(() => drag.Drop("tab:2"));
        Assert.Equal(["p2", "p3", "p1", "p4", "p5"], state.PlotIds());
        cut.WaitForAssertion(() => Assert.Equal("Tx power vs temperature", cut.FindAll(".tab button.t")[2].TextContent));
    }

    [Fact]
    public void A_dropdown_sets_a_field()
    {
        var cut = RenderDemo();
        cut.Find("#well-color").Change("channel");
        Assert.Equal("channel", state.Spec("p1")!.Color);
        cut.Find("#well-facet").Change("vbat_V");
        Assert.Equal("vbat_V", state.Spec("p1")!.Facet);
        cut.Find("#well-facet").Change("");
        Assert.Null(state.Spec("p1")!.Facet);
    }

    [Fact]
    public void Deleting_a_tab_asks_first()
    {
        var cut = RenderDemo();
        cut.Find(".tab .x").Click();
        cut.WaitForAssertion(() => Assert.Equal("Delete plot", cut.Find(".dialog h2").TextContent));
        ButtonWithText(cut, ".dialog .btn", "Cancel").Click();
        Assert.Equal(5, state.PlotIds().Count);
        cut.Find(".tab .x").Click();
        cut.WaitForAssertion(() => ButtonWithText(cut, ".dialog .btn", "Delete").Click());
        cut.WaitForAssertion(() => Assert.Equal(4, cut.FindAll(".tab").Count));
        Assert.DoesNotContain("p1", state.PlotIds());
    }

    [Fact]
    public void F2_renames_the_active_plot()
    {
        var cut = RenderDemo();
        cut.InvokeAsync(() => cut.Instance.OnKey("F2"));
        cut.WaitForAssertion(() => cut.Find("#dlg-input").Input("Power at temperature"));
        ButtonWithText(cut, ".dialog .btn", "Rename").Click();
        cut.WaitForAssertion(() => Assert.Equal("Power at temperature", cut.Find(".tab.on button.t").TextContent));
        Assert.Equal("Rename plot", state.Undo.UndoText);
    }

    [Fact]
    public void New_project_with_unsaved_changes_asks_and_discard_starts_empty()
    {
        var cut = RenderDemo();
        state.UpdateSpec("p1", s => s.Title = "changed");
        ButtonWithText(cut, ".menubar .mwrap > button", "File").Click();
        cut.FindAll(".menu-pop .mi").First(e => e.TextContent.Contains("New project")).Click();
        cut.WaitForAssertion(() => Assert.Equal("Unsaved changes", cut.Find(".dialog h2").TextContent));
        ButtonWithText(cut, ".dialog .btn", "Discard").Click();
        cut.WaitForAssertion(() => Assert.Contains("Add a data source to start", cut.Find(".plot-empty").TextContent));
        Assert.Empty(state.Project.Plots);
        Assert.StartsWith("Untitled", host.Title);
    }

    [Fact]
    public void Grid_layout_link_switch_and_the_cross_filter_chip()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".seg button", "Grid").Click();
        Assert.Equal("grid", state.Project.Layout);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".tab")));
        Assert.Contains("Grid · 5 plots", cut.Find(".status").TextContent);
        cut.FindAll(".tb-btn").First(e => e.TextContent.Contains("Link plots")).Click();
        Assert.True(state.Project.Linked);
        cut.InvokeAsync(() => state.SetCross(new CrossFilter("p2", "lab", "band", "B7")));
        cut.WaitForAssertion(() => Assert.Contains("Linked: band = B7", cut.Find(".chip").TextContent));
        cut.Find(".chip button").Click();
        Assert.Null(state.Cross);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".chip")));
    }

    [Fact]
    public void Saving_the_bundled_demo_asks_where_to_put_a_copy()
    {
        var cut = Render<Main>();
        ButtonWithText(cut, ".menubar .mwrap > button", "File").Click();
        cut.FindAll(".menu-pop .mi").First(e => e.TextContent.Contains("Open demo project")).Click();
        cut.WaitForAssertion(() => Assert.Equal(5, cut.FindAll(".tab").Count));
        var copy = Path.Combine(dir.FullName, "mine.dplot");
        host.SaveAnswers.Enqueue(copy);
        cut.InvokeAsync(() => cut.Instance.OnKey("Ctrl+S"));
        cut.WaitForAssertion(() => Assert.Equal(copy, state.Path));
        Assert.Contains("Save project", host.Asked);
        Assert.True(File.Exists(copy));
        Assert.Contains("\"path\": \"", File.ReadAllText(copy));  // dataset paths saved relative or absolute, never broken
        Assert.Equal(5, Session.Open(copy).Project.Plots.Count);
    }

    [Fact]
    public void Removing_a_used_source_from_its_menu_is_refused()
    {
        var cut = RenderDemo();
        cut.FindAll(".src-row").First(e => e.TextContent.Contains("rf_measurements.csv")).ContextMenu();
        cut.WaitForAssertion(() => ButtonWithText(cut, ".ctx-pop .mi", "Remove this source").Click());
        cut.WaitForAssertion(() => Assert.Equal("Source in use", cut.Find(".dialog h2").TextContent));
        Assert.Equal(2, state.Project.Datasets.Count);
    }

    [Fact]
    public void Closing_with_unsaved_changes_asks_and_cancel_keeps_the_window()
    {
        var cut = RenderDemo();
        state.UpdateSpec("p1", s => s.Chart = "bar");
        cut.InvokeAsync(() => host.CloseRequested!());
        cut.WaitForAssertion(() => ButtonWithText(cut, ".dialog .btn", "Cancel").Click());
        Assert.False(host.Closed);
        cut.InvokeAsync(() => host.CloseRequested!());
        cut.WaitForAssertion(() => ButtonWithText(cut, ".dialog .btn", "Discard").Click());
        cut.WaitForAssertion(() => Assert.True(host.Closed));
    }

    [Fact]
    public void Style_options_and_axis_titles_change_the_plot()
    {
        var cut = RenderDemo();
        cut.FindAll(".check").First(e => e.TextContent.Contains("Logarithmic Y axis")).QuerySelector("input")!.Change(true);
        Assert.True(state.Spec("p1")!.Style.LogY);
        cut.Find("#x-title").Change("Temperature (°C)");
        Assert.Equal("Temperature (°C)", state.Spec("p1")!.Style.XTitle);
        cut.Find("#x-title").Change("  ");
        Assert.Null(state.Spec("p1")!.Style.XTitle);  // empty = automatic
        cut.Find("#legend-pos").Change("bottom");
        Assert.Equal("bottom", state.Spec("p1")!.Style.LegendPos);
        var markers = cut.FindAll(".check").First(e => e.TextContent.Contains("Connect points"));
        Assert.True(markers.QuerySelector("input")!.HasAttribute("disabled"));  // a line chart: scatter-only option off
    }
}
