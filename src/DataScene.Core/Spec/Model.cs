using System.Globalization;
using System.Text.Json.Nodes;
using static DataScene.Core.Spec.SpecJson;

namespace DataScene.Core.Spec;

/// <summary>Fixed choices, as in Python spec.py.</summary>
public static class Choices
{
    public const int SchemaVersion = 1;
    public static readonly string[] ChartTypes = ["scatter", "bar", "contour", "line", "box", "heatmap", "parcoords"];  // the chart buttons' order

    /// <summary>X × Rows (the colour field) grid of one value: no facets, no legend.</summary>
    public static readonly string[] GridCharts = ["heatmap", "contour"];
    public static readonly string[] Aggregations = ["mean", "median", "sum", "min", "max", "count"];
    public static readonly string[] FilterKinds = ["values", "range", "text"];
    public static readonly string[] Layouts = ["tabs", "grid"];
    public static readonly string[] SourceKinds = ["csv", "sqlite"];
    public static readonly string[] CsvColumnTypes = ["number", "category", "date", "text"];
    public static readonly string[] LegendPositions = ["auto", "top", "right", "bottom"];
    public static readonly int[] FontSizes = [10, 11, 12, 13, 14, 16, 18];

    /// <summary>Heatmap and contour colours; the first is the default.</summary>
    public static readonly string[] Colormaps = ["blues", "viridis", "hot_r", "jet", "rdbu_r"];
}

/// <summary>
/// kind "values": keep rows whose display key is in <see cref="Values"/>.
/// kind "range": keep Min &lt;= value &lt;= Max (numbers, or ISO dates for date fields); null = open end.
/// kind "text": keep rows whose value contains <see cref="Text"/> (case-insensitive).
/// </summary>
public sealed class Filter
{
    public required string Field { get; set; }
    public string Kind { get; set; } = "values";
    public List<string> Values { get; set; } = [];

    /// <summary>As written in the project file (a number, a text, or null), so it saves back unchanged.</summary>
    public JsonNode? Min { get; set; }

    public JsonNode? Max { get; set; }
    public string Text { get; set; } = "";

    public static Filter Of(string field, params string[] values) => new() { Field = field, Values = [.. values] };

    public JsonObject ToJson()
    {
        var d = new JsonObject { ["field"] = Field, ["kind"] = Kind };
        if (Kind == "values") d["values"] = new JsonArray(Values.Select(v => (JsonNode?)v).ToArray());
        else if (Kind == "range")
        {
            d["min"] = Clone(Min);
            d["max"] = Clone(Max);
        }
        else d["text"] = Text;
        return d;
    }

    public static Filter FromJson(JsonNode? node)
    {
        var d = RequireKeys(node, "filter", "field", "kind");
        CheckChoice(d["kind"], Choices.FilterKinds, "filter kind");
        var f = new Filter { Field = Str(d["field"], "filter field"), Kind = ChoiceValue(d["kind"]) };
        if (f.Kind == "values")
            f.Values = List(Get(d, "values", new JsonArray()), "filter values").Select(Py.Str).ToList();
        else if (f.Kind == "range")
        {
            f.Min = Clone(Get(d, "min", null));
            f.Max = Clone(Get(d, "max", null));
        }
        else f.Text = GetString(d, "text", "");
        return f;
    }

    public Filter Copy() => FromJson(ToJson());
}

/// <summary>
/// A selection on one axis of a parallel coordinates plot, made by dragging along the axis. A category axis keeps
/// the chosen keys (<see cref="Values"/>), a number axis its ranges. <see cref="Field"/> "" is the value axis (Y).
/// </summary>
public sealed class Brush
{
    public required string Field { get; set; }
    public List<string>? Values { get; set; }  // null on a number axis
    public List<(double Lo, double Hi)> Ranges { get; set; } = [];

    public JsonObject ToJson()
    {
        var d = new JsonObject { ["field"] = Field };
        if (Values is not null) d["values"] = new JsonArray(Values.Select(v => (JsonNode?)v).ToArray());
        else d["ranges"] = new JsonArray(Ranges.Select(r => (JsonNode?)new JsonArray(r.Lo, r.Hi)).ToArray());
        return d;
    }

