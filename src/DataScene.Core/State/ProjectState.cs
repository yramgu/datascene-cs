using System.Text.Json.Nodes;
using DataScene.Core.Calc;
using DataScene.Core.Data;
using DataScene.Core.Projects;
using DataScene.Core.Spec;
using Project = DataScene.Core.Spec.Project;

namespace DataScene.Core.State;

/// <summary>
/// The open project and the active plot, shared by every panel (Python ui/state.py). Panels never edit the
/// project directly: they call these methods, which change the model and raise the events the other panels and
/// the plot area react to.
///
/// Undo/redo: every change runs inside <see cref="Edit"/>, which snapshots the project before and after and
/// pushes the pair onto <see cref="Undo"/>. Undoing restores the snapshot and raises the events for what
/// differs, so the panels redraw exactly as after the original edit. The project is unsaved ("dirty") whenever
/// the stack is away from its saved state.
/// </summary>
public sealed class ProjectState
{
    private static readonly string[] SpecKeys =
        ["dataset", "title", "chart", "x", "y", "agg", "color", "facet", "filters", "hidden", "hover", "axes", "aggregate_axes", "brushes", "style"];

    private static readonly Dictionary<string, string> EditNames = new()
    {
        ["title"] = "Rename plot", ["chart"] = "Change chart type", ["x"] = "Set X", ["y"] = "Set Y",
        ["agg"] = "Change aggregation", ["color"] = "Set Color", ["facet"] = "Set Facet",
        ["dataset"] = "Change dataset", ["filters"] = "Change plot filters", ["hidden"] = "Show or hide a series",
        ["hover"] = "Change hover fields", ["axes"] = "Change axes", ["aggregate_axes"] = "Change axis aggregation", ["brushes"] = "Select lines", ["style"] = "Change style",
    };

    private bool forcedDirty;   // a restored autosave is unsaved although nothing was undoable yet
    private bool dirtyShown;
    private int editDepth;

    public ProjectState()
    {
        Undo = new UndoStack(ApplySnapshot);
        Undo.CleanChanged += _ => EmitDirty();
    }

    public event Action? ProjectLoaded;          // a project was opened or created
    public event Action? DatasetsChanged;        // a data source was added, removed or reloaded
    public event Action? PlotsChanged;           // a plot was added, removed, renamed or moved
    public event Action<string>? ActivePlotChanged;
    public event Action<string>? LayoutChanged;  // "tabs" | "grid"
    public event Action<bool>? LinkedChanged;    // cross-filtering switched on / off
    public event Action? CrossChanged;           // the cross-filter selection changed (or was cleared)
    public event Action<string>? SpecChanged;    // a plot's settings changed: redraw it
    public event Action<bool>? DirtyChanged;

    public Session? Session { get; private set; }
    public string? ActiveId { get; private set; }
    public UndoStack Undo { get; }

    /// <summary>The style of a new plot (the default style template).</summary>
    public Func<Style> NewPlotStyle { get; set; } = () => new Style();

    public Project Project => Session?.Project ?? throw new InvalidOperationException("no project is open");
    public string? Path => Session?.Path;
    public bool Dirty => forcedDirty || !Undo.IsClean;
    public CrossFilter? Cross => Session?.Cross;

    private void EmitDirty()
    {
        if (Dirty != dirtyShown)
        {
            dirtyShown = Dirty;
            DirtyChanged?.Invoke(dirtyShown);
        }
    }

    /// <summary>true: unsaved without an undo step (a restored autosave). false: the current state is saved.</summary>
    private void SetDirty(bool value)
    {
        forcedDirty = value;
        if (!value) Undo.SetClean();
        EmitDirty();
    }

    // ---- undo / redo ----

    private JsonObject Snapshot()
    {
        var d = Project.ToJson();
        d.Remove("active_plot");  // which plot is shown is not an edit
        return d;
    }

