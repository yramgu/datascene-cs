using System.Globalization;
using DataScene.Core.Data;
using DataScene.Core.Spec;

namespace DataScene.Core.Pipeline;

/// <summary>One aggregated cell of a line, bar or heatmap: (facet, colour, X) → value, and the rows behind it.</summary>
public sealed record AggRow(string Facet, string Color, string X, double Value, int N);

/// <summary>
/// One axis of a parallel coordinates plot. A category axis (<see cref="Keys"/> = its present keys, in display
/// order) places each line at the index of its key; a number axis at the line's value, or (not
/// <see cref="Split"/>) at the aggregation of its rows. Field "" is the value axis (Y), always last.
/// </summary>
public sealed record ParAxis(string Field, string Label, List<string>? Keys, bool Split);

/// <summary>
/// One line of a parallel coordinates plot: its position on each axis (same order as the axes, the value axis
/// last), the rows behind it, and whether it lies inside every brush.
/// </summary>
public sealed record ParLine(double[] Coords, int N, bool Selected)
{
    public double Value => Coords[^1];
}

/// <summary>A plot's data after filtering, keying and (for line/bar/heatmap) aggregation.</summary>
public sealed class PlotData
{
    public required PlotSpec Spec { get; init; }
    public required Dataset Dataset { get; init; }

    /// <summary>Indices of the filtered rows in the dataset's table.</summary>
    public required int[] Rows { get; init; }

    /// <summary>Per filtered row: the X key, or null when X is continuous (scatter over a measure).</summary>
    public required string[]? XKey { get; init; }

    /// <summary>Per filtered row: the raw X number when X is continuous.</summary>
    public required double[]? XValue { get; init; }

    public required string[] ColorKey { get; init; }  // "" when there is no colour field
    public required string[] FacetKey { get; init; }  // "" when there is no facet
    public required List<string> XKeys { get; init; }      // present X keys in domain order ([] = continuous X)
    public required List<string> ColorKeys { get; init; }  // present colour keys ([] = no colour field)
    public required List<string> FacetKeys { get; init; }  // present facet keys, at most MaxFacets ([] = no facet)
    public List<AggRow>? Table { get; init; }              // line / bar / heatmap / contour
    public List<ParAxis>? ParAxes { get; init; }           // parcoords
    public List<ParLine>? Lines { get; init; }             // parcoords
    public required string XLabel { get; init; }
    public required string YLabel { get; init; }
    public List<string> Warnings { get; } = [];

    public int NRows => Rows.Length;
}

/// <summary>Python pipeline.validate / prepare / pivot_table.</summary>
public static class Prepare
{
    public const int MaxFacets = 6;
    public static readonly string[] RawCharts = ["scatter", "box"];  // drawn from raw rows: no aggregation

    public static bool NeedsY(PlotSpec spec) => !(spec.Agg == "count" && !RawCharts.Contains(spec.Chart));

    /// <summary>Lines drawn by a parallel coordinates plot without category axes (one per row) before it warns.</summary>
    public const int ParRowLinesWarn = 50_000;