    public static Brush FromJson(JsonNode? node)
    {
        var d = RequireKeys(node, "brush", "field");
        var b = new Brush { Field = d["field"] is JsonValue f && f.TryGetValue<string>(out var s) ? s : throw new SpecError("brush field must be a string") };
        if (d.TryGetPropertyValue("values", out var values)) b.Values = List(values, "brush values").Select(Py.Str).ToList();
        else
        {
            foreach (var r in List(Get(d, "ranges", new JsonArray()), "brush ranges"))
            {
                if (r is not JsonArray { Count: 2 } pair || !TryNumber(pair[0], out var lo) || !TryNumber(pair[1], out var hi))
                    throw new SpecError("a brush range must be a list of two numbers");
                b.Ranges.Add((Math.Min(lo, hi), Math.Max(lo, hi)));
            }
        }
        return b;
    }

    private static bool TryNumber(JsonNode? n, out double v)
    {
        v = 0;
        return n is JsonValue jv && !jv.TryGetValue<string>(out _) && !jv.TryGetValue<bool>(out _) && jv.TryGetValue(out v);
    }
}

public sealed class Style
{
    private static readonly string[] Keys =
        ["x_title", "y_title", "show_legend", "markers", "connect_points", "y_from_zero", "log_y", "font_size",
         "legend_pos", "gridlines", "colormap"];

    public string? XTitle { get; set; }  // null = automatic
    public string? YTitle { get; set; }
    public bool ShowLegend { get; set; } = true;
    public bool Markers { get; set; } = true;  // line charts
    public bool ConnectPoints { get; set; }    // scatter: join each series' points in X order
    public bool YFromZero { get; set; }
    public bool LogY { get; set; }
    public int FontSize { get; set; } = 12;
    public string LegendPos { get; set; } = "auto";  // auto = above the plot, or on the right when faceted
    public bool Gridlines { get; set; } = true;

    /// <summary>Heatmap / contour colours. Saved only when not the default: version 1.0.0 refuses the key.</summary>
    public string Colormap { get; set; } = Choices.Colormaps[0];

    public JsonObject ToJson()
    {
        var d = new JsonObject
        {
            ["x_title"] = XTitle, ["y_title"] = YTitle, ["show_legend"] = ShowLegend, ["markers"] = Markers,
            ["connect_points"] = ConnectPoints, ["y_from_zero"] = YFromZero, ["log_y"] = LogY, ["font_size"] = FontSize,
            ["legend_pos"] = LegendPos, ["gridlines"] = Gridlines,
        };
        if (Colormap != Choices.Colormaps[0]) d["colormap"] = Colormap;
        return d;
    }

    /// <summary>
    /// The options a style template carries: everything except the plot's own axis titles and colour map (chosen
    /// for its data).
    /// </summary>
    public JsonObject Template()
    {
        var d = ToJson();
        d.Remove("x_title");
        d.Remove("y_title");
        d.Remove("colormap");
        return d;
    }

