using System.Globalization;
using System.Text.Json.Nodes;
using DataScene.Core.Data;
using DataScene.Core.Pipeline;
using DataScene.Core.Spec;

namespace DataScene.Core.Figures;

/// <summary>PlotData → Plotly figure JSON for Plotly.react, as Python figures.py builds it.</summary>
public static class FigureBuilder
{
    public static readonly string[] Palette = ["#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#6250d6", "#e34948"];
    public const string OverflowColor = "#a3a29d";  // colour values beyond the 8 palette slots (never cycle the palette)

    public static readonly string[] HeatRamp =
        ["#cde2fb", "#b7d3f6", "#9ec5f4", "#6da7ec", "#5598e7", "#256abf", "#1c5cab", "#184f95", "#0d366b"];

    /// <summary>
    /// Heatmap and contour colour maps (style colormap), low → high, as Plotly colorscales (position, colour).
    /// Except "blues" (the app's ramp) they follow matplotlib's maps of the same name; hot_r and jet are piecewise
    /// linear there, so their break points are exact. As Python figures.COLORMAPS.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, (double Pos, string Color)[]> Colormaps =
        new Dictionary<string, (double, string)[]>
        {
            ["blues"] = Even(HeatRamp),
            ["viridis"] = Even(["#440154", "#482878", "#3e4989", "#31688e", "#26828e", "#1f9e89", "#35b779", "#6ece58", "#b5de2b", "#fde725"]),
            ["hot_r"] = [(0.0, "#ffffff"), (0.253968, "#ffff00"), (0.634921, "#ff0000"), (1.0, "#0b0000")],
            ["jet"] =
            [
                (0.0, "#000080"), (0.11, "#0000ff"), (0.125, "#0000ff"), (0.34, "#00dbff"), (0.35, "#00e5f7"), (0.375, "#15ffe2"),
                (0.64, "#efff08"), (0.65, "#f7f600"), (0.66, "#ffec00"), (0.89, "#ff1300"), (0.91, "#e80000"), (1.0, "#800000"),
            ],
            ["rdbu_r"] = Even(["#053061", "#2166ac", "#4393c3", "#92c5de", "#d1e5f0", "#f7f7f7", "#fddbc7", "#f4a582", "#d6604d",
                               "#b2182b", "#67001f"]),
        };

    private static (double, string)[] Even(string[] colors) =>
        colors.Select((c, i) => ((double)i / (colors.Length - 1), c)).ToArray();

    private static JsonArray Colorscale(string name) =>
        new(Colormaps[name].Select(s => (JsonNode?)new JsonArray(JsonValue.Create(s.Pos), s.Color)).ToArray());

    public const int ScatterGlThreshold = 5000;
    public const double FacetGap = 0.04;
    public const string Grid = "#e1e0d9", AxisLine = "#c3c2b7", Ink = "#0b0b0b";
    public const string LinkColor = "#1c5cab";
    public const double Faded = 0.22;
    public const int HoverListMax = 3;  // an aggregated point lists up to this many values of a hover field

    public static JsonObject Config() => new()
    {
        ["responsive"] = true, ["displaylogo"] = false, ["modeBarButtonsToRemove"] = Arr("lasso2d", "select2d"),
    };

    /// <summary>
    /// highlight = (field, value): emphasise that value (the selection of a cross-filter source plot).
    /// note: a short line after the title, e.g. "linked: band = B7".
    /// </summary>
    public static JsonObject Build(PlotData data, (string Field, string Value)? highlight = null, string? note = null)
    {
        var spec = data.Spec;
        JsonObject fig;
        if (data.NRows == 0)
        {
            fig = MessageFigure(spec.Title, "No rows match the current filters");
        }
        else
        {
            var colors = ColorMap(data);
            var (traces, layout) = spec.Chart switch
            {
                "line" => Line(data, colors),
                "bar" => Bar(data, colors),
                "box" => Box(data, colors),
                "scatter" => Scatter(data, colors),
                "contour" => Contour(data),
                "parcoords" => Parcoords(data),
                _ => Heatmap(data),
            };
            fig = new JsonObject { ["data"] = traces, ["layout"] = layout, ["config"] = Config() };
            if (highlight is { } h) Highlight(fig, data, h.Field, h.Value);
        }
        if (note is not null)
        {
            var layout = fig["layout"]!.AsObject();
            if (layout["title"] is not JsonObject title)
            {
                title = new JsonObject { ["text"] = "" };
                layout["title"] = title;
            }
            var text = title["text"]?.GetValue<string>() ?? "";
            title["text"] = $"{text}   <span style='font-size:11px;color:{LinkColor}'>· {note}</span>";
        }
        return fig;
    }

