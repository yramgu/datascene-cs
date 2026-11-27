using System.Globalization;
using System.Text.Json.Nodes;
using DataScene.Core.Calc;
using DataScene.Core.Data;
using DataScene.Core.Figures;
using DataScene.Core.Pipeline;
using DataScene.Core.Sources;
using DataScene.Core.Spec;
using Project = DataScene.Core.Spec.Project;

namespace DataScene.Core.Projects;

/// <summary>A click in one plot filtering the other plots of the same dataset (only when the project is linked).</summary>
public sealed record CrossFilter(string SourcePlot, string Dataset, string Field, string Value);

/// <summary>A clicked point as the plot page reports it (values as Plotly gives them).</summary>
public sealed record ClickPoint(string? Series, JsonNode? X, JsonNode? Y, JsonNode? Key);

/// <summary>A project plus its loaded datasets. Datasets load lazily and are cached (Python project.Session).</summary>
public sealed class Session(Project project, string? path = null)
{
    private readonly Dictionary<string, Dataset> datasets = new();
    private readonly Dictionary<string, (string Key, Table Table)> raw = new();

    public Project Project { get; set; } = project;
    public string? Path { get; private set; } = path is null ? null : System.IO.Path.GetFullPath(path);
    public CrossFilter? Cross { get; set; }

    public string? BaseDir => Path is null ? null : System.IO.Path.GetDirectoryName(Path);

    public static Session Open(string path) => new(ProjectFile.Load(path), path);

    public void Save(string? path = null)
    {
        if (path is not null)
        {
            // Re-anchor relative dataset paths before the base folder changes.
            foreach (var r in Project.Datasets) r.Path = Loader.ResolvePath(r, BaseDir);
            Path = System.IO.Path.GetFullPath(path);
        }
        if (Path is null) throw new InvalidOperationException("no path to save to");
        ProjectFile.Save(Project, Path);
    }

    /// <summary>The dataset with its calculated fields; fields that fail are listed in <see cref="Dataset.CalcErrors"/>.</summary>
    public Dataset Dataset(string id)
    {
        if (!datasets.TryGetValue(id, out var ds))
        {
            var r = Project.Dataset(id);
            var (table, errors) = CalcEngine.Apply(Raw(id), r.Calculated);
            ds = new Dataset(table, r.CategoryOrders, r.Name) { CalcErrors = errors };
            datasets[id] = ds;
        }
        return ds;
    }

    /// <summary>The table as read from the source, without calculated fields (cached per source).</summary>
    public Table Raw(string id)
    {
        var r = Project.Dataset(id);
        var key = r.SourceKey();
        if (!raw.TryGetValue(id, out var cached) || cached.Key != key)
        {
            cached = (key, Loader.Load(r, BaseDir));
            raw[id] = cached;
        }
        return cached.Table;
    }

    /// <summary>
    /// Forget loaded datasets. source=false keeps the tables as read (only calculated fields, category orders or
    /// names changed); a changed source is always read again.
    /// </summary>
    public void Reload(string? id = null, bool source = true)
    {
        if (id is null)
        {
            datasets.Clear();
            if (source) raw.Clear();
        }
        else
        {
            datasets.Remove(id);
            if (source) raw.Remove(id);
        }
    }

    /// <summary>(dataset filters, cross filter) that apply to this plot.</summary>
    public (List<Filter> DatasetFilters, List<Filter> Cross) FiltersFor(PlotSpec spec)
    {
        var dsFilters = Project.DatasetFilters.GetValueOrDefault(spec.Dataset) ?? [];
        var c = Cross;
        var cross = Project.Linked && c is not null && c.Dataset == spec.Dataset && c.SourcePlot != spec.Id
            ? new List<Filter> { Filter.Of(c.Field, c.Value) }
            : [];
        return (dsFilters, cross);
    }

    public PlotData PlotData(string plotId)
    {
        var spec = Project.Plot(plotId);
        var (dsf, cross) = FiltersFor(spec);
        return Prepare.Run(spec, Dataset(spec.Dataset), dsf, cross);
    }

    /// <summary>"source" for the plot that was clicked, "target" for the plots it filters, else null.</summary>
    public string? CrossRole(PlotSpec spec)
    {
        var c = Cross;
        if (!(Project.Linked && c is not null && c.Dataset == spec.Dataset)) return null;
        return c.SourcePlot == spec.Id ? "source" : "target";
    }

    /// <summary>The figure (with the cross-filter highlight or note) and the data behind it.</summary>
    public (JsonObject Figure, PlotData Data) FigureAndData(string plotId)
    {
        var spec = Project.Plot(plotId);
        var data = PlotData(plotId);
        var role = CrossRole(spec);
        var c = Cross;
        (string, string)? highlight = role == "source" ? (c!.Field, c.Value) : null;
        var note = role switch
        {
            "source" => $"selected: {c!.Field} = {c.Value}",
            "target" => $"linked: {c!.Field} = {c.Value}",
            _ => null,
        };
        return (FigureBuilder.Build(data, highlight, note), data);
    }

    public JsonObject Figure(string plotId) => FigureAndData(plotId).Figure;

    /// <summary>
    /// Which value a click selects: the X category (bar, line, box, heatmap, contour) or, for a scatter, the colour of the
    /// point.
    /// </summary>
    public CrossFilter? CrossFromClick(string plotId, IReadOnlyList<ClickPoint> points)
    {
        if (points.Count == 0) return null;
        var spec = Project.Plot(plotId);
        var p = points[0];
        if (spec.Chart == "scatter")
        {
            return spec.Color is not null && !string.IsNullOrEmpty(p.Series)
                ? new CrossFilter(plotId, spec.Dataset, spec.Color, p.Series)
                : null;
        }
        var key = p.Key is JsonArray ? null : p.Key;  // heatmap / contour customdata: one row of X keys
        var value = key ?? p.X;
        if (value is null || string.IsNullOrEmpty(spec.X)) return null;
        if (spec.Chart == "contour" && value is JsonValue jv && jv.TryGetValue<double>(out var number))
        {
            // A number on the axis → its X key.
            var match = Dataset(spec.Dataset).Domain(spec.X).FirstOrDefault(k =>
                k != Keys.Blank && double.TryParse(k, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d == number);
            if (match is null) return null;
            return new CrossFilter(plotId, spec.Dataset, spec.X, match);
        }
        return new CrossFilter(plotId, spec.Dataset, spec.X, Py.Str(value));
    }

    public PivotTable Pivot(string plotId)
    {
        var spec = Project.Plot(plotId);
        var (dsf, cross) = FiltersFor(spec);
        return Prepare.Pivot(spec, Dataset(spec.Dataset), dsf, cross);
    }
}
