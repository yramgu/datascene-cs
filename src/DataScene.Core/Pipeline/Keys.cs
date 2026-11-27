using System.Globalization;
using System.Numerics;
using DataScene.Core.Data;

namespace DataScene.Core.Pipeline;

/// <summary>
/// Display keys: every dimension value as text ("B7", "3.3", "2026-11-03", "(blank)"). Filters, colours, legends
/// and pivot tables all use them. Python: pipeline.format_value / key_series / natural_key.
/// </summary>
public static class Keys
{
    public const string Blank = "(blank)";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A number as Python shows it: whole numbers without ".0", others as repr(float).</summary>
    public static string FormatNumber(double v)
    {
        if (double.IsNaN(v)) return Blank;
        if (double.IsInfinity(v)) return Py.FloatRepr(v);
        return Math.Floor(v) == v ? Py.IntText(v) : Py.FloatRepr(v);
    }

    /// <summary>A single timestamp (format_value): the day only at midnight, else ISO with a space.</summary>
    public static string FormatDate(DateTime d)
    {
        if (d.TimeOfDay == TimeSpan.Zero) return d.ToString("yyyy-MM-dd", Inv);
        var micro = d.Ticks % TimeSpan.TicksPerSecond / 10;
        return d.ToString("yyyy-MM-dd HH:mm:ss", Inv) + (micro != 0 ? "." + micro.ToString("000000", Inv) : "");
    }

    public static string FormatBool(bool b) => b ? "True" : "False";

    /// <summary>Python format_value for any cell value (null = blank).</summary>
    public static string FormatValue(object? v) => v switch
    {
        null => Blank,
        double d => FormatNumber(d),
        DateTime d => FormatDate(d),
        bool b => FormatBool(b),
        _ => Convert.ToString(v, Inv) ?? Blank,
    };

    /// <summary>
    /// Keys of every row of a column (key_series). Dates show the time only if some value in <i>this</i> column has
    /// one; times are then shown to the second.
    /// </summary>
    public static string[] Of(Column c)
    {
        var keys = new string[c.Length];
        switch (c.Kind)
        {
            case ColumnKind.Number:
                for (var i = 0; i < keys.Length; i++) keys[i] = FormatNumber(c.Numbers![i]);
                break;
            case ColumnKind.Date:
                var dayOnly = c.Dates!.All(d => d is null || d.Value.TimeOfDay == TimeSpan.Zero);
                var fmt = dayOnly ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss";
                for (var i = 0; i < keys.Length; i++) keys[i] = c.Dates![i]?.ToString(fmt, Inv) ?? Blank;
                break;
            case ColumnKind.Text:
                for (var i = 0; i < keys.Length; i++) keys[i] = c.Texts![i] ?? Blank;
                break;
            default:
                for (var i = 0; i < keys.Length; i++) keys[i] = c.Bools![i] is { } b ? FormatBool(b) : Blank;
                break;
        }
        return keys;
    }

    /// <summary>
    /// Natural order (natural_key): runs of digits compare as numbers and sort before text; text compares
    /// case-insensitively. Ties keep their order when used with a stable sort.
    /// </summary>
    public static IComparer<string> Natural { get; } = Comparer<string>.Create(CompareNatural);

    private static int CompareNatural(string? a, string? b)
    {
        var pa = Parts(a ?? "");
        var pb = Parts(b ?? "");
        for (var i = 0; i < Math.Min(pa.Count, pb.Count); i++)
        {
            var (na, ta) = pa[i];
            var (nb, tb) = pb[i];
            int c;
            if (na is not null && nb is not null) c = na.Value.CompareTo(nb.Value);
            else if (na is not null) c = -1;  // (0, n, "") < (1, 0, text)
            else if (nb is not null) c = 1;
            else c = string.CompareOrdinal(ta, tb);
            if (c != 0) return c;
        }
        return pa.Count.CompareTo(pb.Count);
    }

    private static List<(BigInteger? Num, string Text)> Parts(string s)
    {
        var parts = new List<(BigInteger?, string)>();
        var i = 0;
        while (i < s.Length)
        {
            var j = i;
            var digit = char.IsDigit(s[i]);
            while (j < s.Length && char.IsDigit(s[j]) == digit) j++;
            var t = s[i..j];
            if (digit)
            {
                var ascii = string.Concat(t.Select(ch => (char)('0' + (int)char.GetNumericValue(ch))));
                parts.Add((BigInteger.Parse(ascii, Inv), ""));
            }
            else
            {
                parts.Add((null, t.ToLowerInvariant()));
            }
            i = j;
        }
        return parts;
    }
}