    private static void Highlight(JsonObject fig, PlotData data, string field, string value)
    {
        var spec = data.Spec;
        if (spec.Chart == "parcoords") return;  // its lines are not clicked: never a cross-filter source
        if (field == spec.Color && !Choices.GridCharts.Contains(spec.Chart))
        {
            foreach (var t in fig["data"]!.AsArray())
            {
                if (t!["meta"]?.GetValue<string>() != value) t["opacity"] = Faded;
            }
            return;
        }
        JsonObject Band() => new()
        {
            ["type"] = "rect", ["layer"] = "below", ["line"] = new JsonObject { ["width"] = 0 }, ["fillcolor"] = "rgba(28,92,171,0.12)",
        };
        JsonObject Outline(JsonObject b)
        {
            b["layer"] = "above";
            b["fillcolor"] = "rgba(0,0,0,0)";
            b["line"] = new JsonObject { ["width"] = 2, ["color"] = LinkColor };
            return b;
        }
        var layout = fig["layout"]!.AsObject();
        if (layout["shapes"] is not JsonArray shapes)
        {
            shapes = [];
            layout["shapes"] = shapes;
        }
        if (spec.Chart == "contour")  // numeric axes: outline the strip half-way to the neighbouring values
        {
            if (field == spec.Color && data.ColorKeys.Contains(value) && value != Keys.Blank)
            {
                var (y0, y1) = NumericSpan(NumericKeys(data.ColorKeys).Select(kv => kv.Value).ToList(), ParseKey(value));
                var b = Band();
                b["xref"] = "paper"; b["x0"] = 0; b["x1"] = 1; b["yref"] = "y"; b["y0"] = y0; b["y1"] = y1;
                shapes.Add(Outline(b));
            }
            else if (field == spec.X && data.XKeys.Contains(value) && value != Keys.Blank)
            {
                var (cx0, cx1) = NumericSpan(NumericKeys(data.XKeys).Select(kv => kv.Value).ToList(), ParseKey(value));
                var b = Band();
                b["xref"] = "x"; b["x0"] = cx0; b["x1"] = cx1; b["yref"] = "paper"; b["y0"] = 0; b["y1"] = 1;
                shapes.Add(Outline(b));
            }
            return;
        }
        if (spec.Chart == "heatmap" && field == spec.Color && data.ColorKeys.Contains(value))
        {
            var i = data.ColorKeys.IndexOf(value);
            var b = Band();
            b["xref"] = "paper"; b["x0"] = 0; b["x1"] = 1; b["yref"] = "y"; b["y0"] = i - 0.5; b["y1"] = i + 0.5;
            shapes.Add(Outline(b));
            return;
        }
        if (field != spec.X || !data.XKeys.Contains(value) || spec.Chart == "scatter") return;
        var idx = data.XKeys.IndexOf(value);
        var info = data.Dataset.Field(spec.X!);
        double x0, x1;
        if (spec.Chart == "line" && info.Dtype == "number" && !info.IsMeasure)
        {
            // A real numeric axis: band half-way to the neighbours.
            if (value == Keys.Blank) return;
            var xs = data.XKeys.Where(k => k != Keys.Blank).Select(ParseKey).ToList();
            var v = ParseKey(value);
            var gaps = xs.Zip(xs.Skip(1), (a, b) => b - a).ToList();
            var gap = gaps.Count > 0 ? gaps.Min() : (Math.Abs(v) is var av && av != 0 ? av : 1.0);
            (x0, x1) = (v - gap / 2, v + gap / 2);
        }
        else
        {
            (x0, x1) = (idx - 0.5, idx + 0.5);  // category axis: positions 0, 1, 2, …
        }
        if (spec.Chart == "heatmap")
        {
            var b = Band();
            b["xref"] = "x"; b["x0"] = x0; b["x1"] = x1; b["yref"] = "paper"; b["y0"] = 0; b["y1"] = 1;
            shapes.Add(Outline(b));
            return;
        }
        for (var n = 0; n < Math.Max(1, data.FacetKeys.Count); n++)
        {
            var b = Band();
            b["xref"] = n == 0 ? "x" : $"x{n + 1}"; b["x0"] = x0; b["x1"] = x1; b["yref"] = "paper"; b["y0"] = 0; b["y1"] = 1;
            shapes.Add(b);
        }
    }

    private static double ParseKey(string k) => double.Parse(k, NumberStyles.Float, CultureInfo.InvariantCulture);

    // ---- shared pieces ----

    internal static JsonArray Arr(params string[] items) => new(items.Select(s => (JsonNode?)s).ToArray());

    private static JsonArray Arr(IEnumerable<string> items) => new(items.Select(s => (JsonNode?)s).ToArray());

    private static JsonNode? Num(double v) => double.IsNaN(v) || double.IsInfinity(v) ? null : JsonValue.Create(v);

    private static JsonArray Nums(IEnumerable<double> values) => new(values.Select(Num).ToArray());

    /// <summary>A cell as JSON, as Python's _clean of a column's values: blanks are null.</summary>
    private static JsonNode? Cell(Column c, int row) => c.Kind switch
    {
        ColumnKind.Number => Num(c.Numbers![row]),
        ColumnKind.Text => c.Texts![row],
        ColumnKind.Bool => c.Bools![row] is { } b ? JsonValue.Create(b) : null,
        _ => c.Dates![row] is { } d ? Keys.FormatDate(d) : null,
    };

    private static Dictionary<string, string> ColorMap(PlotData data)
    {
        if (data.Spec.Color is null) return new() { [""] = Palette[0] };
        var domain = data.Dataset.Domain(data.Spec.Color);
        var map = new Dictionary<string, string>();
        foreach (var k in data.ColorKeys)
        {
            var i = domain.IndexOf(k);
            map[k] = i < Palette.Length ? Palette[i] : OverflowColor;
        }
        if (map.Values.Any(c => c == OverflowColor))
        {
            data.Warnings.Add($"{data.Spec.Color} has more than {Palette.Length} values: the extra ones are grey. "
                              + "Filter it or use it as a facet instead.");
        }
        return map;
    }