    /// <summary>Run a model change as one undo step. Nested edits join the outermost one.</summary>
    public void Edit(string text, Action change, string? mergeKey = null)
    {
        editDepth++;
        var before = editDepth == 1 ? Snapshot() : null;
        try
        {
            change();
        }
        finally
        {
            editDepth--;
        }
        if (before is not null)
        {
            var after = Snapshot();
            if (!JsonNode.DeepEquals(after, before)) Undo.Push(text, before, after, mergeKey);
        }
    }

    public void UndoStep() => Undo.Undo();

    public void RedoStep() => Undo.Redo();

    /// <summary>Make the project equal to a snapshot and raise the events for what changed.</summary>
    private void ApplySnapshot(JsonObject target)
    {
        var current = Snapshot();
        var full = target.DeepClone().AsObject();
        full["active_plot"] = null;
        var next = Project.FromJson(full);
        var proj = Project;
        var oldDs = ById(current["datasets"]!);
        var newDs = ById(target["datasets"]!);
        var changedDs = oldDs.Keys.Union(newDs.Keys)
            .Where(i => !JsonNode.DeepEquals(oldDs.GetValueOrDefault(i), newDs.GetValueOrDefault(i))).ToHashSet();
        var oldPlots = ById(current["plots"]!);
        var oldOrder = proj.Plots.Select(p => (p.Id, p.Title)).ToList();

        proj.Datasets = next.Datasets;
        proj.Plots = next.Plots;
        proj.DatasetFilters = next.DatasetFilters;
        proj.Layout = next.Layout;
        proj.Linked = next.Linked;
        foreach (var id in changedDs) Session!.Reload(id, source: false);  // re-read only a changed source

        var ids = proj.Plots.Select(p => p.Id).ToList();
        var curF = current["dataset_filters"]!.AsObject();
        var tgtF = target["dataset_filters"]!.AsObject();
        var filtersChanged = curF.Select(kv => kv.Key).Union(tgtF.Select(kv => kv.Key))
            .Where(k => !JsonNode.DeepEquals(curF[k], tgtF[k])).ToHashSet();
        var changed = proj.Plots.Where(p => !JsonNode.DeepEquals(oldPlots.GetValueOrDefault(p.Id), p.ToJson())
                                            || changedDs.Contains(p.Dataset) || filtersChanged.Contains(p.Dataset))
                                .Select(p => p.Id).ToList();
        var cross = Session!.Cross;
        if (cross is not null && (!proj.Linked || !ids.Contains(cross.SourcePlot) || changedDs.Contains(cross.Dataset)))
            Session.Cross = null;
        // Show the plot the step changed (keep the current one if it is among them).
        if (ActiveId is null || !ids.Contains(ActiveId) || (changed.Count > 0 && !changed.Contains(ActiveId)))
        {
            var oldIds = oldOrder.Select(o => o.Id).ToList();
            var oldIndex = ActiveId is not null && oldIds.Contains(ActiveId) ? oldIds.IndexOf(ActiveId) : 0;
            ActiveId = changed.Count > 0 ? changed[0] : ids.Count > 0 ? ids[Math.Min(oldIndex, ids.Count - 1)] : null;
        }

        if (changedDs.Count > 0) DatasetsChanged?.Invoke();
        if (!proj.Plots.Select(p => (p.Id, p.Title)).SequenceEqual(oldOrder)) PlotsChanged?.Invoke();
        ActivePlotChanged?.Invoke(ActiveId ?? "");
        if (current["layout"]!.GetValue<string>() != proj.Layout) LayoutChanged?.Invoke(proj.Layout);
        if (current["linked"]!.GetValue<bool>() != proj.Linked) LinkedChanged?.Invoke(proj.Linked);
        if (cross is not null && Session.Cross is null) CrossChanged?.Invoke();
        foreach (var pid in changed) SpecChanged?.Invoke(pid);
    }

    private static Dictionary<string, JsonNode?> ById(JsonNode list) =>
        list.AsArray().ToDictionary(x => x!["id"]!.GetValue<string>(), x => x);

