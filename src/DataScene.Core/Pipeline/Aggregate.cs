namespace DataScene.Core.Pipeline;

/// <summary>pandas aggregations over a group's values: blanks (NaN) are skipped.</summary>
public static class Aggregate
{
    public static double Apply(string agg, IReadOnlyList<double> values) => agg switch
    {
        "mean" => Mean(values),
        "median" => Median(values),
        "sum" => Sum(values),
        "min" => Present(values).DefaultIfEmpty(double.NaN).Min(),
        "max" => Present(values).DefaultIfEmpty(double.NaN).Max(),
        "count" => Present(values).Count(),
        _ => throw new ArgumentException($"unknown aggregation {agg}"),
    };

    /// <summary>
    /// The same aggregation over a whole column (pandas Series.agg, not groupby): sums and means use numpy's
    /// pairwise summation with blanks as 0, so the last digit matches what pandas prints.
    /// </summary>
    public static double ApplyColumn(string agg, IReadOnlyList<double> values)
    {
        if (agg is not ("mean" or "sum")) return Apply(agg, values);
        var filled = values.Select(v => double.IsNaN(v) ? 0 : v).ToArray();
        var sum = PairwiseSum(filled, 0, filled.Length);
        if (agg == "sum") return sum;
        var n = values.Count(v => !double.IsNaN(v));
        return n == 0 ? double.NaN : sum / n;
    }

    /// <summary>numpy's pairwise_sum for float64 (blocks of 128, unrolled by 8).</summary>
    public static double PairwiseSum(double[] a, int start, int n)
    {
        if (n < 8)
        {
            var res = 0.0;
            for (var i = 0; i < n; i++) res += a[start + i];
            return res;
        }
        if (n <= 128)
        {
            var r = new double[8];
            for (var j = 0; j < 8; j++) r[j] = a[start + j];
            var i = 8;
            for (; i < n - n % 8; i += 8)
            {
                for (var j = 0; j < 8; j++) r[j] += a[start + i + j];
            }
            var res = ((r[0] + r[1]) + (r[2] + r[3])) + ((r[4] + r[5]) + (r[6] + r[7]));
            for (; i < n; i++) res += a[start + i];
            return res;
        }
        var n2 = n / 2;
        n2 -= n2 % 8;
        return PairwiseSum(a, start, n2) + PairwiseSum(a, start + n2, n - n2);
    }

    private static IEnumerable<double> Present(IEnumerable<double> values) => values.Where(v => !double.IsNaN(v));

    /// <summary>Kahan-compensated sum, as pandas' group sums; all blank → 0.</summary>
    public static double Sum(IEnumerable<double> values)
    {
        double sum = 0, comp = 0;
        foreach (var v in values)
        {
            if (double.IsNaN(v)) continue;
            var y = v - comp;
            var t = sum + y;
            comp = t - sum - y;
            sum = t;
        }
        return sum;
    }

    public static double Mean(IReadOnlyList<double> values)
    {
        var n = values.Count(v => !double.IsNaN(v));
        return n == 0 ? double.NaN : Sum(values) / n;
    }

    public static double Median(IEnumerable<double> values)
    {
        var s = Present(values).Order().ToArray();
        if (s.Length == 0) return double.NaN;
        var mid = s.Length / 2;
        return s.Length % 2 == 1 ? s[mid] : (s[mid - 1] + s[mid]) / 2;
    }
}