    public static Style FromJson(JsonNode? node)
    {
        var d = FlatDict(node, "style", Keys);
        var s = new Style();
        if (d.TryGetPropertyValue("x_title", out var xt)) s.XTitle = xt is null ? null : Py.Str(xt);
        if (d.TryGetPropertyValue("y_title", out var yt)) s.YTitle = yt is null ? null : Py.Str(yt);
        if (d.TryGetPropertyValue("show_legend", out var v)) s.ShowLegend = Py.Truthy(v);
        if (d.TryGetPropertyValue("markers", out v)) s.Markers = Py.Truthy(v);
        if (d.TryGetPropertyValue("connect_points", out v)) s.ConnectPoints = Py.Truthy(v);
        if (d.TryGetPropertyValue("y_from_zero", out v)) s.YFromZero = Py.Truthy(v);
        if (d.TryGetPropertyValue("log_y", out v)) s.LogY = Py.Truthy(v);
        if (d.TryGetPropertyValue("gridlines", out v)) s.Gridlines = Py.Truthy(v);
        var legend = Get(d, "legend_pos", "auto");
        CheckChoice(legend, Choices.LegendPositions, "legend position");
        s.LegendPos = ChoiceValue(legend);
        if (d.TryGetPropertyValue("font_size", out var fs))
        {
            // Python: isinstance(fs, int) (True counts as 1) and 8 <= fs <= 24.
            var ok = fs is JsonValue jv && (jv.TryGetValue<bool>(out _) ? false
                     : Py.IsJsonInt(jv.ToJsonString()) && int.TryParse(jv.ToJsonString(), out var n) && n is >= 8 and <= 24);
            if (!ok) throw new SpecError($"font size must be a whole number from 8 to 24, got {Py.Repr(fs)}");
            s.FontSize = int.Parse(fs!.ToJsonString(), CultureInfo.InvariantCulture);
        }
        var colormap = Get(d, "colormap", Choices.Colormaps[0]);
        CheckChoice(colormap, Choices.Colormaps, "color map");
        s.Colormap = ChoiceValue(colormap);
        return s;
    }

    public Style Copy() => FromJson(ToJson());
}

public sealed class PlotSpec
{
    public required string Id { get; set; }
    public required string Dataset { get; set; }
    public string Title { get; set; } = "";
    public string Chart { get; set; } = "scatter";
    public string? X { get; set; }
    public string? Y { get; set; }
    public string Agg { get; set; } = "mean";
    public string? Color { get; set; }
    public string? Facet { get; set; }
    public List<Filter> Filters { get; set; } = [];
    public List<string> Hidden { get; set; } = [];  // colour values hidden from the plot (legend toggles)
    public List<string> Hover { get; set; } = [];   // extra fields shown in the hover label

    /// <summary>Parallel coordinates: the axes before the value axis (Y), left to right.</summary>
    public List<string> Axes { get; set; } = [];

    /// <summary>Parallel coordinates: number axes aggregated over each line's rows instead of splitting the lines.</summary>
    public List<string> AggregateAxes { get; set; } = [];

    /// <summary>Parallel coordinates: the axis selections; only lines inside every one are kept.</summary>
    public List<Brush> Brushes { get; set; } = [];

    public Style Style { get; set; } = new();

    public JsonObject ToJson()
    {
        var d = new JsonObject
        {
            ["id"] = Id, ["dataset"] = Dataset, ["title"] = Title, ["chart"] = Chart, ["x"] = X, ["y"] = Y, ["agg"] = Agg,
            ["color"] = Color, ["facet"] = Facet,
            ["filters"] = new JsonArray(Filters.Select(f => (JsonNode?)f.ToJson()).ToArray()),
            ["hidden"] = new JsonArray(Hidden.Select(h => (JsonNode?)h).ToArray()),
        };
        // Written only when used, so that older versions of either app read the file unchanged.
        if (Hover.Count > 0) d["hover"] = new JsonArray(Hover.Select(h => (JsonNode?)h).ToArray());
        if (Axes.Count > 0) d["axes"] = new JsonArray(Axes.Select(a => (JsonNode?)a).ToArray());
        if (AggregateAxes.Count > 0) d["aggregate_axes"] = new JsonArray(AggregateAxes.Select(a => (JsonNode?)a).ToArray());
        if (Brushes.Count > 0) d["brushes"] = new JsonArray(Brushes.Select(b => (JsonNode?)b.ToJson()).ToArray());
        d["style"] = Style.ToJson();
        return d;
    }

