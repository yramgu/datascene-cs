using DataScene.Core.Spec;
using DataScene.Core.State;

namespace DataScene.App.Services;

/// <summary>
/// Dragging fields onto slots and filter boxes, and tabs to reorder them. The page tracks the pointer (plots.js,
/// pointer events: the OS drag and drop of HTML5 does not work in the WebView2 composition control) and asks
/// here what a target accepts and what a drop does. Targets: "slot:x|y|color|facet", "filter:dataset|plot",
/// "tab:INDEX".
/// </summary>
public sealed class DragService(ProjectState state, UiState ui)
{
    /// <summary>The tab being dragged (its index), if any.</summary>
    public int? DraggingTab { get; private set; }

    public void StartField(string dataset, string field) => ui.StartDrag(dataset, field);

    public void StartTab(int index)
    {
        DraggingTab = index;
        ui.Refresh();
    }

    public void Cancel()
    {
        DraggingTab = null;
        ui.EndDrag();
        ui.Refresh();
    }

    /// <summary>The fields a slot offers for the active plot (Y: numbers only; Facet: none for a heatmap or contour).</summary>
    public IReadOnlyCollection<string> SlotOptions(string role)
    {
        var spec = state.Spec();
        if (spec is null || (role == "facet" && Choices.GridCharts.Contains(spec.Chart))) return [];
        var (schema, _) = state.Schema(spec.Dataset);
        if (schema is null) return [];
        return role == "y" ? schema.Values.Where(f => f.IsNumber).Select(f => f.Name).ToList() : schema.Keys.ToList();
    }

    private bool AggregatesByDefault(string dataset, string field) =>
        state.Schema(dataset).Item1 is { } schema && schema.TryGetValue(field, out var f)
        && DataScene.Core.Pipeline.Prepare.AggregatesByDefault(f);

    public bool Accepts(string target)
    {
        if (target.StartsWith("tab:", StringComparison.Ordinal)) return DraggingTab is not null;
        if (ui.Dragging is not { } d || state.Spec() is not { } spec || d.Dataset != spec.Dataset) return false;
        if (target.StartsWith("slot:", StringComparison.Ordinal)) return SlotOptions(target[5..]).Contains(d.Field);
        if (target.StartsWith("filter:", StringComparison.Ordinal))
        {
            var (schema, _) = state.Schema(spec.Dataset);
            return schema is not null && schema.ContainsKey(d.Field) && state.Filters(target[7..]).All(f => f.Field != d.Field);
        }
        return false;
    }

    /// <summary>Add a filter on a field of the active plot's dataset to a scope ("dataset" or "plot").</summary>
    public bool AddFilter(string scope, string field)
    {
        var spec = state.Spec();
        if (spec is null) return false;
        var filters = state.Filters(scope);
        DataScene.Core.Pipeline.Dataset ds;
        try
        {
            ds = state.Session!.Dataset(spec.Dataset);
        }
        catch (Exception)
        {
            return false;  // the Data panel shows why the source can't be read
        }
        if (!ds.Schema.ContainsKey(field) || filters.Any(f => f.Field == field)) return false;
        filters.Add(FilterRules.New(field, ds.Field(field), ds.Domain(field)));
        state.SetFilters(scope, filters);
        return true;
    }

    /// <summary>Drop what is being dragged on a target (null: dropped elsewhere, nothing happens).</summary>
    public void Drop(string? target)
    {
        try
        {
            if (target is null || !Accepts(target)) return;
            if (target.StartsWith("tab:", StringComparison.Ordinal))
            {
                var from = DraggingTab!.Value;
                var to = int.Parse(target[4..], System.Globalization.CultureInfo.InvariantCulture);
                if (from != to) state.MovePlot(from, to);  // the dragged tab takes the place of the one dropped on
                return;
            }
            var field = ui.Dragging!.Field;
            if (target.StartsWith("filter:", StringComparison.Ordinal))
            {
                AddFilter(target[7..], field);
                return;
            }
            var role = target[5..];
            state.UpdateSpec(state.ActiveId!, s =>
            {
                switch (role)
                {
                    case "x": s.X = field; break;
                    case "y": s.Y = field; break;
                    case "color": s.Color = field; break;
                    case "axes": s.AddAxis(field, AggregatesByDefault(s.Dataset, field)); break;
                    default: s.Facet = field; break;
                }
            });
        }
        finally
        {
            Cancel();
        }
    }
}