    private static List<string> Series(PlotData d) => d.ColorKeys.Count > 0 ? d.ColorKeys : [""];

    private static List<string> Panels(PlotData d) => d.FacetKeys.Count > 0 ? d.FacetKeys : [""];

    private static JsonObject Axis(string title, JsonObject? extra = null)
    {
        var a = new JsonObject
        {
            ["title"] = new JsonObject { ["text"] = title }, ["gridcolor"] = Grid, ["linecolor"] = AxisLine,
            ["zeroline"] = false, ["automargin"] = true,
        };
        Merge(a, extra);
        return a;
    }

    /// <summary>dict.update: replace or add each key of <paramref name="extra"/> (deep copies).</summary>
    private static void Merge(JsonObject target, JsonObject? extra)
    {
        if (extra is null) return;
        foreach (var (k, v) in extra) target[k] = v?.DeepClone();
    }

    // Where the legend goes. "top" sits above the plot area, under the title; "bottom" at the foot of the figure.
    private static JsonObject LegendPlace(string pos) => pos switch
    {
        "top" => new() { ["orientation"] = "h", ["x"] = 0, ["y"] = 1.0, ["yanchor"] = "bottom" },
        "right" => new() { ["orientation"] = "v", ["x"] = 1.01, ["y"] = 1.0, ["yanchor"] = "top" },
        _ => new() { ["orientation"] = "h", ["x"] = 0, ["xref"] = "paper", ["y"] = 0, ["yref"] = "container", ["yanchor"] = "bottom" },
    };

    // Facet titles take the strip above the panels, so a faceted plot never puts its legend on top.
    private static string LegendPos(string pos, bool faceted) =>
        pos == "auto" ? (faceted ? "right" : "top") : pos == "top" && faceted ? "right" : pos;

    private static JsonObject BaseLayout(PlotData data, JsonObject xAxis, JsonObject yAxis, JsonObject? extra = null)
    {
        var spec = data.Spec;
        var style = spec.Style;
        var faceted = data.FacetKeys.Count > 0;
        var fs = style.FontSize;
        var legend = LegendPlace(LegendPos(style.LegendPos, faceted));
        legend["title"] = new JsonObject { ["text"] = spec.Color ?? "" };
        var layout = new JsonObject
        {
            ["title"] = new JsonObject
            {
                ["text"] = spec.Title, ["x"] = 0, ["xref"] = "paper", ["xanchor"] = "left",
                ["font"] = new JsonObject { ["size"] = fs + 3 },
            },
            ["font"] = new JsonObject { ["family"] = "Segoe UI, system-ui, sans-serif", ["size"] = fs, ["color"] = Ink },
            ["paper_bgcolor"] = "#ffffff", ["plot_bgcolor"] = "#ffffff",
            ["margin"] = new JsonObject { ["l"] = 64, ["r"] = 16, ["t"] = (faceted ? 80 : 72) + 2 * (fs - 12), ["b"] = 56 },
            ["showlegend"] = style.ShowLegend && data.ColorKeys.Count > 0,
            ["legend"] = legend,
            ["hoverlabel"] = new JsonObject
            {
                ["bgcolor"] = "#ffffff", ["bordercolor"] = "#dddcd6", ["font"] = new JsonObject { ["color"] = Ink },
            },
            ["colorway"] = Arr(Palette),
        };
        Merge(layout, extra);
        var y = Axis(data.YLabel, new JsonObject { ["showgrid"] = style.Gridlines });
        Merge(y, yAxis);
        if (style.LogY) y["type"] = "log";
        else if (style.YFromZero) y["rangemode"] = "tozero";
        layout["yaxis"] = y;

        var panels = Panels(data);
        var width = (1 - FacetGap * (panels.Count - 1)) / panels.Count;
        var annotations = new JsonArray();
        for (var i = 0; i < panels.Count; i++)
        {
            var x0 = i * (width + FacetGap);
            var axExtra = new JsonObject { ["showgrid"] = style.Gridlines };
            Merge(axExtra, xAxis);
            var ax = Axis(i == panels.Count / 2 || panels.Count == 1 ? data.XLabel : "", axExtra);
            ax["domain"] = new JsonArray(x0, x0 + width);
            ax["anchor"] = "y";
            layout[i == 0 ? "xaxis" : $"xaxis{i + 1}"] = ax;
            if (faceted)
            {
                annotations.Add(new JsonObject
                {
                    ["text"] = $"{spec.Facet} = {panels[i]}", ["xref"] = "paper", ["yref"] = "paper",
                    ["x"] = x0 + width / 2, ["y"] = 1.0, ["xanchor"] = "center", ["yanchor"] = "bottom",
                    ["showarrow"] = false, ["font"] = new JsonObject { ["size"] = fs },
                });
            }
        }
        if (faceted) layout["annotations"] = annotations;
        return layout;
    }

