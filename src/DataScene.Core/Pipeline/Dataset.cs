using System.Globalization;
using DataScene.Core.Data;
using DataScene.Core.Sources;
using DataScene.Core.Spec;

namespace DataScene.Core.Pipeline;

/// <summary>A problem that stops a plot from being drawn, phrased for the user (Python: ValueError in pipeline.py).</summary>
public sealed class PlotError(string message) : Exception(message);

/// <summary>Bins for a measure used as a dimension: "nice" steps, about eight of them.</summary>
public sealed class Bins
{
    public const int Target = 8;

    private Bins(double start, double step, string[] labels)
    {
        Start = start;
        Step = step;
        Labels = labels;
    }

    public double Start { get; }
    public double Step { get; }
    public IReadOnlyList<string> Labels { get; }

    public static double NiceStep(double raw)
    {
        if (!(raw > 0)) return 1.0;
        var p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var f = raw / p;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * p;
    }

    /// <summary>Bins over the non-blank values.</summary>
    public static Bins For(IEnumerable<double> values, int target = Target)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var v in values)
        {
            if (double.IsNaN(v)) continue;
            lo = Math.Min(lo, v);
            hi = Math.Max(hi, v);
        }
        var step = hi > lo ? NiceStep((hi - lo) / target) : 1.0;
        var start = Math.Floor(lo / step) * step;
        var n = (int)Math.Floor((hi - start) / step) + 1;
        var dec = Math.Max(0, -(int)Math.Floor(Math.Log10(step) + 1e-9));
        var labels = Enumerable.Range(0, n)
            .Select(i => (start + i * step).ToString("F" + dec, CultureInfo.InvariantCulture)).ToArray();
        return new Bins(start, step, labels);
    }

    public string Assign(double v)
    {
        if (double.IsNaN(v)) return Keys.Blank;
        var idx = Math.Floor((v - Start) / Step);
        if (idx < 0) return Keys.Blank;
        return Labels[(int)Math.Min(idx, Labels.Count - 1)];
    }
}

/// <summary>
/// A loaded table plus its schema, display-key domains and bins, all computed on the unfiltered data so that
/// filters never repaint colours or re-bin. Rows are addressed by index; a null row list means every row.
/// </summary>
public sealed class Dataset
{
    private readonly Dictionary<string, Bins> bins = new();
    private readonly Dictionary<string, List<string>> domains = new();
    private readonly Dictionary<string, string[]> allKeys = new();
    private readonly Dictionary<string, string[]> texts = new();

    public Dataset(Table table, Dictionary<string, List<string>>? categoryOrders = null, string name = "")
    {
        Table = table;
        Name = name;
        Schema = Data.Schema.Infer(table);
        CategoryOrders = categoryOrders ?? new();
    }

    public Table Table { get; }
    public string Name { get; }
    public Dictionary<string, FieldInfo> Schema { get; }
    public Dictionary<string, List<string>> CategoryOrders { get; }

    /// <summary>Calculated fields that could not be evaluated, with the reason.</summary>
    public Dictionary<string, string> CalcErrors { get; set; } = new();

    public int RowCount => Table.RowCount;

    public FieldInfo Field(string name) =>
        Schema.TryGetValue(name, out var f) ? f : throw new KeyNotFoundException($"no field named {Py.Repr(name)}");

    public Bins BinsOf(string name)
    {
        if (!bins.TryGetValue(name, out var b))
        {
            b = Bins.For(Table[name].Numbers!);
            bins[name] = b;
        }
        return b;
    }

    /// <summary>Display keys of a field for the given rows (all rows when null).</summary>
    public string[] KeysOf(string name, IReadOnlyList<int>? rows = null)
    {
        var col = Table[name];
        if (Field(name).IsMeasure)
        {
            var b = BinsOf(name);
            var nums = col.Numbers!;
            return rows is null ? nums.Select(b.Assign).ToArray() : rows.Select(r => b.Assign(nums[r])).ToArray();
        }
        if (rows is null)
        {
            if (!allKeys.TryGetValue(name, out var k))
            {
                k = Keys.Of(col);
                allKeys[name] = k;
            }
            return k;
        }
        // Dates: whether times show depends on the rows given, as in Python's key_series(frame[name]).
        if (col.Kind == ColumnKind.Date) return Keys.Of(col.Take(rows));
        var all = KeysOf(name);
        return rows.Select(r => all[r]).ToArray();
    }

    /// <summary>Every value of a field as text, never binned (hover labels). Python Dataset.texts.</summary>
    public string[] TextsOf(string name)
    {
        if (!Field(name).IsMeasure) return KeysOf(name);
        if (!texts.TryGetValue(name, out var t))
        {
            t = Keys.Of(Table[name]);
            texts[name] = t;
        }
        return t;
    }

