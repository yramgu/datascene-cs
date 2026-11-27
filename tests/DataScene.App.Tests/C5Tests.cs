using System.IO;
using DataScene.App.Services;
using DataScene.Core.State;
using Microsoft.Extensions.DependencyInjection;

namespace DataScene.App.Tests;

/// <summary>Phase C5: export, copy as image, style templates, autosave and restore, recent files.</summary>
public partial class AppTests
{
    // A 1×1 PNG, what the page's Plotly.toImage returns for a PNG here.
    private const string PngUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private IRenderedComponent<Components.Main> OpenExport(IRenderedComponent<Components.Main> cut, string key = "Ctrl+E")
    {
        cut.InvokeAsync(() => cut.Instance.OnKey(key));
        cut.WaitForAssertion(() => Assert.Equal("Export", cut.Find("#exp-title").TextContent));
        return cut;
    }

    private static void Choose(IRenderedComponent<Components.Main> cut, string scopeLabel) =>
        cut.FindAll(".scope-card").First(c => c.TextContent.Contains(scopeLabel)).QuerySelector("input")!.Change(true);

    [Fact]
    public void Export_the_active_plot_as_html_remembers_the_options_and_offers_the_folder()
    {
        var cut = OpenExport(RenderDemo());
        ButtonWithText(cut, ".fmts button", "HTML").Click();
        cut.FindAll("input[name='exp-js']")[1].Change(true);  // CDN
        Assert.EndsWith("tx_power_vs_temperature.html", cut.Find("#exp-path").GetAttribute("value"));
        var target = Path.Combine(dir.FullName, "out", "p1.html");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        cut.Find("#exp-path").Change(target);
        ButtonWithText(cut, ".dialog .btn", "Export").Click();
        cut.WaitForAssertion(() => Assert.Contains("Exported 1 file to", cut.Find(".dialog .db").TextContent));
        Assert.Contains("https://cdn.plot.ly/plotly-4.1.1.min.js", File.ReadAllText(target));
        ButtonWithText(cut, ".dialog .btn", "Open folder").Click();
        Assert.Equal([Path.GetDirectoryName(target)!], host.OpenedFolders);
        var prefs = Services.GetRequiredService<UserPrefs>();
        Assert.Equal(("html", "cdn"), (prefs.GetString("export_format", ""), prefs.GetString("export_plotlyjs", "")));
    }