    public static PlotSpec FromJson(JsonNode? node)
    {
        var d = RequireKeys(node, "plot", "id", "dataset");
        var spec = new PlotSpec
        {
            Id = Str(d["id"], "plot id"),
            Dataset = Str(d["dataset"], "plot dataset"),
            Title = GetString(d, "title", ""),
        };
        var chart = Get(d, "chart", "scatter");
        spec.X = OptStr(Get(d, "x", null), "x");
        spec.Y = OptStr(Get(d, "y", null), "y");
        var agg = Get(d, "agg", "mean");
        spec.Color = OptStr(Get(d, "color", null), "color");
        spec.Facet = OptStr(Get(d, "facet", null), "facet");
        spec.Filters = List(Get(d, "filters", new JsonArray()), "filters").Select(Filter.FromJson).ToList();
        spec.Hidden = List(Get(d, "hidden", new JsonArray()), "hidden").Select(Py.Str).ToList();
        spec.Hover = List(Get(d, "hover", new JsonArray()), "hover").Select(h => Str(h, "hover field")).ToList();
        spec.Axes = List(Get(d, "axes", new JsonArray()), "axes").Select(a => Str(a, "axis field")).ToList();
        spec.AggregateAxes = List(Get(d, "aggregate_axes", new JsonArray()), "aggregate_axes").Select(a => Str(a, "axis field")).ToList();
        spec.Brushes = List(Get(d, "brushes", new JsonArray()), "brushes").Select(Brush.FromJson).ToList();
        spec.Style = Style.FromJson(Get(d, "style", new JsonObject()));
        CheckChoice(chart, Choices.ChartTypes, "chart type");
        CheckChoice(agg, Choices.Aggregations, "aggregation");
        spec.Chart = ChoiceValue(chart);
        spec.Agg = ChoiceValue(agg);
        return spec;
    }

    /// <summary>Parallel coordinates: add an axis at the right end (aggregated per line, or splitting the lines).</summary>
    public void AddAxis(string field, bool aggregate)
    {
        if (Axes.Contains(field)) return;
        Axes = [.. Axes, field];
        if (aggregate && !AggregateAxes.Contains(field)) AggregateAxes = [.. AggregateAxes, field];
    }

    /// <summary>Parallel coordinates: remove an axis with its aggregation setting and its brush.</summary>
    public void RemoveAxis(string field)
    {
        Axes = Axes.Where(a => a != field).ToList();
        AggregateAxes = AggregateAxes.Where(a => a != field).ToList();
        Brushes = Brushes.Where(b => b.Field != field).ToList();
    }

    public PlotSpec Copy(string? newId = null)
    {
        var c = FromJson(ToJson());
        if (newId is not null) c.Id = newId;
        return c;
    }
}

public sealed class CsvOptions
{
    private static readonly string[] Keys = ["delimiter", "decimal", "encoding", "header", "column_types"];

    public string? Delimiter { get; set; }  // null = sniff
    public string Decimal { get; set; } = ".";
    public string Encoding { get; set; } = "utf-8";
    public bool Header { get; set; } = true;
    public Dictionary<string, string> ColumnTypes { get; set; } = new();  // overrides of the detected type

    public JsonObject ToJson() => new()
    {
        ["delimiter"] = Delimiter, ["decimal"] = Decimal, ["encoding"] = Encoding, ["header"] = Header,
        ["column_types"] = new JsonObject(ColumnTypes.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
    };

    public static CsvOptions FromJson(JsonNode? node)
    {
        var d = FlatDict(node, "csv options", Keys);
        var o = new CsvOptions();
        if (d.TryGetPropertyValue("delimiter", out var v)) o.Delimiter = v is null ? null : Py.Str(v);
        if (d.TryGetPropertyValue("decimal", out v)) o.Decimal = Py.Str(v);
        if (d.TryGetPropertyValue("encoding", out v)) o.Encoding = Py.Str(v);
        if (d.TryGetPropertyValue("header", out v)) o.Header = Py.Truthy(v);
        if (d.TryGetPropertyValue("column_types", out v) && v is JsonObject types)
        {
            foreach (var (col, t) in types)
            {
                CheckChoice(t, Choices.CsvColumnTypes, $"column type of {Py.Repr(col)}");
                o.ColumnTypes[col] = ChoiceValue(t);
            }
        }
        return o;
    }
}

/// <summary>A column computed from an expression over the dataset's other fields (see Calc).</summary>
public sealed record CalcField(string Name, string Expr)
{
    public JsonObject ToJson() => new() { ["name"] = Name, ["expr"] = Expr };