    // ---- project ----

    public void Open(string path) => Load(Session.Open(path));

    /// <summary>Load an autosaved project in place of <paramref name="path"/>; it stays unsaved until saved.</summary>
    public void Restore(JsonObject project, string? path)
    {
        Load(new Session(Project.FromJson(project), path));
        SetDirty(true);
    }

    public void New() => Load(new Session(new Project()));

    private void Load(Session session)
    {
        Session = session;
        var ids = session.Project.Plots.Select(p => p.Id).ToList();
        var active = session.Project.ActivePlot;
        ActiveId = active is not null && ids.Contains(active) ? active : ids.FirstOrDefault();
        Undo.Clear();
        SetDirty(false);
        ProjectLoaded?.Invoke();
        DatasetsChanged?.Invoke();
        PlotsChanged?.Invoke();
        ActivePlotChanged?.Invoke(ActiveId ?? "");
    }

    public void Save(string? path = null)
    {
        Project.ActivePlot = ActiveId;
        Session!.Save(path);
        SetDirty(false);
    }

    // ---- datasets ----

    /// <summary>(schema, null), or (null, error message) when the source cannot be read.</summary>
    public (Dictionary<string, FieldInfo>? Schema, string? Error) Schema(string datasetId)
    {
        try
        {
            return (Session!.Dataset(datasetId).Schema, null);
        }
        catch (Exception ex)
        {
            return (null, ex.Message.Length > 0 ? ex.Message : ex.GetType().Name);
        }
    }

    /// <summary>Calculated fields of a dataset that could not be evaluated: name → message.</summary>
    public Dictionary<string, string> CalcErrors(string datasetId)
    {
        try
        {
            return new(Session!.Dataset(datasetId).CalcErrors);
        }
        catch (Exception)
        {
            return new();  // the source itself can't be read (shown separately)
        }
    }