    [Fact]
    public void Export_all_plots_writes_one_file_each_and_images_come_from_the_page()
    {
        JSInterop.Setup<string>("ds.toImage", _ => true).SetResult(PngUrl);
        var cut = OpenExport(RenderDemo());
        Choose(cut, "All plots");
        ButtonWithText(cut, ".fmts button", "PNG").Click();
        cut.WaitForAssertion(() => Assert.Contains("Output: 2,400 × 1,200 pixels", cut.Find(".exp .hint").TextContent));
        var folder = Path.Combine(dir.FullName, "plots");
        cut.Find("#exp-path").Change(folder);
        ButtonWithText(cut, ".dialog .btn", "Export").Click();
        cut.WaitForAssertion(() => Assert.Contains("Exported 5 files to", cut.Find(".dialog .db").TextContent));
        Assert.Equal(["p1_tx_power_vs_temperature.png", "p2_supply_current_by_band.png", "p3_evm_spread_per_band.png",
                      "p4_tx_power_vs_current_csv_source.png", "p5_fail_count_by_board_and_band.png"],
                     Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        Assert.Equal(Convert.FromBase64String(PngUrl[22..]), File.ReadAllBytes(Path.Combine(folder, "p1_tx_power_vs_temperature.png")));
    }

    [Fact]
    public void A_report_has_every_plot_and_its_tables_and_failures_are_listed()
    {
        var cut = OpenExport(RenderDemo(), "Ctrl+Shift+E");
        Choose(cut, "Report");
        Assert.True(ButtonWithText(cut, ".fmts button", "PNG").HasAttribute("disabled"));  // a report is HTML
        var report = Path.Combine(dir.FullName, "report.html");
        cut.Find("#exp-path").Change(report);
        ButtonWithText(cut, ".dialog .btn", "Export").Click();
        cut.WaitForAssertion(() => Assert.Contains("Exported 1 file to", cut.Find(".dialog .db").TextContent));
        var html = File.ReadAllText(report);
        Assert.Equal(5, html.Split("<section>").Length - 1);
        Assert.Contains("<table class=\"dataframe\">", html);  // tables on by default
        ButtonWithText(cut, ".dialog .btn", "OK").Click();

        state.UpdateSpec("p2", s => s.X = null);  // a plot that can't be drawn
        cut = OpenExport(cut);
        Choose(cut, "All plots");
        ButtonWithText(cut, ".fmts button", "HTML").Click();
        cut.Find("#exp-path").Change(Path.Combine(dir.FullName, "some"));
        ButtonWithText(cut, ".dialog .btn", "Export").Click();
        cut.WaitForAssertion(() => Assert.Contains("4 file(s) written, 1 failed", cut.Find(".dialog .db").TextContent));
        Assert.Contains("p2_supply_current_by_band.html: Choose a field for X", cut.Find(".dialog .db").TextContent);
    }

    [Fact]
    public void Copy_plot_as_image_puts_a_png_on_the_clipboard()
    {
        JSInterop.Setup<string>("ds.toImage", _ => true).SetResult(PngUrl);
        var cut = RenderDemo();
        cut.InvokeAsync(() => cut.Instance.OnKey("Ctrl+Shift+C"));
        cut.WaitForAssertion(() => Assert.NotNull(host.ClipboardImage));
        Assert.Equal(Convert.FromBase64String(PngUrl[22..]), host.ClipboardImage);
        var call = JSInterop.Invocations["ds.toImage"].Last();
        Assert.Equal(("png", 1200, 600, 2.0), ((string)call.Arguments[1]!, (int)call.Arguments[2]!, (int)call.Arguments[3]!, (double)call.Arguments[4]!));
    }

    [Fact]
    public void Templates_apply_save_set_the_default_for_new_plots_and_delete()
    {
        var cut = RenderDemo();
        cut.Find("#style-template").Change("Presentation");
        Assert.Equal((16, "right", false), (state.Spec("p1")!.Style.FontSize, state.Spec("p1")!.Style.LegendPos, state.Spec("p1")!.Style.Gridlines));
        Assert.Equal("Apply style “Presentation”", state.Undo.UndoText);
        cut.Find("#font-size").Change("18");
        cut.WaitForAssertion(() => Assert.Equal("(custom)", cut.Find("#style-template option[selected]").TextContent));
        cut.Find(".tplrow .more").Click();
        cut.FindAll(".tpl-menu .mi").First(m => m.TextContent.Contains("Save this style")).Click();
        cut.WaitForAssertion(() => cut.Find("#dlg-input").Input("Big"));
        ButtonWithText(cut, ".dialog .btn", "Save").Click();
        cut.WaitForAssertion(() => Assert.Equal("Big", cut.Find("#style-template option[selected]").TextContent));
        cut.Find(".tplrow .more").Click();
        cut.WaitForAssertion(() => Assert.Contains(cut.FindAll(".tpl-menu .mi"), m => m.TextContent.Trim().EndsWith("Big")));
        cut.FindAll(".tpl-menu .mi").First(m => m.TextContent.Trim().EndsWith("Big") && !m.TextContent.Contains("Delete")).Click();
        var pid = state.AddPlot("lab")!;
        Assert.Equal(18, state.Spec(pid)!.Style.FontSize);  // new plots use "Big"
        cut.Find(".tplrow .more").Click();
        cut.FindAll(".tpl-menu .mi").First(m => m.TextContent.Contains("Apply this style to all plots")).Click();
        Assert.All(state.PlotIds(), p => Assert.Equal(18, state.Spec(p)!.Style.FontSize));
        cut.Find(".tplrow .more").Click();
        cut.FindAll(".tpl-menu .mi").First(m => m.TextContent.Contains("Delete template “Big”")).Click();
        cut.WaitForAssertion(() => ButtonWithText(cut, ".dialog .btn", "Delete").Click());
        var prefs = Services.GetRequiredService<UserPrefs>();
        Assert.DoesNotContain("Big", prefs.AllTemplates().Keys);
        Assert.Equal(StyleTemplates.Default, prefs.DefaultTemplate());
    }

    [Fact]
    public void Autosave_restores_unsaved_changes_when_the_project_is_opened_again()
    {
        var cut = RenderDemo();
        var cmd = Services.GetRequiredService<AppCommands>();
        cut.InvokeAsync(() => state.UpdateSpec("p1", s => s.Title = "Changed and not saved"));
        cut.InvokeAsync(cmd.AutosaveNow);
        var auto = Services.GetRequiredService<Autosave>();
        Assert.True(File.Exists(auto.FileFor(DemoCopy)));
        cut.InvokeAsync(() => state.New());  // as if the app had closed without saving
        cut.InvokeAsync(() => cmd.OpenPath(DemoCopy));
        cut.WaitForAssertion(() => Assert.Equal("Restore unsaved changes", cut.Find(".dialog h2").TextContent));
        Assert.Contains("unsaved changes to “demo.dplot”", cut.Find(".dialog .db").TextContent);
        ButtonWithText(cut, ".dialog .btn", "Restore").Click();
        cut.WaitForAssertion(() => Assert.Equal("Changed and not saved", state.Spec("p1")!.Title));
        Assert.True(state.Dirty);
        Assert.Equal(DemoCopy, state.Path);
        host.SaveAnswers.Enqueue(DemoCopy);
        cut.InvokeAsync(() => cut.Instance.OnKey("Ctrl+S"));
        cut.WaitForAssertion(() => Assert.False(File.Exists(auto.FileFor(DemoCopy))));  // saving removes it
    }

    [Fact]
    public void Recent_files_list_opened_projects_and_forget_missing_ones()
    {
        var cut = RenderDemo();
        var cmd = Services.GetRequiredService<AppCommands>();
        cut.InvokeAsync(() => cmd.OpenPath(DemoCopy));
        var gone = Path.Combine(dir.FullName, "gone.dplot");
        File.Copy(DemoCopy, gone);
        cut.InvokeAsync(() => cmd.OpenPath(gone));
        File.Delete(gone);
        ButtonWithText(cut, ".menubar .mwrap > button", "File").Click();
        cut.FindAll(".menu-pop .mi").First(m => m.TextContent.Contains("Open recent")).Click();
        var entries = cut.FindAll(".menu-pop.sub .mi").Select(m => m.TextContent.Trim()).ToList();
        Assert.Equal([gone, DemoCopy, "Clear list"], entries.Select(e => e.TrimStart('✓')).ToList());
        cut.FindAll(".menu-pop.sub .mi")[0].Click();
        cut.WaitForAssertion(() => Assert.Contains("no longer exists", cut.Find(".dialog .db").TextContent));
        Assert.Equal([DemoCopy], Services.GetRequiredService<UserPrefs>().RecentFiles());
    }

    [Fact]
    public void Undo_history_lists_every_step()
    {
        var cut = RenderDemo();
        state.UpdateSpec("p1", s => s.Chart = "bar");
        state.SetLayout("grid");
        cut.InvokeAsync(() => Services.GetRequiredService<AppCommands>().UndoHistory());
        cut.WaitForAssertion(() => Assert.Equal("Undo history", cut.Find(".dialog h2").TextContent));
        Assert.Contains("Change chart type", cut.Find(".dialog .db").TextContent);
        Assert.Contains("▶ Change layout", cut.Find(".dialog .db").TextContent);
    }
}

public partial class AppTests
{
    [Fact]
    public void About_shows_the_app_icon_and_version()
    {
        var cut = RenderDemo();
        ButtonWithText(cut, ".menubar .mwrap > button", "Help").Click();
        cut.FindAll(".menu-pop .mi").First(m => m.TextContent.Contains("About DataScene")).Click();
        cut.WaitForAssertion(() => Assert.Equal("app_icon.png", cut.Find(".dialog .about img").GetAttribute("src")));
        Assert.Equal($"DataScene {AppCommands.Version}", cut.Find(".dialog .about .heading").TextContent);
    }
}