    private static JsonObject TraceCommon(PlotData data, string key, int panel)
    {
        var t = new JsonObject
        {
            ["name"] = key.Length > 0 ? key : data.YLabel, ["legendgroup"] = key, ["showlegend"] = panel == 0,
            ["xaxis"] = panel == 0 ? "x" : $"x{panel + 1}", ["yaxis"] = "y", ["meta"] = key,
        };
        if (key.Length > 0 && data.Spec.Hidden.Contains(key)) t["visible"] = "legendonly";
        return t;
    }

    /// <summary>Line charts: numeric X on a real axis; anything else stays categorical.</summary>
    private static JsonArray XValues(PlotData data, List<string> keys)
    {
        var info = data.Dataset.Field(data.Spec.X!);
        if (info.Dtype == "number" && !info.IsMeasure)
            return new JsonArray(keys.Select(k => k == Keys.Blank ? null : JsonValue.Create(ParseKey(k))).ToArray<JsonNode?>());
        return Arr(keys);
    }

    /// <summary>Contour axes: the keys of a number field with their values, in value order; blanks have no place.</summary>
    private static List<(string Key, double Value)> NumericKeys(IEnumerable<string> keys) =>
        keys.Where(k => k != Keys.Blank).Select(k => (k, ParseKey(k))).OrderBy(kv => kv.Item2).ToList();

    /// <summary>The strip around v on a numeric axis: half the smallest gap between values on each side.</summary>
    private static (double, double) NumericSpan(List<double> values, double v)
    {
        var gaps = values.Zip(values.Skip(1), (a, b) => b - a).ToList();
        var gap = gaps.Count > 0 ? gaps.Min() : (Math.Abs(v) is var av && av != 0 ? av : 1.0);
        return (v - gap / 2, v + gap / 2);
    }

    private static JsonObject CategoryAxis(IEnumerable<string> keys) => new()
    {
        ["type"] = "category", ["categoryorder"] = "array", ["categoryarray"] = Arr(keys),
    };

    /// <summary>A series' aggregated values along X. A missing combination is 0 for a count, else a gap.</summary>
    private static List<double> AggLookup(PlotData data, string facet, string key)
    {
        var byX = data.Table!.Where(r => r.Facet == facet && r.Color == key).ToDictionary(r => r.X, r => r.Value);
        var fill = data.Spec.Agg == "count" ? 0 : double.NaN;
        return data.XKeys.Select(x => byX.TryGetValue(x, out var v) ? (double.IsNaN(v) ? fill : v) : fill).ToList();
    }

    // ---- hover fields ----