    /// <summary>Problems that stop the plot from being drawn, phrased for the user.</summary>
    public static List<string> Validate(PlotSpec spec, Dataset ds, IEnumerable<Filter>? filters = null)
    {
        var problems = new List<string>();
        var par = spec.Chart == "parcoords";  // uses Axes and Y; X, Color and Facet are kept for other chart types
        var roles = par ? new[] { ("Y", spec.Y) } : new[] { ("X", spec.X), ("Y", spec.Y), ("Color", spec.Color), ("Facet", spec.Facet) };
        foreach (var (role, name) in roles)
        {
            if (!string.IsNullOrEmpty(name) && !ds.Schema.ContainsKey(name))
                problems.Add($"{role} field {Py.Repr(name)} is not in the data");
        }
        if (par)
        {
            foreach (var a in spec.Axes.Where(a => !ds.Schema.ContainsKey(a)))
                problems.Add($"Axes field {Py.Repr(a)} is not in the data");
            if (!spec.Axes.Any(a => a != spec.Y)) problems.Add("Choose at least one field for Axes");
        }
        foreach (var f in spec.Filters.Concat(filters ?? []))
        {
            if (!ds.Schema.ContainsKey(f.Field)) problems.Add($"Filter field {Py.Repr(f.Field)} is not in the data");
            else if (f.Kind == "range" && ds.Field(f.Field).Dtype is not ("number" or "date"))
                problems.Add($"A range filter needs a number or date field; {Py.Repr(f.Field)} is not");
        }
        if (string.IsNullOrEmpty(spec.X) && !par) problems.Add("Choose a field for X");
        if (NeedsY(spec) && string.IsNullOrEmpty(spec.Y)) problems.Add("Choose a field for Y");
        var yInData = spec.Y is not null && ds.Schema.ContainsKey(spec.Y);
        if (yInData && !ds.Field(spec.Y!).IsNumber && NeedsY(spec) && spec.Agg != "count")
            problems.Add($"Y needs a numeric field; {Py.Repr(spec.Y!)} is not (use the count aggregation instead)");
        if (spec.Chart == "scatter" && spec.X is not null && ds.Schema.ContainsKey(spec.X) && yInData && !ds.Field(spec.Y!).IsNumber)
            problems.Add("A scatter plot needs a numeric Y");
        if (spec.Chart == "contour")  // a contour interpolates between values: both axes must be numbers
        {
            if (!string.IsNullOrEmpty(spec.X) && ds.Schema.ContainsKey(spec.X) && !ds.Field(spec.X).IsNumber)
                problems.Add($"A contour plot needs a numeric X; {Py.Repr(spec.X)} is not");
            if (string.IsNullOrEmpty(spec.Color)) problems.Add("Choose a numeric field for Rows");
            else if (ds.Schema.ContainsKey(spec.Color) && !ds.Field(spec.Color).IsNumber)
                problems.Add($"A contour plot needs a numeric field for Rows; {Py.Repr(spec.Color)} is not");
        }
        return problems;
    }

    public static string YLabel(PlotSpec spec)
    {
        if (RawCharts.Contains(spec.Chart)) return spec.Y ?? "";
        return spec.Agg == "count" ? "count of rows" : $"{spec.Agg}({spec.Y})";
    }

    private static List<string> PresentKeys(IEnumerable<string> keys, List<string> domain)
    {
        var seen = keys.ToHashSet();
        return domain.Where(seen.Contains).ToList();
    }