    public int? NRows(string datasetId)
    {
        try
        {
            return Session!.Dataset(datasetId).RowCount;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public string AddDataset(DatasetRef r)
    {
        Edit($"Add data source {r.Name}", () =>
        {
            r.Id = Project.NewId("d");
            Project.Datasets.Add(r);
            DatasetsChanged?.Invoke();
            if (Project.Plots.Count == 0) AddPlot(r.Id);  // first source of a new project: start with one plot on it
        });
        return r.Id;
    }

    /// <exception cref="InvalidOperationException">"Used by: …" while plots use the source.</exception>
    public void RemoveDataset(string datasetId)
    {
        var users = Project.Plots.Where(p => p.Dataset == datasetId).Select(p => p.Title.Length > 0 ? p.Title : p.Id).ToList();
        if (users.Count > 0) throw new InvalidOperationException("Used by: " + string.Join(", ", users));
        Edit("Remove data source", () =>
        {
            Project.Datasets.RemoveAll(d => d.Id == datasetId);
            Project.DatasetFilters.Remove(datasetId);
            Session!.Reload(datasetId);
            DatasetsChanged?.Invoke();
        });
    }

    // ---- calculated fields ----

    /// <summary>What uses a field of a dataset: plots, filters, other calculated fields.</summary>
    public List<string> FieldUsers(string datasetId, string name)
    {
        var users = new List<string>();
        foreach (var p in Project.Plots)
        {
            if (p.Dataset == datasetId && (new[] { p.X, p.Y, p.Color, p.Facet }.Contains(name) || p.Filters.Any(f => f.Field == name)))
                users.Add($"plot “{(p.Title.Length > 0 ? p.Title : p.Id)}”");
        }
        if ((Project.DatasetFilters.GetValueOrDefault(datasetId) ?? []).Any(f => f.Field == name)) users.Add("the dataset filters");
        users.AddRange(Project.Dataset(datasetId).Calculated
            .Where(c => c.Name != name && CalcEngine.ReferencedFields(c.Expr).Contains(name))
            .Select(c => $"calculated field “{c.Name}”"));
        return users;
    }

    /// <summary>Add a calculated field (oldName null) or change one. Renaming updates every use of it.</summary>
    public void SetCalcField(string datasetId, string? oldName, CalcField field)
    {
        var r = Project.Dataset(datasetId);
        Edit($"{(oldName is not null ? "Edit" : "Add")} calculated field {field.Name}", () =>
        {
            if (oldName is null)
            {
                r.Calculated.Add(field);
            }
            else
            {
                r.Calculated[r.Calculated.FindIndex(c => c.Name == oldName)] = field;
                if (oldName != field.Name)
                {
                    RenameField(datasetId, oldName, field.Name);
                    r.Calculated = r.Calculated.Select(c => c with { Expr = CalcEngine.RenameField(c.Expr, oldName, field.Name) }).ToList();
                }
            }
            Session!.Reload(datasetId, source: false);
            DatasetsChanged?.Invoke();
            foreach (var p in Project.Plots.Where(p => p.Dataset == datasetId)) SpecChanged?.Invoke(p.Id);
        });
    }

    /// <exception cref="InvalidOperationException">"Used by: …" while something uses the field.</exception>
    public void RemoveCalcField(string datasetId, string name)
    {
        var users = FieldUsers(datasetId, name);
        if (users.Count > 0) throw new InvalidOperationException("Used by: " + string.Join(", ", users));
        var r = Project.Dataset(datasetId);
        Edit($"Remove calculated field {name}", () =>
        {
            r.Calculated.RemoveAll(c => c.Name == name);
            r.CategoryOrders.Remove(name);
            // Hover fields don't keep a field: it just leaves the label.
            var touched = Project.Plots.Where(p => p.Dataset == datasetId && p.Hover.Contains(name)).ToList();
            foreach (var p in touched) p.Hover = p.Hover.Where(h => h != name).ToList();
            Session!.Reload(datasetId, source: false);
            DatasetsChanged?.Invoke();
            foreach (var p in touched) SpecChanged?.Invoke(p.Id);
        });
    }

    private void RenameField(string datasetId, string old, string @new)
    {
        var r = Project.Dataset(datasetId);
        if (r.CategoryOrders.Remove(old, out var order)) r.CategoryOrders[@new] = order;
        foreach (var f in Project.DatasetFilters.GetValueOrDefault(datasetId) ?? [])
        {
            if (f.Field == old) f.Field = @new;
        }
        foreach (var p in Project.Plots.Where(p => p.Dataset == datasetId))
        {
            if (p.X == old) p.X = @new;
            if (p.Y == old) p.Y = @new;
            if (p.Color == old) p.Color = @new;
            if (p.Facet == old) p.Facet = @new;
            foreach (var f in p.Filters.Where(f => f.Field == old)) f.Field = @new;
            p.Hover = p.Hover.Select(h => h == old ? @new : h).ToList();
        }
    }

    public void ReloadDatasets()
    {
        Session!.Reload();
        DatasetsChanged?.Invoke();
        foreach (var p in Project.Plots) SpecChanged?.Invoke(p.Id);
    }

    // ---- plots ----

    public PlotSpec? Spec(string? plotId = null)
    {
        var pid = plotId ?? ActiveId;
        if (string.IsNullOrEmpty(pid) || Session is null) return null;
        return Project.Plots.FirstOrDefault(p => p.Id == pid);
    }

    public List<string> PlotIds() => Session is null ? [] : Project.Plots.Select(p => p.Id).ToList();

    public void SetActive(string plotId)
    {
        if (plotId == ActiveId) return;
        ActiveId = plotId.Length > 0 ? plotId : null;
        ActivePlotChanged?.Invoke(plotId);
    }

    /// <summary>
    /// Change plot settings, e.g. UpdateSpec("p1", s => { s.Chart = "bar"; s.X = "band"; }). <paramref name="text"/>
    /// names the undo step (default: from the first setting changed). A new colour field shows every series again;
    /// a new dataset keeps only the fields it also has and drops the filters.
    /// </summary>
    public void UpdateSpec(string plotId, Action<PlotSpec> change, string? text = null)
    {
        var spec = Project.Plot(plotId);
        var updated = spec.Copy();
        change(updated);
        bool Same(string key) => JsonNode.DeepEquals(spec.ToJson()[key], updated.ToJson()[key]);
        if (updated.Color != spec.Color && Same("hidden")) updated.Hidden = [];
        // A new value or aggregation moves the lines on the aggregated axes: their brushes no longer mean the same.
        if ((updated.Y != spec.Y || updated.Agg != spec.Agg) && Same("brushes"))
            updated.Brushes = updated.Brushes.Where(x => x.Field != "" && !updated.AggregateAxes.Contains(x.Field)).ToList();
        if (updated.Dataset != spec.Dataset)
        {
            var (schema, _) = Schema(updated.Dataset);
            string? Keep(string? name) => schema is not null && name is not null && schema.ContainsKey(name) ? name : null;
            if (Same("x")) updated.X = Keep(updated.X);
            if (Same("y")) updated.Y = Keep(updated.Y);
            if (Same("color")) updated.Color = Keep(updated.Color);
            if (Same("facet")) updated.Facet = Keep(updated.Facet);
            if (Same("filters")) updated.Filters = [];
            if (Same("hidden")) updated.Hidden = [];
            if (Same("hover")) updated.Hover = updated.Hover.Where(h => schema is not null && schema.ContainsKey(h)).ToList();
            if (Same("axes")) updated.Axes = updated.Axes.Where(a => schema is not null && schema.ContainsKey(a)).ToList();
            if (Same("aggregate_axes")) updated.AggregateAxes = updated.AggregateAxes.Where(updated.Axes.Contains).ToList();
            if (Same("brushes")) updated.Brushes = [];
        }
        var before = spec.ToJson();
        var after = updated.ToJson();
        var changed = SpecKeys.Where(k => !JsonNode.DeepEquals(before[k], after[k])).ToList();
        if (changed.Count == 0) return;
        Edit(text ?? EditNames.GetValueOrDefault(changed[0], "Change plot"), () =>
        {
            spec.Dataset = updated.Dataset;
            spec.Title = updated.Title;
            spec.Chart = updated.Chart;
            spec.X = updated.X;
            spec.Y = updated.Y;
            spec.Agg = updated.Agg;
            spec.Color = updated.Color;
            spec.Facet = updated.Facet;
            spec.Filters = updated.Filters;
            spec.Hidden = updated.Hidden;
            spec.Hover = updated.Hover;
            spec.Axes = updated.Axes;
            spec.AggregateAxes = updated.AggregateAxes;
            spec.Brushes = updated.Brushes;
            spec.Style = updated.Style;
            if (changed.Contains("title")) PlotsChanged?.Invoke();
            SpecChanged?.Invoke(plotId);
        });
    }

    /// <summary>The filters of the active plot ("plot") or of its dataset ("dataset": they apply to every plot).</summary>
    public List<Filter> Filters(string scope, string? plotId = null)
    {
        var spec = Spec(plotId);
        if (spec is null) return [];
        return scope == "plot" ? [.. spec.Filters] : [.. Project.DatasetFilters.GetValueOrDefault(spec.Dataset) ?? []];
    }

    public void SetFilters(string scope, IReadOnlyList<Filter> filters, string? plotId = null)
    {
        var spec = Spec(plotId);
        if (spec is null) return;
        if (scope == "plot")
        {
            UpdateSpec(spec.Id, s => s.Filters = filters.Select(f => f.Copy()).ToList());
            return;
        }
        var current = Project.DatasetFilters.GetValueOrDefault(spec.Dataset) ?? [];
        if (JsonNode.DeepEquals(FiltersJson(current), FiltersJson(filters))) return;
        Edit("Change dataset filters", () =>
        {
            if (filters.Count > 0) Project.DatasetFilters[spec.Dataset] = filters.Select(f => f.Copy()).ToList();
            else Project.DatasetFilters.Remove(spec.Dataset);
            foreach (var p in Project.Plots.Where(p => p.Dataset == spec.Dataset)) SpecChanged?.Invoke(p.Id);  // all redraw
        });
    }

    private static JsonArray FiltersJson(IEnumerable<Filter> filters) =>
        new(filters.Select(f => (JsonNode?)f.ToJson()).ToArray());

    public string? AddPlot(string? datasetId = null)
    {
        if (Project.Datasets.Count == 0) return null;
        var dsId = datasetId ?? Spec()?.Dataset ?? Project.Datasets[0].Id;
        var pid = Project.NewId("p");
        var spec = new PlotSpec { Id = pid, Dataset = dsId, Title = $"Plot {pid[1..]}", Chart = "scatter", Style = NewPlotStyle() };
        var (schema, _) = Schema(dsId);
        if (schema is not null)
        {
            // Start with something drawable: first dimension on X, first measure (or count) on Y.
            var dims = schema.Values.Where(f => !f.IsMeasure).Select(f => f.Name).ToList();
            var nums = schema.Values.Where(f => f.IsNumber && f.IsMeasure).Select(f => f.Name).ToList();
            spec.X = dims.Count > 0 ? dims[0] : schema.Keys.FirstOrDefault();
            spec.Y = nums.FirstOrDefault();
            spec.Agg = nums.Count > 0 ? "mean" : "count";
            if (nums.Count == 0) spec.Chart = "bar";  // a scatter needs a numeric Y: count rows in a bar chart instead
        }
        Edit("New plot", () =>
        {
            Project.Plots.Add(spec);
            PlotsChanged?.Invoke();
            SetActive(pid);
        });
        return pid;
    }

    public string? DuplicatePlot(string? plotId = null)
    {
        var src = Spec(plotId);
        if (src is null) return null;
        var copy = src.Copy(Project.NewId("p"));
        copy.Title = $"{(src.Title.Length > 0 ? src.Title : src.Id)} (copy)";
        Edit("Duplicate plot", () =>
        {
            Project.Plots.Insert(Project.Plots.IndexOf(src) + 1, copy);
            PlotsChanged?.Invoke();
            SetActive(copy.Id);
        });
        return copy.Id;
    }

    public void DeletePlot(string plotId)
    {
        var plots = Project.Plots;
        var idx = plots.FindIndex(p => p.Id == plotId);
        if (idx < 0) return;
        Edit($"Delete plot {(plots[idx].Title.Length > 0 ? plots[idx].Title : plotId)}", () =>
        {
            plots.RemoveAt(idx);
            if (Session!.Cross?.SourcePlot == plotId)
            {
                Session.Cross = null;
                CrossChanged?.Invoke();
            }
            PlotsChanged?.Invoke();
            if (ActiveId == plotId)
            {
                ActiveId = null;
                SetActive(plots.Count > 0 ? plots[Math.Min(idx, plots.Count - 1)].Id : "");
            }
        });
    }

    /// <summary>notify=false when the caller already shows the new order (a tab dragged in the tab bar).</summary>
    public void MovePlot(int from, int to, bool notify = true)
    {
        var plots = Project.Plots;
        Edit("Move plot", () =>
        {
            var p = plots[from];
            plots.RemoveAt(from);
            plots.Insert(to, p);
        }, mergeKey: "move");
        if (notify) PlotsChanged?.Invoke();
    }

    public void SetLayout(string layout)
    {
        if (layout is not ("tabs" or "grid")) throw new ArgumentException(layout);
        if (layout == Project.Layout) return;
        Edit("Change layout", () =>
        {
            Project.Layout = layout;
            LayoutChanged?.Invoke(layout);
        });
    }

    // ---- cross-filtering ----

    public void SetLinked(bool on)
    {
        if (on == Project.Linked) return;
        Edit(on ? "Link plots" : "Unlink plots", () =>
        {
            Project.Linked = on;
            LinkedChanged?.Invoke(on);
        });
        Session!.Cross = null;
        CrossChanged?.Invoke();
    }

    /// <summary>
    /// Select a value to filter the other plots of its dataset by (null clears it). Selecting the current
    /// selection again clears it. Not saved: it is a way of looking.
    /// </summary>
    public void SetCross(CrossFilter? cross)
    {
        if (cross is not null && cross == Session!.Cross) cross = null;
        if (cross == Session!.Cross) return;
        Session.Cross = cross;
        CrossChanged?.Invoke();
    }

    public void PlotClicked(string plotId, IReadOnlyList<ClickPoint> points)
    {
        if (Project.Linked && Spec(plotId) is not null && Session!.CrossFromClick(plotId, points) is { } cross)
            SetCross(cross);
    }

    /// <summary>Linked: filter the other plots by this colour value. Not linked: hide / show the series.</summary>
    public void LegendClicked(string plotId, string key)
    {
        var spec = Spec(plotId);
        if (spec?.Color is null || key.Length == 0) return;
        if (Project.Linked)
        {
            SetCross(new CrossFilter(plotId, spec.Dataset, spec.Color, key));
            return;
        }
        var hidden = spec.Hidden.Contains(key) ? spec.Hidden.Where(h => h != key).ToList() : [.. spec.Hidden, key];
        UpdateSpec(plotId, s => s.Hidden = hidden);
    }

    /// <summary>
    /// A parallel coordinates plot reports its axes as the page shows them: their order (fields; "" = the value
    /// axis) and the ranges brushed on each, in axis units. A category axis keeps the keys its ranges cover. The
    /// value axis always stays last.
    /// </summary>
    public void ParcoordsChanged(string plotId, IReadOnlyList<string> order, IReadOnlyDictionary<string, List<(double Lo, double Hi)>> ranges)
    {
        var spec = Spec(plotId);
        if (spec is null || spec.Chart != "parcoords" || Session is null) return;
        List<DataScene.Core.Pipeline.ParAxis> axes;
        try
        {
            axes = Session.PlotData(plotId).ParAxes!;
        }
        catch (Exception)
        {
            return;  // the plot cannot be drawn: nothing on the page to report
        }
        var brushes = new List<Brush>();
        foreach (var axis in axes)
        {
            if (!ranges.TryGetValue(axis.Field, out var r) || r.Count == 0) continue;
            brushes.Add(axis.Keys is { } keys
                ? new Brush { Field = axis.Field, Values = keys.Where((_, i) => r.Any(x => i >= x.Lo && i <= x.Hi)).ToList() }
                : new Brush { Field = axis.Field, Ranges = [.. r] });
        }
        var moved = order.Where(f => f.Length > 0 && spec.Axes.Contains(f)).ToList();
        var axesOrder = moved.Concat(spec.Axes.Where(a => !moved.Contains(a))).ToList();  // axes not drawn keep their place at the end
        UpdateSpec(plotId, s =>
        {
            s.Axes = axesOrder;
            s.Brushes = brushes;
        }, text: axesOrder.SequenceEqual(spec.Axes) ? "Select lines" : "Move axis");
    }

    // ---- style templates ----

    /// <summary>Apply a style template to some plots (default: the active one) as one undo step.</summary>
    public void ApplyStyle(JsonObject template, IReadOnlyList<string>? plotIds = null, string name = "")
    {
        var ids = plotIds ?? (ActiveId is not null ? [ActiveId] : []);
        var what = name.Length > 0 ? $"style “{name}”" : "style";
        Edit($"Apply {what}" + (ids.Count > 1 ? " to all plots" : ""), () =>
        {
            foreach (var pid in ids) UpdateSpec(pid, s => s.Style = StyleTemplates.Apply(s.Style, template));
        });
    }
}