    private static List<string> HoverFields(PlotData d) =>
        d.Spec.Hover.Where(d.Dataset.Schema.ContainsKey).ToList();  // a field no longer in the data is skipped

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Raw charts: one hover label per row (positions in PlotData's rows), e.g. "temp_C: 25&lt;br&gt;vbat_V: 3.3".</summary>
    private static JsonArray? HoverRows(PlotData data, IReadOnlyList<int> positions)
    {
        var fields = HoverFields(data);
        if (fields.Count == 0) return null;
        var cols = fields.Select(data.Dataset.TextsOf).ToList();
        return Arr(positions.Select(i =>
            string.Join("<br>", fields.Select((f, k) => $"{Esc(f)}: {Esc(cols[k][data.Rows[i]])}"))));
    }

    /// <summary>Aggregated charts: one hover label per (facet, colour, X) point, summing up the point's rows.</summary>
    private static Dictionary<(string Facet, string Color, string X), string> HoverPoints(PlotData data)
    {
        var result = new Dictionary<(string, string, string), string>();
        var fields = HoverFields(data);
        if (fields.Count == 0 || data.XKey is null) return result;
        var groups = new Dictionary<(string, string, string), List<int>>();
        for (var i = 0; i < data.NRows; i++)
        {
            var key = (data.FacetKey[i], data.ColorKey[i], data.XKey[i]);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(i);
        }
        var cols = fields.Select(data.Dataset.TextsOf).ToList();
        foreach (var (key, positions) in groups)
            result[key] = string.Join("<br>", fields.Select((f, k) => $"{Esc(f)}: {Esc(Summary(data, f, cols[k], positions))}"));
        return result;
    }

    /// <summary>The values of a field among a point's rows: the value, a numeric range, or the first few values.</summary>
    private static string Summary(PlotData data, string name, string[] texts, List<int> positions)
    {
        var distinct = new List<string>();
        var seen = new HashSet<string>();
        foreach (var i in positions)
        {
            var s = texts[data.Rows[i]];
            if (seen.Add(s)) distinct.Add(s);
        }
        if (distinct.Count == 1) return distinct[0];
        if (data.Dataset.Field(name).IsNumber)
        {
            var col = data.Dataset.Table[name].Numbers!;
            var nums = positions.Select(i => col[data.Rows[i]]).Where(v => !double.IsNaN(v)).ToList();
            if (nums.Distinct().Count() >= 2)
                return $"{Keys.FormatNumber(nums.Min())} – {Keys.FormatNumber(nums.Max())} ({distinct.Count} values)";
        }
        var shown = string.Join(", ", distinct.Take(HoverListMax));
        return distinct.Count <= HoverListMax ? shown : $"{shown}, … ({distinct.Count} values)";
    }

    private static JsonArray PointLabels(Dictionary<(string, string, string), string> hover, string facet, string key, List<string> xKeys) =>
        Arr(xKeys.Select(x => hover.GetValueOrDefault((facet, key, x), "")));

    // ---- chart types ----

    private static (JsonArray, JsonObject) Line(PlotData data, Dictionary<string, string> colors)
    {
        var traces = new JsonArray();
        var info = data.Dataset.Field(data.Spec.X!);
        var numericX = info.Dtype is "number" or "date" && !info.IsMeasure;
        var hover = HoverPoints(data);
        var panels = Panels(data);
        for (var pi = 0; pi < panels.Count; pi++)
        {
            foreach (var key in Series(data))
            {
                var t = TraceCommon(data, key, pi);
                t["type"] = "scatter";
                t["mode"] = data.Spec.Style.Markers ? "lines+markers" : "lines";
                t["x"] = XValues(data, data.XKeys);
                t["y"] = Nums(AggLookup(data, panels[pi], key));
                t["customdata"] = Arr(data.XKeys);
                t["line"] = new JsonObject { ["width"] = 2, ["color"] = colors[key] };
                t["marker"] = new JsonObject
                {
                    ["size"] = 8, ["color"] = colors[key],
                    ["line"] = new JsonObject { ["width"] = 1.5, ["color"] = "#ffffff" },
                };
                if (hover.Count > 0) t["hovertext"] = PointLabels(hover, panels[pi], key, data.XKeys);
                traces.Add(t);
            }
        }
        var xAxis = numericX ? new JsonObject() : CategoryAxis(data.XKeys);
        if (info.Dtype == "number" && !info.IsMeasure)
            xAxis["tickvals"] = new JsonArray(XValues(data, data.XKeys).Where(v => v is not null).Select(v => v!.DeepClone()).ToArray());
        return (traces, BaseLayout(data, xAxis, new JsonObject(), new JsonObject { ["hovermode"] = "x unified" }));
    }

    private static (JsonArray, JsonObject) Bar(PlotData data, Dictionary<string, string> colors)
    {
        var traces = new JsonArray();
        var hover = HoverPoints(data);
        var panels = Panels(data);
        for (var pi = 0; pi < panels.Count; pi++)
        {
            foreach (var key in Series(data))
            {
                var t = TraceCommon(data, key, pi);
                t["type"] = "bar";
                t["x"] = Arr(data.XKeys);
                t["y"] = Nums(AggLookup(data, panels[pi], key));
                t["customdata"] = Arr(data.XKeys);
                t["marker"] = new JsonObject { ["color"] = colors[key], ["cornerradius"] = 4 };
                if (hover.Count > 0) t["hovertext"] = PointLabels(hover, panels[pi], key, data.XKeys);
                traces.Add(t);
            }
        }
        var extra = new JsonObject
        {
            ["barmode"] = "group", ["bargap"] = 0.26, ["bargroupgap"] = 0.06, ["hovermode"] = "x unified",
        };
        return (traces, BaseLayout(data, CategoryAxis(data.XKeys), new JsonObject(), extra));
    }

    /// <summary>Positions (in PlotData's filtered rows) of one panel and series, in row order.</summary>
    private static List<int> Subset(PlotData data, string facet, string key) =>
        Enumerable.Range(0, data.NRows).Where(i => data.FacetKey[i] == facet && data.ColorKey[i] == key).ToList();

    private static (JsonArray, JsonObject) Box(PlotData data, Dictionary<string, string> colors)
    {
        var traces = new JsonArray();
        var y = data.Dataset.Table[data.Spec.Y!];
        var panels = Panels(data);
        for (var pi = 0; pi < panels.Count; pi++)
        {
            foreach (var key in Series(data))
            {
                var sub = Subset(data, panels[pi], key);
                var t = TraceCommon(data, key, pi);
                t["type"] = "box";
                t["x"] = Arr(sub.Select(i => data.XKey![i]));
                t["y"] = new JsonArray(sub.Select(i => Cell(y, data.Rows[i])).ToArray());
                t["marker"] = new JsonObject { ["color"] = colors[key], ["size"] = 4 };
                t["line"] = new JsonObject { ["width"] = 1.5 };
                t["boxpoints"] = "outliers";
                if (HoverRows(data, sub) is { } labels) t["hovertext"] = labels;  // shown on the outlier points
                traces.Add(t);
            }
        }
        return (traces, BaseLayout(data, CategoryAxis(data.XKeys), new JsonObject(), new JsonObject { ["boxmode"] = "group" }));
    }

    private static (JsonArray, JsonObject) Scatter(PlotData data, Dictionary<string, string> colors)
    {
        var traceType = data.NRows > ScatterGlThreshold ? "scattergl" : "scatter";
        var connect = data.Spec.Style.ConnectPoints;
        var xOrder = data.XKeys.Select((k, i) => (k, i)).ToDictionary(p => p.k, p => p.i);
        var y = data.Dataset.Table[data.Spec.Y!];
        var traces = new JsonArray();
        var panels = Panels(data);
        for (var pi = 0; pi < panels.Count; pi++)
        {
            foreach (var key in Series(data))
            {
                var sub = Subset(data, panels[pi], key);
                if (connect)
                {
                    // A line through the points must run along X, not in row order (stable; blanks last).
                    sub = data.XKey is not null
                        ? sub.OrderBy(i => xOrder[data.XKey[i]]).ToList()
                        : sub.OrderBy(i => double.IsNaN(data.XValue![i]) ? 1 : 0).ThenBy(i => double.IsNaN(data.XValue![i]) ? 0 : data.XValue[i]).ToList();
                }
                var t = TraceCommon(data, key, pi);
                t["type"] = traceType;
                t["mode"] = connect ? "lines+markers" : "markers";
                t["x"] = data.XKeys.Count == 0
                    ? Nums(sub.Select(i => data.XValue![i]))
                    : Arr(sub.Select(i => data.XKey![i]));
                t["y"] = new JsonArray(sub.Select(i => Cell(y, data.Rows[i])).ToArray());
                t["marker"] = new JsonObject
                {
                    ["size"] = 7, ["color"] = colors[key], ["opacity"] = 0.75,
                    ["line"] = new JsonObject { ["width"] = 0.75, ["color"] = "#ffffff" },
                };
                if (connect) t["line"] = new JsonObject { ["width"] = 1.5, ["color"] = colors[key] };
                if (HoverRows(data, sub) is { } labels) t["hovertext"] = labels;
                traces.Add(t);
            }
        }
        var xAxis = data.XKeys.Count > 0 ? CategoryAxis(data.XKeys) : new JsonObject();
        return (traces, BaseLayout(data, xAxis, new JsonObject(), new JsonObject { ["hovermode"] = "closest" }));
    }

    private static (JsonArray, JsonObject) Heatmap(PlotData data)
    {
        var rows = data.ColorKeys.Count > 0 ? data.ColorKeys : [""];
        var cells = data.Table!.GroupBy(r => (r.Color, r.X)).ToDictionary(g => g.Key, g => g.First().Value);
        var fill = data.Spec.Agg == "count" ? 0 : double.NaN;
        var z = new JsonArray(rows.Select(r => (JsonNode?)Nums(data.XKeys.Select(x =>
            cells.TryGetValue((r, x), out var v) && !double.IsNaN(v) ? v : fill))).ToArray());
        var yLabels = rows.Select(r => r.Length > 0 ? r : data.YLabel).ToList();
        var nCells = rows.Count * data.XKeys.Count;
        var trace = new JsonObject
        {
            ["type"] = "heatmap", ["x"] = Arr(data.XKeys), ["y"] = Arr(yLabels), ["z"] = z,
            ["customdata"] = new JsonArray(rows.Select(_ => (JsonNode?)Arr(data.XKeys)).ToArray()),
            ["colorscale"] = Colorscale(data.Spec.Style.Colormap),
            ["colorbar"] = new JsonObject
            {
                ["title"] = new JsonObject { ["text"] = data.YLabel }, ["thickness"] = 12, ["outlinewidth"] = 0,
            },
            ["xgap"] = 2, ["ygap"] = 2, ["hoverongaps"] = false,
        };
        if (nCells <= 200)
        {
            trace["texttemplate"] = "%{z:.3~g}";
            trace["textfont"] = new JsonObject { ["size"] = 11 };
        }
        var hover = HoverPoints(data);
        if (hover.Count > 0)
            trace["hovertext"] = new JsonArray(rows.Select(r => (JsonNode?)PointLabels(hover, "", r, data.XKeys)).ToArray());
        var yAxis = CategoryAxis(yLabels);
        yAxis["autorange"] = "reversed";
        yAxis["title"] = new JsonObject { ["text"] = data.Spec.Color ?? "" };
        var layout = BaseLayout(data, CategoryAxis(data.XKeys), yAxis);
        layout["showlegend"] = false;
        layout["plot_bgcolor"] = "#ffffff";
        return (new JsonArray(trace), layout);
    }

    /// <summary>X × Rows (both numbers) → aggregated Y, drawn as filled contours. Missing cells are interpolated.</summary>
    private static (JsonArray, JsonObject) Contour(PlotData data)
    {
        var xs = NumericKeys(data.XKeys);
        var rows = NumericKeys(data.ColorKeys);
        var cells = data.Table!.GroupBy(r => (r.Color, r.X)).ToDictionary(g => g.Key, g => g.First().Value);
        var fill = data.Spec.Agg == "count" ? 0 : double.NaN;
        var z = new JsonArray(rows.Select(r => (JsonNode?)Nums(xs.Select(x =>
            cells.TryGetValue((r.Key, x.Key), out var v) && !double.IsNaN(v) ? v : fill))).ToArray());
        if (xs.Count < 2 || rows.Count < 2)
            data.Warnings.Add("A contour plot needs at least two X values and two Rows values");
        var xKeys = xs.Select(x => x.Key).ToList();
        var trace = new JsonObject
        {
            ["type"] = "contour", ["x"] = Nums(xs.Select(x => x.Value)), ["y"] = Nums(rows.Select(r => r.Value)), ["z"] = z,
            ["customdata"] = new JsonArray(rows.Select(_ => (JsonNode?)Arr(xKeys)).ToArray()),
            ["colorscale"] = Colorscale(data.Spec.Style.Colormap),
            ["colorbar"] = new JsonObject
            {
                ["title"] = new JsonObject { ["text"] = data.YLabel }, ["thickness"] = 12, ["outlinewidth"] = 0,
            },
            // White labels with a contrasting shadow: readable on the light and the dark ends of the ramp.
            ["contours"] = new JsonObject
            {
                ["showlabels"] = true, ["labelfont"] = new JsonObject { ["size"] = 10, ["color"] = "#ffffff", ["shadow"] = "auto" },
            },
            ["line"] = new JsonObject { ["width"] = 0.5, ["color"] = "rgba(255,255,255,0.6)" },
            ["connectgaps"] = true, ["hoverongaps"] = false,
        };
        var hover = HoverPoints(data);
        if (hover.Count > 0)
            trace["hovertext"] = new JsonArray(rows.Select(r => (JsonNode?)PointLabels(hover, "", r.Key, xKeys)).ToArray());
        var yAxis = new JsonObject { ["title"] = new JsonObject { ["text"] = data.Spec.Color ?? "" } };
        var layout = BaseLayout(data, new JsonObject(), yAxis);
        layout["showlegend"] = false;
        layout["plot_bgcolor"] = "#ffffff";
        return (new JsonArray(trace), layout);
    }

    public const string Unselected = "#d3d2cc";  // parcoords lines outside the brushes
    public const int MaxAxisTicks = 25;  // a number axis that splits the lines labels each of up to this many values

    /// <summary>
    /// Parallel coordinates: one vertical axis per field, a line per combination of the category axes, coloured by
    /// the value axis (last). Brushes become constraint ranges; the page reports new ones and axis moves back.
    /// </summary>
    private static (JsonArray, JsonObject) Parcoords(PlotData data)
    {
        var spec = data.Spec;
        var style = spec.Style;
        var fs = style.FontSize;
        var axes = data.ParAxes!;
        var lines = data.Lines!;
        var dims = new JsonArray();
        for (var a = 0; a < axes.Count; a++)
        {
            var axis = axes[a];
            var d = new JsonObject
            {
                ["label"] = axis.Label, ["name"] = axis.Field, ["values"] = Nums(lines.Select(l => l.Coords[a])),
            };
            var brush = spec.Brushes.FirstOrDefault(b => b.Field == axis.Field);
            if (axis.Keys is { } keys)
            {
                d["tickvals"] = new JsonArray(Enumerable.Range(0, keys.Count).Select(i => (JsonNode?)i).ToArray());
                d["ticktext"] = Arr(ShortKeys(keys));
                d["range"] = new JsonArray(-0.3, keys.Count - 0.7);
                if (brush?.Values is { } chosen) d["constraintrange"] = Constraint(KeyRuns(keys, chosen));
            }
            else
            {
                var present = lines.Select(l => l.Coords[a]).Where(v => !double.IsNaN(v)).ToList();
                if (present.Count > 0 && present.Min() == present.Max())  // one value: centre it
                    d["range"] = new JsonArray(present[0] - 1, present[0] + 1);
                var distinct = present.Distinct().Order().ToList();
                if (axis.Split && distinct.Count is > 1 and <= MaxAxisTicks)  // a swept setting: a tick per value
                {
                    d["tickvals"] = Nums(distinct);
                    d["ticktext"] = Arr(distinct.Select(Keys.FormatNumber));
                }
                if (brush is { Values: null, Ranges.Count: > 0 }) d["constraintrange"] = Constraint(brush.Ranges);
            }
            dims.Add(d);
        }
        var values = lines.Select(l => l.Value).Where(v => !double.IsNaN(v)).ToList();
        var line = new JsonObject
        {
            ["color"] = Nums(lines.Select(l => l.Value)), ["colorscale"] = Colorscale(style.Colormap),
            ["showscale"] = style.ShowLegend,
            ["colorbar"] = new JsonObject
            {
                ["title"] = new JsonObject { ["text"] = data.YLabel, ["side"] = "right" }, ["thickness"] = 12, ["outlinewidth"] = 0,
            },
        };
        if (values.Count > 0)
        {
            line["cmin"] = values.Min();
            line["cmax"] = values.Max();
        }
        var trace = new JsonObject
        {
            ["type"] = "parcoords", ["dimensions"] = dims, ["line"] = line,
            ["unselected"] = new JsonObject { ["line"] = new JsonObject { ["color"] = Unselected, ["opacity"] = 0.35 } },
            ["labelfont"] = new JsonObject { ["size"] = fs, ["color"] = Ink },
            ["tickfont"] = new JsonObject { ["size"] = fs - 1, ["color"] = "#52514e" },
            ["rangefont"] = new JsonObject { ["size"] = fs - 2, ["color"] = "#8a8984" },
        };
        var layout = new JsonObject
        {
            ["title"] = new JsonObject
            {
                ["text"] = spec.Title, ["x"] = 0, ["xref"] = "paper", ["xanchor"] = "left",
                ["font"] = new JsonObject { ["size"] = fs + 3 },
            },
            ["font"] = new JsonObject { ["family"] = "Segoe UI, system-ui, sans-serif", ["size"] = fs, ["color"] = Ink },
            ["paper_bgcolor"] = "#ffffff", ["plot_bgcolor"] = "#ffffff",
            ["margin"] = new JsonObject { ["l"] = 80, ["r"] = 40, ["t"] = 104 + 2 * (fs - 12), ["b"] = 32 },
            ["showlegend"] = false,
        };
        return (new JsonArray(trace), layout);
    }

    /// <summary>Plotly's constraintrange: one [lo, hi], or a list of them.</summary>
    private static JsonArray Constraint(IReadOnlyList<(double Lo, double Hi)> ranges) =>
        ranges.Count == 1
            ? new JsonArray(ranges[0].Lo, ranges[0].Hi)
            : new JsonArray(ranges.Select(r => (JsonNode?)new JsonArray(r.Lo, r.Hi)).ToArray());

    /// <summary>The chosen keys of a category axis as ranges around their positions, neighbours merged.</summary>
    private static List<(double, double)> KeyRuns(List<string> keys, List<string> chosen)
    {
        var on = chosen.ToHashSet();
        var runs = new List<(double, double)>();
        for (var i = 0; i < keys.Count; i++)
        {
            if (!on.Contains(keys[i])) continue;
            var j = i;
            while (j + 1 < keys.Count && on.Contains(keys[j + 1])) j++;
            runs.Add((i - 0.25, j + 0.25));
            i = j;
        }
        // Nothing chosen is still a selection (no line passes): a range away from every key.
        return runs.Count > 0 ? runs : [(-0.3, -0.29)];
    }

    /// <summary>
    /// Tick labels of a category axis without the "_"-separated parts all its keys share, so that long names (e.g.
    /// NR_UL_FDD_DFT_005M0_QPSK_…) fit beside the axis. Kept whole when that would make two labels equal.
    /// </summary>
    internal static List<string> ShortKeys(List<string> keys)
    {
        if (keys.Count < 2 || keys.Any(k => !k.Contains('_'))) return keys;
        var parts = keys.Select(k => k.Split('_')).ToList();
        var common = parts.Skip(1).Aggregate(parts[0].ToHashSet(), (set, p) => { set.IntersectWith(p); return set; });
        if (common.Count == 0) return keys;
        var shorter = parts.Select((p, i) => string.Join("_", p.Where(t => !common.Contains(t))) is { Length: > 0 } s ? s : keys[i]).ToList();
        return shorter.Distinct().Count() == keys.Count ? shorter : keys;
    }

    /// <summary>A blank plot showing a message (no data, or what is missing to draw the plot).</summary>
    public static JsonObject MessageFigure(string title, string message) => new()
    {
        ["data"] = new JsonArray(),
        ["config"] = Config(),
        ["layout"] = new JsonObject
        {
            ["title"] = new JsonObject { ["text"] = title, ["x"] = 0, ["xref"] = "paper", ["xanchor"] = "left" },
            ["xaxis"] = new JsonObject { ["visible"] = false },
            ["yaxis"] = new JsonObject { ["visible"] = false },
            ["paper_bgcolor"] = "#ffffff",
            ["annotations"] = new JsonArray(new JsonObject
            {
                ["text"] = message, ["showarrow"] = false, ["xref"] = "paper", ["yref"] = "paper", ["x"] = 0.5, ["y"] = 0.5,
                ["font"] = new JsonObject { ["size"] = 14, ["color"] = "#52514e" },
            }),
        },
    };

    /// <summary>
    /// A copy of a figure styled for a small grid cell: smaller text and margins, legend on the right (a wrapped
    /// horizontal legend would cover the title). Exports always use the full-size figure.
    /// </summary>
    public static JsonObject Compact(JsonObject fig)
    {
        var copy = fig.DeepClone().AsObject();
        var layout = copy["layout"] as JsonObject ?? new JsonObject();
        var font = layout["font"] as JsonObject ?? new JsonObject();
        var baseSize = font["size"] is { } s
            ? (int)Math.Round(double.Parse(s.ToJsonString(), CultureInfo.InvariantCulture))
            : 12;
        var small = Math.Max(8, baseSize - 1);
        font["size"] = small;
        layout["font"] = font;
        if (layout["title"] is JsonObject title) title["font"] = new JsonObject { ["size"] = small + 2 };
        var par = copy["data"] is JsonArray { Count: > 0 } traces && traces[0]?["type"]?.GetValue<string>() == "parcoords";
        layout["margin"] = par  // parcoords: the axis titles sit above the axes, under the plot title
            ? new JsonObject { ["l"] = 56, ["r"] = 24, ["t"] = 80 + 2 * (small - 11), ["b"] = 24 }
            : new JsonObject { ["l"] = 48, ["r"] = 8, ["t"] = 44 + 2 * (small - 11), ["b"] = 40 };
        if (layout["legend"] is JsonObject legend)
        {
            legend.Remove("xref");
            legend.Remove("yref");
            legend["orientation"] = "v";
            legend["x"] = 1.02;
            legend["y"] = 1.0;
            legend["yanchor"] = "top";
            legend["font"] = new JsonObject { ["size"] = small - 1 };
        }
        foreach (var key in layout.Select(kv => kv.Key).Where(k => k.StartsWith("xaxis") || k.StartsWith("yaxis")).ToList())
        {
            var axis = layout[key]!.AsObject();
            if (axis["title"] is not JsonObject t)
            {
                t = new JsonObject();
                axis["title"] = t;
            }
            t["font"] = new JsonObject { ["size"] = small };
        }
        copy["layout"] = layout;
        return copy;
    }
}
