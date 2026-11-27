using System.IO;
using DataScene.App.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DataScene.App.Tests;

/// <summary>Hover fields in Plot settings, and where the Open dialogs start (this session only).</summary>
public partial class AppTests
{
    /// <summary>A file the page writes in the background: its text once it matches (or what is there after 10 s).</summary>
    private static string ReadWhenWritten(string path, string expected)
    {
        string? text = null;
        SpinWait.SpinUntil(() =>
        {
            try
            {
                text = File.ReadAllText(path);
            }
            catch (IOException)
            {
                return false;
            }
            return text == expected;
        }, 10_000);
        return text ?? "";
    }

    private static List<string> HoverItems(IRenderedComponent<Components.Main> cut) =>
        cut.FindAll(".hover-menu .mi[role=menuitemcheckbox] .label").Select(e => e.TextContent).ToList();

    private static void ClickHoverItem(IRenderedComponent<Components.Main> cut, string label) =>
        cut.FindAll(".hover-menu .mi").First(e => e.QuerySelector(".label")!.TextContent == label).Click();

    [Fact]
    public void Hover_fields_are_ticked_in_a_list_that_stays_open_and_keeps_the_dataset_order()
    {
        var cut = RenderDemo();
        Assert.Equal("—", cut.Find("#well-hover .txt").TextContent);
        cut.Find("#well-hover").Click();
        var fields = state.Schema(state.Spec("p1")!.Dataset).Schema!.Keys.ToList();
        Assert.Equal(fields, HoverItems(cut));
        ClickHoverItem(cut, "vbat_V");
        ClickHoverItem(cut, "board_id");  // the list stays open for the next tick
        var expected = fields.Where(f => f is "vbat_V" or "board_id").ToList();
        Assert.Equal(expected, state.Spec("p1")!.Hover);
        Assert.Equal(string.Join(", ", expected), cut.Find("#well-hover .txt").TextContent);
        Assert.Equal(["✓", "✓"], cut.FindAll(".hover-menu .mi .check").Select(e => e.TextContent).Where(s => s.Length > 0).ToList());
        Assert.Equal("Change hover fields", state.Undo.UndoText);
        ClickHoverItem(cut, "vbat_V");
        Assert.Equal(["board_id"], state.Spec("p1")!.Hover);
        ClickHoverItem(cut, "Clear");
        Assert.Empty(state.Spec("p1")!.Hover);
        Assert.Empty(cut.FindAll(".hover-menu"));
    }

    [Fact]
    public void A_hover_field_no_longer_in_the_data_stays_listed_as_missing_until_unticked()
    {
        var cut = RenderDemo();
        cut.InvokeAsync(() => state.UpdateSpec("p1", s => s.Hover = ["board_id", "gone"]));
        cut.Find("#well-hover").Click();
        Assert.Equal("gone (missing)", HoverItems(cut).Last());
        ClickHoverItem(cut, "gone (missing)");
        Assert.Equal(["board_id"], state.Spec("p1")!.Hover);
    }

    [Fact]
    public void Open_dialogs_start_in_the_app_folder_then_where_the_last_file_was_picked_this_session_only()
    {
        var cut = RenderDemo();
        var cmd = Services.GetRequiredService<AppCommands>();
        var settings = Services.GetRequiredService<Settings>();
        var sub = Directory.CreateDirectory(Path.Combine(dir.FullName, "sub")).FullName;
        File.Copy(DemoCopy, Path.Combine(sub, "demo.dplot"));
        host.OpenAnswers.Enqueue(Path.Combine(sub, "demo.dplot"));
        cut.InvokeAsync(cmd.OpenProject).Wait();
        Assert.Equal(AppPaths.AppDir, host.StartDirs[^1]);
        cut.InvokeAsync(cmd.AddSource);
        cut.WaitForAssertion(() => Assert.Equal("Add data source", cut.Find("#src-title").TextContent));
        host.OpenAnswers.Enqueue(Path.Combine(dir.FullName, "rf_measurements.csv"));
        ButtonWithText(cut, ".dialog button", "Browse…").Click();
        Assert.Equal(sub, host.StartDirs[^1]);  // the data dialog shares the folder of the project just opened
        host.OpenAnswers.Enqueue(null);
        cut.InvokeAsync(cmd.OpenProject).Wait();
        Assert.Equal(dir.FullName, host.StartDirs[^1]);  // ... and picking the CSV moved it
        var saved = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir.FullName, "settings.json")))!.AsObject();
        Assert.Equal(["recent"], saved.Select(kv => kv.Key).ToList());  // only Open recent, no folder
        var nextSession = new Settings(Path.Combine(dir.FullName, "settings.json"));
        Assert.Equal(AppPaths.AppDir, nextSession.OpenDir());  // nothing is kept for the next session
        settings.RememberOpened(Path.Combine(dir.FullName, "gone", "x.csv"));
        Assert.Equal(AppPaths.AppDir, settings.OpenDir());  // a folder that no longer exists: the app folder
    }
}