    /// <summary>Every display key of a field, in display order.</summary>
    public List<string> Domain(string name)
    {
        if (domains.TryGetValue(name, out var cached)) return cached;
        var info = Field(name);
        var col = Table[name];
        List<string> keys;
        if (info.IsMeasure)
        {
            keys = [.. BinsOf(name).Labels];
            if (col.HasBlanks()) keys.Add(Keys.Blank);
        }
        else
        {
            var present = Enumerable.Range(0, col.Length).Where(i => !col.IsBlank(i)).ToList();
            if (info.Dtype is "number" or "date" or "bool")
            {
                var sorted = col.Take(present);
                var order = SortOrder(sorted);
                keys = Keys.Of(sorted.Take(order)).Distinct().ToList();
            }
            else
            {
                keys = Keys.Of(col.Take(present)).Distinct().Order(Keys.Natural).ToList();
            }
            if (present.Count < col.Length) keys.Add(Keys.Blank);
        }
        if (CategoryOrders.TryGetValue(name, out var orderList) && orderList.Count > 0)
        {
            var set = keys.ToHashSet();
            var ordered = orderList.Where(set.Contains).ToList();
            var inOrder = orderList.ToHashSet();
            ordered.AddRange(keys.Where(k => !inOrder.Contains(k)));
            keys = ordered;
        }
        domains[name] = keys;
        return keys;
    }

    private static int[] SortOrder(Column c)
    {
        var idx = Enumerable.Range(0, c.Length);
        return c.Kind switch
        {
            ColumnKind.Number => idx.OrderBy(i => c.Numbers![i]).ToArray(),
            ColumnKind.Date => idx.OrderBy(i => c.Dates![i]).ToArray(),
            ColumnKind.Bool => idx.OrderBy(i => c.Bools![i]).ToArray(),
            _ => idx.ToArray(),
        };
    }

    // ---- filtering ----

    public bool[] Mask(Filter f, IReadOnlyList<int> rows)
    {
        var info = Field(f.Field);
        var col = Table[f.Field];
        var m = new bool[rows.Count];
        switch (f.Kind)
        {
            case "values":
                var wanted = f.Values.ToHashSet();
                var keys = KeysOf(f.Field, rows);
                for (var i = 0; i < m.Length; i++) m[i] = wanted.Contains(keys[i]);
                break;
            case "text":
                // Missing values never match: their "(blank)" key is not their text.
                var text = Keys.Of(col.Take(rows));
                var pat = f.Text.ToUpperInvariant();
                for (var i = 0; i < m.Length; i++)
                    m[i] = !col.IsBlank(rows[i]) && text[i].ToUpperInvariant().Contains(pat, StringComparison.Ordinal);
                break;
            default:
                var hasMin = !IsOpen(f.Min);
                var hasMax = !IsOpen(f.Max);
                if (info.Dtype == "date")
                {
                    DateTime? lo = hasMin ? ToTimestamp(f.Min) : null, hi = hasMax ? ToTimestamp(f.Max) : null;
                    for (var i = 0; i < m.Length; i++)
                    {
                        var v = col.Dates![rows[i]];
                        m[i] = v is not null && (lo is null || v >= lo) && (hi is null || v <= hi);
                    }
                }
                else
                {
                    double lo = hasMin ? ToFloat(f.Min) : double.NaN, hi = hasMax ? ToFloat(f.Max) : double.NaN;
                    var nums = col.Numbers!;
                    for (var i = 0; i < m.Length; i++)
                    {
                        var v = nums[rows[i]];
                        m[i] = !double.IsNaN(v) && (!hasMin || v >= lo) && (!hasMax || v <= hi);
                    }
                }
                break;
        }
        return m;
    }

    private static bool IsOpen(System.Text.Json.Nodes.JsonNode? v) =>
        v is null || (v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<string>(out var s) && s.Length == 0);

    private static double ToFloat(System.Text.Json.Nodes.JsonNode? v)
    {
        var s = Py.Str(v).Trim();
        if (v is System.Text.Json.Nodes.JsonValue jv && jv.TryGetValue<bool>(out var b)) return b ? 1 : 0;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        throw new PlotError($"could not convert string to float: {Py.Repr(s)}");
    }

    private static DateTime ToTimestamp(System.Text.Json.Nodes.JsonNode? v)
    {
        var s = Py.Str(v).Trim();
        return Dates.ParseIso(s)
               ?? (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                   ? d : throw new PlotError($"Unknown datetime string format, unable to parse: {s}"));
    }

    /// <summary>The rows (of <paramref name="rows"/>, or of the whole table) that pass every filter.</summary>
    public int[] Filter(IEnumerable<Filter> filters, IReadOnlyList<int>? rows = null)
    {
        IReadOnlyList<int> current = rows ?? Enumerable.Range(0, RowCount).ToArray();
        var keep = Enumerable.Repeat(true, current.Count).ToArray();
        foreach (var f in filters)
        {
            var m = Mask(f, current);
            for (var i = 0; i < keep.Length; i++) keep[i] &= m[i];
        }
        return current.Where((_, i) => keep[i]).ToArray();
    }
}
