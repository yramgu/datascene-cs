using DataScene.Core.Data;
using DataScene.Core.Spec;

namespace DataScene.Core.Pipeline;

/// <summary>One aggregated cell of a line, bar or heatmap: (facet, colour, X) → value, and the rows behind it.</summary>
public sealed record AggRow(string Facet, string Color, string X, double Value, int N);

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

    /// <summary>Problems that stop the plot from being drawn, phrased for the user.</summary>
    public static List<string> Validate(PlotSpec spec, Dataset ds, IEnumerable<Filter>? filters = null)
    {
        var problems = new List<string>();
        foreach (var (role, name) in new[] { ("X", spec.X), ("Y", spec.Y), ("Color", spec.Color), ("Facet", spec.Facet) })
        {
            if (!string.IsNullOrEmpty(name) && !ds.Schema.ContainsKey(name))
                problems.Add($"{role} field {Py.Repr(name)} is not in the data");
        }
        foreach (var f in spec.Filters.Concat(filters ?? []))
        {
            if (!ds.Schema.ContainsKey(f.Field)) problems.Add($"Filter field {Py.Repr(f.Field)} is not in the data");
            else if (f.Kind == "range" && ds.Field(f.Field).Dtype is not ("number" or "date"))
                problems.Add($"A range filter needs a number or date field; {Py.Repr(f.Field)} is not");
        }
        if (string.IsNullOrEmpty(spec.X)) problems.Add("Choose a field for X");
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