    public static CalcField FromJson(JsonNode? node)
    {
        var d = RequireKeys(node, "calculated field", "name", "expr");
        return new CalcField(Str(d["name"], "calculated field name"), Str(d["expr"], "calculated field expression"));
    }
}

/// <summary>Where a dataset comes from. <see cref="Path"/> is stored relative to the project file when possible.</summary>
public sealed class DatasetRef
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Kind { get; set; }
    public required string Path { get; set; }
    public string? Table { get; set; }  // sqlite: a table or view …
    public string? Sql { get; set; }    // … or a query
    public CsvOptions Csv { get; set; } = new();
    public Dictionary<string, List<string>> CategoryOrders { get; set; } = new();  // e.g. channel: Low, Mid, High
    public List<CalcField> Calculated { get; set; } = [];  // evaluated in order; later ones may use earlier ones

    public JsonObject ToJson()
    {
        var d = new JsonObject
        {
            ["id"] = Id, ["name"] = Name, ["kind"] = Kind, ["path"] = Path, ["table"] = Table, ["sql"] = Sql,
        };
        if (Kind == "csv") d["csv"] = Csv.ToJson();
        d["category_orders"] = new JsonObject(CategoryOrders.Select(kv =>
            KeyValuePair.Create(kv.Key, (JsonNode?)new JsonArray(kv.Value.Select(x => (JsonNode?)x).ToArray()))));
        if (Calculated.Count > 0) d["calculated"] = new JsonArray(Calculated.Select(c => (JsonNode?)c.ToJson()).ToArray());
        return d;
    }

    /// <summary>What decides the loaded table: a change here means reading the source again.</summary>
    public string SourceKey() =>
        string.Join("\u0001", Kind, Path, Table ?? "\u0000", Sql ?? "\u0000",
                    Kind == "csv" ? Csv.ToJson().ToJsonString() : "\u0000");

    public CalcField? Calc(string name) => Calculated.FirstOrDefault(c => c.Name == name);

    public static DatasetRef FromJson(JsonNode? node)
    {
        var d = RequireKeys(node, "dataset", "id", "kind", "path");
        var id = Str(d["id"], "dataset id");
        var nameNode = Get(d, "name", null);
        var kind = d["kind"];
        var r = new DatasetRef
        {
            Id = id,
            Name = Py.Truthy(nameNode) ? Py.Str(nameNode) : Py.Str(d["id"]),
            Kind = ChoiceValue(kind),
            Path = Str(d["path"], "dataset path"),
        };
        r.Table = OptStr(Get(d, "table", null), "table");
        r.Sql = OptStr(Get(d, "sql", null), "sql");
        r.Csv = CsvOptions.FromJson(Get(d, "csv", new JsonObject()));
        if (Get(d, "category_orders", new JsonObject()) is JsonObject orders)
        {
            foreach (var (k, v) in orders)
                r.CategoryOrders[k] = List(v, "category order").Select(Py.Str).ToList();
        }
        r.Calculated = List(Get(d, "calculated", new JsonArray()), "calculated fields").Select(CalcField.FromJson).ToList();
        CheckChoice(kind, Choices.SourceKinds, "dataset kind");
        if (r.Calculated.Select(c => c.Name).Distinct().Count() != r.Calculated.Count)
            throw new SpecError($"dataset {Py.Repr(r.Id)}: calculated field names must be unique");
        if (r.Kind == "sqlite" && (r.Table is null) == (r.Sql is null))
            throw new SpecError($"dataset {Py.Repr(r.Id)}: a SQLite dataset needs exactly one of 'table' or 'sql'");
        return r;
    }

    public DatasetRef Copy() => FromJson(ToJson());
}