    /// <summary>Filter, key and (for line/bar/heatmap/contour) aggregate. Throws <see cref="PlotError"/> listing problems.</summary>
    public static PlotData Run(PlotSpec spec, Dataset ds, IEnumerable<Filter>? datasetFilters = null,
                               IEnumerable<Filter>? extraFilters = null)
    {
        var dsf = datasetFilters?.ToList() ?? [];
        var extra = extraFilters?.ToList() ?? [];
        var problems = Validate(spec, ds, dsf.Concat(extra));
        if (problems.Count > 0) throw new PlotError(string.Join("; ", problems));

        var rows = ds.Filter(dsf.Concat(spec.Filters).Concat(extra));
        if (spec.Chart == "parcoords") return ParallelCoordinates(spec, ds, rows);
        var xInfo = ds.Field(spec.X!);
        var continuousX = spec.Chart == "scatter" && xInfo.IsNumber && xInfo.IsMeasure;
        var xKey = continuousX ? null : ds.KeysOf(spec.X!, rows);
        var xValue = continuousX ? rows.Select(r => ds.Table[spec.X!].Numbers![r]).ToArray() : null;
        var colorKey = spec.Color is not null ? ds.KeysOf(spec.Color, rows) : rows.Select(_ => "").ToArray();
        var facet = !Choices.GridCharts.Contains(spec.Chart) ? spec.Facet : null;
        var facetKey = facet is not null ? ds.KeysOf(facet, rows) : rows.Select(_ => "").ToArray();

        var xKeys = continuousX ? [] : PresentKeys(xKey!, ds.Domain(spec.X!));
        var colorKeys = spec.Color is not null ? PresentKeys(colorKey, ds.Domain(spec.Color)) : [];
        var facetKeys = facet is not null ? PresentKeys(facetKey, ds.Domain(facet)) : [];
        var warnings = new List<string>();
        if (facetKeys.Count > MaxFacets)
        {
            warnings.Add($"Showing the first {MaxFacets} of {facetKeys.Count} {facet} values");
            facetKeys = facetKeys.Take(MaxFacets).ToList();
            var keep = facetKeys.ToHashSet();
            var idx = Enumerable.Range(0, rows.Length).Where(i => keep.Contains(facetKey[i])).ToArray();
            rows = idx.Select(i => rows[i]).ToArray();
            xKey = xKey is null ? null : idx.Select(i => xKey[i]).ToArray();
            xValue = xValue is null ? null : idx.Select(i => xValue[i]).ToArray();
            colorKey = idx.Select(i => colorKey[i]).ToArray();
            facetKey = idx.Select(i => facetKey[i]).ToArray();
        }

        List<AggRow>? table = null;
        if (!RawCharts.Contains(spec.Chart))
        {
            var y = YValues(ds, spec.Y, rows);
            var groups = new Dictionary<(string, string, string), List<double>>();
            var order = new List<(string, string, string)>();
            for (var i = 0; i < rows.Length; i++)
            {
                var k = (facetKey[i], colorKey[i], xKey![i]);
                if (!groups.TryGetValue(k, out var list))
                {
                    list = [];
                    groups[k] = list;
                    order.Add(k);
                }
                list.Add(y[i]);
            }
            table = order.Select(k => new AggRow(k.Item1, k.Item2, k.Item3, Aggregate.Apply(spec.Agg, groups[k]), groups[k].Count)).ToList();
        }

        var xLabel = !string.IsNullOrEmpty(spec.Style.XTitle)
            ? spec.Style.XTitle!
            : spec.X + (xInfo.IsMeasure && !continuousX ? " (binned)" : "");
        var data = new PlotData
        {
            Spec = spec, Dataset = ds, Rows = rows, XKey = xKey, XValue = xValue, ColorKey = colorKey, FacetKey = facetKey,
            XKeys = xKeys, ColorKeys = colorKeys, FacetKeys = facetKeys, Table = table, XLabel = xLabel,
            YLabel = !string.IsNullOrEmpty(spec.Style.YTitle) ? spec.Style.YTitle! : YLabel(spec),
        };
        data.Warnings.AddRange(warnings);
        return data;
    }

    /// <summary>
    /// A number field with more distinct values than this starts aggregated per line when added as a parallel
    /// coordinates axis (a measurement such as inl_db); one with fewer splits the lines (a swept setting such as
    /// pin_dbm). The plot's settings keep the choice, and the Axes menu changes it.
    /// </summary>
    public const int ParSplitMaxDistinct = 50;

    public static bool AggregatesByDefault(FieldInfo f) => f.IsNumber && f.NDistinct > ParSplitMaxDistinct;

