using System.Text;
using DataScene.Core.Pipeline;

namespace DataScene.Core.Export;

/// <summary>Pivot tables as pandas writes them: DataFrame.to_string(float_format="{:.4g}") and DataFrame.to_csv().</summary>
public static class PivotFormat
{
    /// <summary>A cell for display: integer columns as whole numbers, others as .4g; blanks as <paramref name="na"/>.</summary>
    public static string Cell(PivotTable t, int row, int col, string na)
    {
        var v = t.Values[row][col];
        if (double.IsNaN(v)) return na;
        return t.IsInteger(col) ? Py.IntText(v) : HtmlExport.FormatG(v, 4);
    }

    /// <summary>
    /// to_string: the index column left-aligned, every other column right-aligned to its widest cell, one space
    /// between columns; first header row = column keys (under the columns' name), second = the index name.
    /// pandas counts a leading space in numeric column headers and writes integers with a sign space ("{x: d}").
    /// </summary>
    public static string Text(PivotTable t)
    {
        string TextCell(int r, int c)
        {
            var s = Cell(t, r, c, "NaN");
            return t.IsInteger(c) && !s.StartsWith('-') ? " " + s : s;
        }
        var cells = t.Index.Select((_, r) => t.Columns.Select((_, c) => TextCell(r, c)).ToArray()).ToList();
        var indexWidth = new[] { t.ColumnsName ?? "", t.IndexName }.Concat(t.Index).Max(s => s.Length);
        var widths = t.Columns.Select((name, c) => Math.Max(name.Length + 1, cells.Count == 0 ? 0 : cells.Max(r => r[c].Length))).ToArray();
        var sb = new StringBuilder();
        void Line(string first, IEnumerable<string> rest)
        {
            sb.Append(first.PadRight(indexWidth));
            foreach (var (s, w) in rest.Zip(widths)) sb.Append(' ').Append(s.PadLeft(w));
            sb.Append('\n');
        }
        Line(t.ColumnsName ?? "", t.Columns);
        Line(t.IndexName, t.Columns.Select(_ => ""));
        for (var r = 0; r < t.Index.Count; r++) Line(t.Index[r], cells[r]);
        return sb.ToString().TrimEnd('\n');
    }

    /// <summary>to_csv: full-precision numbers (Python repr), blanks empty, Windows line ends, minimal quoting.</summary>
    public static string Csv(PivotTable t)
    {
        var sb = new StringBuilder();
        void Row(IEnumerable<string> fields) => sb.Append(string.Join(",", fields.Select(Quote))).Append("\r\n");
        Row(t.Columns.Prepend(t.IndexName));
        for (var r = 0; r < t.Index.Count; r++)
        {
            var row = t.Values[r];
            Row(row.Select((v, c) => double.IsNaN(v) ? "" : t.IsInteger(c) ? Py.IntText(v) : Py.FloatRepr(v)).Prepend(t.Index[r]));
        }
        return sb.ToString();
    }

    private static string Quote(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    public static void WriteCsv(PivotTable t, string path) =>
        File.WriteAllText(path, Csv(t), new UTF8Encoding(false));
}