public sealed class Project
{
    public List<DatasetRef> Datasets { get; set; } = [];
    public List<PlotSpec> Plots { get; set; } = [];
    public Dictionary<string, List<Filter>> DatasetFilters { get; set; } = new();  // apply to every plot of a dataset
    public string Layout { get; set; } = "tabs";
    public string? ActivePlot { get; set; }
    public bool Linked { get; set; }  // cross-filtering between plots of the same dataset
    public int Version { get; set; } = Choices.SchemaVersion;

    public DatasetRef Dataset(string id) =>
        Datasets.FirstOrDefault(d => d.Id == id) ?? throw new KeyNotFoundException(Py.Repr(id));

    public PlotSpec Plot(string id) =>
        Plots.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException(Py.Repr(id));

    public string NewId(string prefix = "p")
    {
        var taken = Plots.Select(p => p.Id).Concat(Datasets.Select(d => d.Id)).ToHashSet();
        var n = 1;
        while (taken.Contains($"{prefix}{n}")) n++;
        return $"{prefix}{n}";
    }

    public JsonObject ToJson() => new()
    {
        ["version"] = Version,
        ["datasets"] = new JsonArray(Datasets.Select(d => (JsonNode?)d.ToJson()).ToArray()),
        ["dataset_filters"] = new JsonObject(DatasetFilters.Select(kv => KeyValuePair.Create(kv.Key,
            (JsonNode?)new JsonArray(kv.Value.Select(f => (JsonNode?)f.ToJson()).ToArray())))),
        ["plots"] = new JsonArray(Plots.Select(p => (JsonNode?)p.ToJson()).ToArray()),
        ["layout"] = Layout,
        ["active_plot"] = ActivePlot,
        ["linked"] = Linked,
    };

    public static Project FromJson(JsonNode? node)
    {
        if (node is not JsonObject d) throw new SpecError("a project must be a JSON object");
        var version = Get(d, "version", null);
        if (!IsVersion1(version))
            throw new SpecError($"unsupported project version {Py.Repr(version)} (this app reads version {Choices.SchemaVersion})");
        var p = new Project
        {
            Datasets = List(Get(d, "datasets", new JsonArray()), "datasets").Select(DatasetRef.FromJson).ToList(),
            Plots = List(Get(d, "plots", new JsonArray()), "plots").Select(PlotSpec.FromJson).ToList(),
        };
        if (Get(d, "dataset_filters", new JsonObject()) is JsonObject dsf)
        {
            foreach (var (k, v) in dsf)
                p.DatasetFilters[k] = List(v, "dataset filters").Select(Filter.FromJson).ToList();
        }
        var layout = Get(d, "layout", "tabs");
        p.ActivePlot = OptStr(Get(d, "active_plot", null), "active_plot");
        p.Linked = Py.Truthy(Get(d, "linked", false));
        CheckChoice(layout, Choices.Layouts, "layout");
        p.Layout = ChoiceValue(layout);
        var ids = p.Datasets.Select(x => x.Id).ToList();
        foreach (var plot in p.Plots)
        {
            if (!ids.Contains(plot.Dataset))
                throw new SpecError($"plot {Py.Repr(plot.Id)} uses unknown dataset {Py.Repr(plot.Dataset)}");
        }
        foreach (var (name, items) in new[] { ("dataset", ids), ("plot", p.Plots.Select(x => x.Id).ToList()) })
        {
            var dupes = items.GroupBy(i => i).Where(g => g.Count() > 1).Select(g => g.Key)
                             .Order(StringComparer.Ordinal).ToList();
            if (dupes.Count > 0) throw new SpecError($"duplicate {name} ids: {Py.ListRepr(dupes)}");
        }
        return p;
    }

    /// <summary>Python: version == 1 (so 1.0 and True also pass).</summary>
    private static bool IsVersion1(JsonNode? v)
    {
        if (v is not JsonValue jv) return false;
        if (jv.TryGetValue<bool>(out var b)) return b;
        if (jv.TryGetValue<string>(out _)) return false;
        return double.Parse(jv.ToJsonString(), CultureInfo.InvariantCulture) == Choices.SchemaVersion;
    }

    public Project Copy() => FromJson(ToJson());
}