    /// <summary>
    /// Parallel coordinates: one line per combination of the values of the splitting axes. A text, date or yes/no
    /// axis places the lines at its keys; a number axis at its values. Number axes in
    /// <see cref="PlotSpec.AggregateAxes"/> and the value axis (Y) are aggregated over each line's rows. Without a
    /// splitting axis every row is a line and nothing is aggregated.
    /// </summary>
    private static PlotData ParallelCoordinates(PlotSpec spec, Dataset ds, int[] rows)
    {
        var fields = spec.Axes.Where(a => a != spec.Y).Distinct().ToList();
        var isNum = fields.Select(f => ds.Field(f).IsNumber).ToArray();
        var pooled = fields.Select((f, i) => isNum[i] && spec.AggregateAxes.Contains(f)).ToArray();
        var isKey = fields.Select((_, i) => !isNum[i]).ToArray();  // placed by key index on a category axis
        // Group keys: a category axis' display keys; a number's exact value as text (never binned).
        var groupCols = fields.Select((f, i) =>
        {
            if (pooled[i]) return null;
            if (isKey[i]) return ds.KeysOf(f, rows);
            var texts = ds.TextsOf(f);
            return rows.Select(r => texts[r]).ToArray();
        }).ToArray();
        var numCols = fields.Select((f, i) => isNum[i] ? YValues(ds, f, rows) : null).ToArray();
        var y = YValues(ds, spec.Y, rows);
        var grouped = pooled.Any(p => !p);

        // Group the rows by their values on the splitting axes, in order of first appearance.
        var groups = new Dictionary<string, List<int>>();
        var order = new List<string>();
        for (var i = 0; i < rows.Length; i++)
        {
            var k = grouped ? string.Join("\u001f", groupCols.Where(c => c is not null).Select(c => c![i])) : i.ToString(CultureInfo.InvariantCulture);
            if (!groups.TryGetValue(k, out var list))
            {
                groups[k] = list = [];
                order.Add(k);
            }
            list.Add(i);
        }

        var axes = new List<ParAxis>();
        var keyIndex = new Dictionary<string, int>[fields.Count];
        for (var a = 0; a < fields.Count; a++)
        {
            if (isKey[a])
            {
                var present = PresentKeys(groupCols[a]!, ds.Domain(fields[a]));
                keyIndex[a] = present.Select((k, j) => (k, j)).ToDictionary(p => p.k, p => p.j);
                axes.Add(new ParAxis(fields[a], fields[a], present, Split: true));
            }
            else if (pooled[a]) axes.Add(new ParAxis(fields[a], grouped ? AggLabel(spec.Agg, fields[a]) : fields[a], null, Split: false));
            else axes.Add(new ParAxis(fields[a], fields[a], null, Split: true));
        }
        var valueLabel = !string.IsNullOrEmpty(spec.Style.YTitle) ? spec.Style.YTitle!
            : grouped ? (spec.Agg == "count" ? "count of rows" : $"{spec.Agg}({spec.Y})") : spec.Y ?? "count of rows";
        axes.Add(new ParAxis("", valueLabel, null, Split: false));

        var lines = new List<ParLine>();
        foreach (var k in order)
        {
            var idx = groups[k];
            var coords = new double[axes.Count];
            for (var a = 0; a < fields.Count; a++)
            {
                coords[a] = isKey[a] ? keyIndex[a][groupCols[a]![idx[0]]]
                    : pooled[a] && grouped ? Aggregate.Apply(spec.Agg, idx.Select(i => numCols[a]![i]).ToList())
                    : numCols[a]![idx[0]];
            }
            coords[^1] = grouped ? Aggregate.Apply(spec.Agg, idx.Select(i => y[i]).ToList()) : y[idx[0]];
            lines.Add(new ParLine(coords, idx.Count, InBrushes(spec.Brushes, axes, coords)));
        }
        if (grouped)  // by the splitting axes, left to right (blanks first)
        {
            var splitAxes = Enumerable.Range(0, fields.Count).Where(a => !pooled[a]).ToList();
            lines.Sort((p, q) =>
            {
                foreach (var a in splitAxes)
                {
                    var c = p.Coords[a].CompareTo(q.Coords[a]);
                    if (c != 0) return c;
                }
                return 0;
            });
        }

        var data = new PlotData
        {
            Spec = spec, Dataset = ds, Rows = rows, XKey = null, XValue = null,
            ColorKey = rows.Select(_ => "").ToArray(), FacetKey = rows.Select(_ => "").ToArray(),
            XKeys = [], ColorKeys = [], FacetKeys = [], XLabel = "", YLabel = valueLabel, ParAxes = axes, Lines = lines,
        };
        if (lines.Count > ParRowLinesWarn)
        {
            var many = fields.Where((f, i) => !pooled[i] && isNum[i] && ds.Field(f).NDistinct > ParSplitMaxDistinct).ToList();
            data.Warnings.Add(many.Count > 0
                ? $"{lines.Count:N0} lines: {string.Join(", ", many)} split them by every value. Set them to aggregate per line in Axes."
                : $"{lines.Count:N0} lines, one per row: add an axis with few values to draw one line per combination");
        }
        return data;
    }

