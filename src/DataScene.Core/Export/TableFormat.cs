using System.Globalization;
using System.Text;
using DataScene.Core.Data;
using DataScene.Core.Pipeline;

namespace DataScene.Core.Export;

/// <summary>
/// The table panel's text: cells as the Python app shows them (ui/table_panel.py fmt_cell), and the data rows as
/// pandas DataFrame.to_csv(index=False) writes them.
/// </summary>
public static class TableFormat
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A number for display: 1,234 · 394.3 · 22.62 · 0.00123; blank as "—".</summary>
    public static string Number(double v, bool integer = false)
    {
        if (double.IsNaN(v)) return "—";
        if (double.IsInfinity(v)) return v > 0 ? "inf" : "-inf";
        if (integer || (Math.Floor(v) == v && Math.Abs(v) >= 1))
            return Math.Round(v, MidpointRounding.ToEven).ToString("N0", Inv);
        var a = Math.Abs(v);
        if (a >= 1000) return Math.Round(v, MidpointRounding.ToEven).ToString("N0", Inv);
        if (a >= 100) return v.ToString("F1", Inv);
        if (a >= 0.01) return v.ToString("F2", Inv);
        return HtmlExport.FormatG(v, 3);
    }

    /// <summary>One cell of a column for display (fmt_cell).</summary>
    public static string Cell(Column c, int row) => c.Kind switch
    {
        ColumnKind.Number => Number(c.Numbers![row], c.IsInteger),
        ColumnKind.Date => c.Dates![row] is { } d ? Keys.FormatDate(d) : "—",
        ColumnKind.Text => c.Texts![row] ?? "—",
        _ => c.Bools![row] is { } b ? Keys.FormatBool(b) : "—",
    };

    /// <summary>The given rows of a table as CSV (header, Windows line ends, minimal quoting), as pandas writes it.</summary>
    public static string RowsCsv(Table table, IReadOnlyList<int> rows)
    {
        var formatters = table.Columns.Select(c => CsvFormatter(c, rows)).ToList();
        var sb = new StringBuilder();
        sb.Append(string.Join(",", table.Names.Select(Quote))).Append("\r\n");
        foreach (var r in rows)
            sb.Append(string.Join(",", formatters.Select(f => Quote(f(r))))).Append("\r\n");
        return sb.ToString();
    }

    private static Func<int, string> CsvFormatter(Column c, IReadOnlyList<int> rows)
    {
        switch (c.Kind)
        {
            case ColumnKind.Number:
                var nums = c.Numbers!;
                return c.IsInteger
                    ? r => Py.IntText(nums[r])
                    : r => double.IsNaN(nums[r]) ? "" : Py.FloatRepr(nums[r]);
            case ColumnKind.Date:
                var dates = c.Dates!;
                // pandas picks one format for the column: days only, or full times (with fractions if any).
                var present = rows.Select(r => dates[r]).Where(d => d is not null).Select(d => d!.Value).ToList();
                var fmt = present.All(d => d.TimeOfDay == TimeSpan.Zero) ? "yyyy-MM-dd"
                    : present.Any(d => d.Ticks % TimeSpan.TicksPerSecond != 0) ? "yyyy-MM-dd HH:mm:ss.ffffff"
                    : "yyyy-MM-dd HH:mm:ss";
                return r => dates[r]?.ToString(fmt, Inv) ?? "";
            case ColumnKind.Text:
                return r => c.Texts![r] ?? "";
            default:
                return r => c.Bools![r] is { } b ? Keys.FormatBool(b) : "";
        }
    }

    private static string Quote(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    /// <summary>Tab-separated text for the clipboard (pastes into Excel), cells as displayed.</summary>
    public static string Tsv(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string>> rows) =>
        string.Join("\n", rows.Select(r => string.Join("\t", r)).Prepend(string.Join("\t", headers)));
}
