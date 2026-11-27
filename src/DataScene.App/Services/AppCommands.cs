using System.IO;
using System.Reflection;
using DataScene.Core.Spec;
using DataScene.Core.State;

namespace DataScene.App.Services;

/// <summary>
/// Everything the menus, the toolbar and the keyboard can do (Python ui/main_window.py actions). Each command
/// goes through <see cref="ProjectState"/>; dialogs are in-page, file pickers native.
/// </summary>
public sealed class AppCommands(ProjectState state, INativeHost host, Dialogs dialogs, UiState ui,
                                Modal<object?, DatasetRef> sourceDialog, Modal<CalcRequest, CalcField> calcDialog,
                                Modal<string, ExportRequest> exportDialog, Exporter exporter, PlotEngine engine,
                                Autosave autosave, UserPrefs prefs, Settings settings)
{
    private const int ImageWidth = 1200, ImageHeight = 600;  // copy as image (the Export dialog has its own size)

    public static string Version { get; } =
        Assembly.GetExecutingAssembly().GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0";

    public bool HasProject => state.Session is not null;
    public bool HasData => HasProject && state.Project.Datasets.Count > 0;
    public bool HasPlot => HasProject && state.Project.Plots.Count > 0;

    public void UpdateTitle()
    {
        var name = state.Path is { } p ? Path.GetFileName(p) : "Untitled";
        host.Title = $"{(state.Dirty ? "• " : "")}{name} — DataScene {Version}";
    }

    // ---- project files ----

    /// <summary>Where Save as starts: the project's own folder, else where the Open dialogs start.</summary>
    private string SaveDir() =>
        state.Path is { } p && !AppPaths.IsDemo(p) ? Path.GetDirectoryName(p)! : settings.OpenDir();

    /// <summary>True when it is fine to discard the current project (asks to save unsaved changes).</summary>
    public async Task<bool> MaybeSave()
    {
        if (!HasProject || !state.Dirty) return true;
        var answer = await dialogs.Ask("Unsaved changes", "Save the changes to this project first?",
                                       ["Cancel", "Discard", "Save"], "Save");
        switch (answer)
        {
            case "Save":
                return await Save();
            case "Discard":
                autosave.Remove(state.Path);
                return true;
            default:
                return false;
        }
    }

    public async Task NewProject()
    {
        if (!await MaybeSave()) return;
        state.New();
        await OfferRestore(null);
    }

    public async Task OpenProject()
    {
        if (!await MaybeSave()) return;
        if (host.AskOpenFile("Open project", NativeHost.ProjectFilter, settings.OpenDir()) is not { } path) return;
        settings.RememberOpened(path);
        await OpenPath(path);
    }

    public async Task OpenDemo()
    {
        if (await MaybeSave()) await OpenPath(AppPaths.DemoProject);
    }

    /// <summary>Open a project; remember it in Open recent; offer newer autosaved changes.</summary>
    public async Task<bool> OpenPath(string path, bool quiet = false)
    {
        try
        {
            state.Open(path);
        }
        catch (Exception ex)
        {
            if (!quiet) await dialogs.Inform("Open project", $"Could not open {path}:\n\n{ex.Message}");
            return false;
        }
        if (!AppPaths.IsDemo(path)) prefs.AddRecent(path);
        if (!quiet) await OfferRestore(path);
        return true;
    }

    public async Task OpenRecent(string path)
    {
        if (!File.Exists(path))
        {
            prefs.RemoveRecent(path);
            await dialogs.Inform("Open recent", $"{path}\n\nThis file no longer exists. It has been removed from the list.");
            return;
        }
        if (await MaybeSave()) await OpenPath(path);
    }

    /// <summary>Unsaved changes to this project (or untitled work) from last time, autosaved: restore them?</summary>
    public async Task OfferRestore(string? path)
    {
        if (autosave.Find(path) is not { } found) return;
        var what = path is not null ? $"“{Path.GetFileName(path)}”" : "an untitled project";
        var answer = await dialogs.Ask("Restore unsaved changes",
            $"There are unsaved changes to {what} from {found.SavedAt:yyyy-MM-dd HH:mm}, autosaved before the app closed.\n\nRestore them?",
            ["No", "Restore"], "Restore");
        if (answer == "Restore")
        {
            try
            {
                state.Restore(found.Project, path);
                UpdateTitle();
                return;
            }
            catch (Exception ex)
            {
                await dialogs.Inform("Restore", $"The autosaved changes could not be restored:\n\n{ex.Message}");
            }
        }
        autosave.Remove(path);
    }

    /// <summary>Called every minute: write the unsaved project to the autosave folder (best effort).</summary>
    public void AutosaveNow()
    {
        if (!HasProject || !state.Dirty) return;
        try
        {
            autosave.Write(state.Session!);
            ui.ShowMessage("Autosaved", 2000);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the next tick tries again
        }
    }

    public async Task<bool> Save()
    {
        // The bundled demo is never overwritten: saving it asks where to put a copy.
        if (state.Path is null || AppPaths.IsDemo(state.Path)) return await SaveAs();
        return await SaveTo(null);
    }

    public async Task<bool> SaveAs()
    {
        var name = state.Path is { } p ? Path.GetFileName(p) : "project.dplot";
        var path = host.AskSaveFile("Save project", NativeHost.ProjectFilter, name, SaveDir());
        return path is not null && await SaveTo(path);
    }

    private async Task<bool> SaveTo(string? path)
    {
        var before = state.Path;
        try
        {
            state.Save(path);
        }
        catch (Exception ex)
        {
            await dialogs.Inform("Save project", $"Could not save the project:\n\n{ex.Message}");
            return false;
        }
        autosave.Remove(before);
        autosave.Remove(state.Path);
        prefs.AddRecent(state.Path!);
        UpdateTitle();
        ui.ShowMessage($"Saved {state.Path}");
        return true;
    }

    /// <summary>The window's close button: ask about unsaved changes, then close.</summary>
    public async Task CloseWindow()
    {
        if (await MaybeSave()) host.CloseWindow();
    }

    // ---- export ----

    /// <summary>The Export dialog ("plot", "all" or "report"), then the export and its summary.</summary>
    public async Task Export(string scope = "plot")
    {
        if (!HasPlot || state.Spec() is null) return;
        if (await exportDialog.Show(scope) is not { } req) return;
        var result = await exporter.Run(req);
        var folder = req.Scope == "all" ? req.Target : Path.GetDirectoryName(req.Target)!;
        var n = result.Written.Count;
        if (result.Failed.Count > 0)
        {
            var lines = string.Join("\n", result.Failed.Select(f => $"• {Path.GetFileName(f.Path)}: {f.Error}"));
            ui.ShowMessage($"{n} file(s) written, {result.Failed.Count} failed", 8000);
            await dialogs.Inform("Export", $"{n} file(s) written, {result.Failed.Count} failed:\n\n{lines}");
            return;
        }
        var what = $"Exported {n} file{(n != 1 ? "s" : "")} to";
        ui.ShowMessage($"{what} {folder}", 8000);
        if (await dialogs.Ask("Export", $"{what}\n{folder}", ["Open folder", "OK"], "OK") == "Open folder") host.OpenFolder(folder);
    }

    /// <summary>The active plot as a PNG on the clipboard (full-size style, 2× for sharp pasting).</summary>
    public async Task CopyPlotImage()
    {
        if (state.Spec() is not { } spec) return;
        try
        {
            var fig = state.Session!.Figure(spec.Id);
            host.SetClipboardImage(await engine.Png(spec.Id, ImageWidth, ImageHeight, 2, fig));
            ui.ShowMessage("Plot copied to the clipboard", 4000);
        }
        catch (Exception ex)
        {
            ui.ShowMessage($"Can't copy the plot: {ex.Message.Split("; ")[0]}", 8000);
        }
    }

    /// <summary>Edit › Undo history: every step, oldest first, and where the project is now.</summary>
    public Task UndoHistory()
    {
        var steps = state.Undo.History;
        var lines = new List<string> { (state.Undo.Index == 0 ? "▶ " : "   ") + "Opened project" };
        lines.AddRange(steps.Select((s, i) => (i + 1 == state.Undo.Index ? "▶ " : "   ") + s));
        return dialogs.Inform("Undo history", string.Join("\n", lines));
    }

    // ---- data ----

    /// <summary>The Add data source dialog: a CSV file or a SQLite table / query, with a preview.</summary>
    public async Task AddSource()
    {
        if (!HasProject) state.New();
        if (await sourceDialog.Show(null) is { } r) state.AddDataset(r);
    }

    /// <summary>A new calculated field on a dataset (default: the active plot's, else the first).</summary>
    public async Task AddCalcField(string? datasetId = null)
    {
        if (!HasData) return;
        var ds = datasetId ?? state.Spec()?.Dataset ?? state.Project.Datasets[0].Id;
        if (await calcDialog.Show(new CalcRequest(ds, null)) is { } field) state.SetCalcField(ds, null, field);
    }

    public async Task EditCalcField(string datasetId, string name)
    {
        if (await calcDialog.Show(new CalcRequest(datasetId, name)) is { } field) state.SetCalcField(datasetId, name, field);
    }

    public async Task RemoveCalcField(string datasetId, string name)
    {
        try
        {
            state.RemoveCalcField(datasetId, name);
        }
        catch (InvalidOperationException ex)
        {
            await dialogs.Inform("Field in use", $"“{name}” can't be removed while it is used.\n\n{ex.Message}");
        }
    }

    public void ReloadSources()
    {
        if (HasData) state.ReloadDatasets();
    }

    public async Task RemoveSource(string datasetId)
    {
        try
        {
            state.RemoveDataset(datasetId);
        }
        catch (InvalidOperationException ex)
        {
            await dialogs.Inform("Source in use", $"This source can't be removed while plots use it.\n\n{ex.Message}");
        }
    }

    // ---- plots ----

    public void NewPlot()
    {
        if (HasData) state.AddPlot();
    }

    public void DuplicatePlot()
    {
        if (HasPlot) state.DuplicatePlot();
    }

    public async Task DeletePlot(string? plotId = null)
    {
        var spec = state.Spec(plotId);
        if (spec is null) return;
        if (await dialogs.Confirm("Delete plot", $"Delete the plot “{(spec.Title.Length > 0 ? spec.Title : spec.Id)}”?", "Delete", "Cancel"))
            state.DeletePlot(spec.Id);
    }

    public async Task RenamePlot(string? plotId = null)
    {
        var spec = state.Spec(plotId);
        if (spec is null) return;
        var title = await dialogs.Prompt("Rename plot", "Title", spec.Title, "Rename");
        if (title is not null) state.UpdateSpec(spec.Id, s => s.Title = title.Trim());
    }

    public void SetLayout(string layout)
    {
        if (HasProject) state.SetLayout(layout);
    }

    public void ToggleLink()
    {
        if (!HasProject) return;
        var on = !state.Project.Linked;
        state.SetLinked(on);
        if (on)
        {
            ui.ShowMessage("Plots linked: click a category or a legend entry to filter the other plots of the same "
                           + "dataset. Click it again to clear.", 8000);
        }
    }

    public void ClearCross()
    {
        if (HasProject) state.SetCross(null);
    }

    public void Undo() => state.UndoStep();

    public void Redo() => state.RedoStep();

    public Task About() => dialogs.Inform("About DataScene", $"DataScene {Version}",
        "Plots multi-dimensional test data from CSV files and SQLite databases: filters, pivot tables, linked "
        + "plots, calculated fields and exports for reports.\n\nThe .NET version: WPF, Blazor and plotly.js.",
        "app_icon.png");
}