    private static string AggLabel(string agg, string field) => $"{agg}({field})";

    /// <summary>Whether a line passes every brush. A brush on an axis the plot no longer has, or of the wrong kind, is ignored.</summary>
    private static bool InBrushes(List<Brush> brushes, List<ParAxis> axes, double[] coords)
    {
        foreach (var b in brushes)
        {
            var a = axes.FindIndex(x => x.Field == b.Field);
            if (a < 0) continue;
            var v = coords[a];
            if (axes[a].Keys is { } keys)
            {
                if (b.Values is not null && !b.Values.Contains(keys[(int)v])) return false;
            }
            else if (b.Values is null && b.Ranges.Count > 0 && !b.Ranges.Any(r => v >= r.Lo && v <= r.Hi))
                return false;
        }
        return true;
    }

    /// <summary>
    /// Parallel coordinates as a table: one row per selected line, largest value first. The row label holds the
    /// line's values on the splitting axes; the columns its aggregated axes, its value and how many rows it has.
    /// </summary>
    public static PivotTable LinesTable(PlotData data)
    {
        var axes = data.ParAxes!;
        var splitAxes = Enumerable.Range(0, axes.Count).Where(a => axes[a].Split).ToList();
        var numAxes = Enumerable.Range(0, axes.Count).Where(a => !axes[a].Split).ToList();
        string Text(int a, double v) => axes[a].Keys is { } keys ? keys[(int)v] : double.IsNaN(v) ? Keys.Blank : Keys.FormatNumber(v);
        var lines = data.Lines!.Select((l, i) => (Line: l, No: i + 1)).Where(p => p.Line.Selected)
            .OrderBy(p => double.IsNaN(p.Line.Value) ? 1 : 0).ThenByDescending(p => double.IsNaN(p.Line.Value) ? 0 : p.Line.Value)
            .ToList();
        var grouped = splitAxes.Count > 0;
        var index = grouped
            ? lines.Select(p => string.Join(" · ", splitAxes.Select(a => Text(a, p.Line.Coords[a])))).ToList()
            : lines.Select(p => p.No.ToString(CultureInfo.InvariantCulture)).ToList();
        var columns = numAxes.Select(a => axes[a].Label).Append("rows").ToList();
        var values = lines.Select(p => numAxes.Select(a => p.Line.Coords[a]).Append(p.Line.N).ToArray()).ToList();
        var ints = numAxes.Select(a => a == axes.Count - 1 && data.Spec.Agg == "count").Append(true).ToArray();
        var indexName = grouped ? string.Join(" · ", splitAxes.Select(a => axes[a].Field)) : "line";
        return new PivotTable(indexName, null, index, columns, values, ints);
    }

    /// <summary>
    /// The Y values of the given rows as numbers for aggregation: the field's numbers, or (any other type, only
    /// counted) 1 per non-blank value; 1 per row when there is no Y field.
    /// </summary>
    public static double[] YValues(Dataset ds, string? y, IReadOnlyList<int> rows)
    {
        if (string.IsNullOrEmpty(y)) return rows.Select(_ => 1.0).ToArray();
        var col = ds.Table[y];
        if (col.Kind == ColumnKind.Number) return rows.Select(r => col.Numbers![r]).ToArray();
        return rows.Select(r => col.IsBlank(r) ? double.NaN : 1.0).ToArray();
    }

    /// <summary>
    /// Rows = X keys, columns = colour keys, values = the plot's aggregation of Y, with "All" margins. Box plots use
    /// the median and scatter plots the mean (they don't aggregate themselves).
    /// </summary>
    public static PivotTable Pivot(PlotSpec spec, Dataset ds, IEnumerable<Filter>? datasetFilters = null,
                                   IEnumerable<Filter>? extraFilters = null)
    {
        if (spec.Chart == "parcoords") return LinesTable(Run(spec, ds, datasetFilters, extraFilters));
        var pd = spec.Copy();
        pd.Chart = "bar";
        pd.Facet = null;
        pd.Agg = spec.Chart switch { "box" => "median", "scatter" => "mean", _ => spec.Agg };
        var data = Run(pd, ds, datasetFilters, extraFilters);
        var agg = pd.Agg;
        var y = YValues(ds, spec.Y, data.Rows);

        double Cell(IEnumerable<int> idx) => Aggregate.Apply(agg, idx.Select(i => y[i]).ToList());
        var all = Enumerable.Range(0, y.Length).ToList();
        var total = Aggregate.ApplyColumn(agg, y);  // the corner cell: a column aggregate, not a group
        var byX = data.XKeys.Select(x => Cell(all.Where(i => data.XKey![i] == x))).ToList();
        // A combination without rows is blank (no group); "count" fills blanks with 0 at the end.
        double CellOrBlank(List<int> idx) => idx.Count == 0 ? double.NaN : Cell(idx);

        // Which columns pandas holds as integers (it shows in CSV and text output): counts, and sums, minimums and
        // maximums of a whole-number field, unless a missing combination made the colour columns float.
        var intAgg = agg == "count" || (agg is "sum" or "min" or "max" && spec.Y is not null && ds.Table[spec.Y].IsInteger);

        PivotTable t;
        if (spec.Color is not null)
        {
            var values = new List<double[]>();
            var everyCombination = true;
            foreach (var (x, i) in data.XKeys.Select((x, i) => (x, i)))
            {
                var row = data.ColorKeys.Select(c =>
                {
                    var idx = all.Where(r => data.XKey![r] == x && data.ColorKey[r] == c).ToList();
                    everyCombination &= idx.Count > 0;
                    return CellOrBlank(idx);
                }).Append(byX[i]).ToArray();
                values.Add(row);
            }
            values.Add(data.ColorKeys.Select(c => CellOrBlank(all.Where(r => data.ColorKey[r] == c).ToList()))
                                     .Append(total).ToArray());
            var ints = data.ColorKeys.Select(_ => intAgg && everyCombination).Append(intAgg).ToArray();
            t = new PivotTable(spec.X!, spec.Color, [.. data.XKeys, "All"], [.. data.ColorKeys, "All"], values, ints);
        }
        else
        {
            var values = byX.Select(v => new[] { v }).Append([total]).ToList();
            t = new PivotTable(spec.X!, null, [.. data.XKeys, "All"], [YLabel(pd)], values, [intAgg]);
        }
        if (agg == "count")
        {
            foreach (var row in t.Values)
            {
                for (var i = 0; i < row.Length; i++) if (double.IsNaN(row[i])) row[i] = 0;
            }
        }
        return t;
    }
}

/// <summary>
/// A pivot table: row and column keys (each ending with "All") and the values (NaN = blank).
/// <see cref="IntegerColumns"/>: the columns pandas would hold as int64, which print without ".0".
/// </summary>
public sealed record PivotTable(string IndexName, string? ColumnsName, List<string> Index, List<string> Columns,
                                List<double[]> Values, bool[]? IntegerColumns = null)
{
    public bool IsInteger(int column) => IntegerColumns is { } ints && column < ints.Length && ints[column];
}
