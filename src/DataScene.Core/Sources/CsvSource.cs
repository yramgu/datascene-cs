using System.Globalization;
using System.Text;
using DataScene.Core.Data;
using DataScene.Core.Spec;
using nietras.SeparatedValues;

namespace DataScene.Core.Sources;

/// <summary>An error in a data source, phrased for the user (Python: ValueError from sources.py).</summary>
public sealed class SourceError(string message) : Exception(message);

/// <summary>
/// CSV files read as pandas.read_csv does in the Python app: same delimiter sniffing, missing-value markers,
/// int / float / bool / text inference, decimal comma, ISO dates, and column type overrides.
/// </summary>
public static class CsvSource
{
    /// <summary>pandas' default missing-value markers.</summary>
    private static readonly HashSet<string> NaValues =
    [
        "", "#N/A", "#N/A N/A", "#NA", "-1.#IND", "-1.#QNAN", "-NaN", "-nan", "1.#IND", "1.#QNAN", "<NA>", "N/A", "NA",
        "NULL", "NaN", "None", "n/a", "nan", "null",
    ];

    private static readonly HashSet<string> TrueValues = ["True", "TRUE", "true"];
    private static readonly HashSet<string> FalseValues = ["False", "FALSE", "false"];

    /// <summary>The CSV encodings offered in the app, by their Python names.</summary>
    public static readonly (string Label, string Name)[] Encodings =
        [("UTF-8", "utf-8"), ("UTF-8 with BOM", "utf-8-sig"), ("Latin-1", "latin-1"), ("UTF-16", "utf-16")];

    public static string ReadText(string path, string encoding)
    {
        if (!File.Exists(path)) throw new FileNotFoundException(path, path);
        var bytes = File.ReadAllBytes(path);
        var enc = EncodingFor(encoding);
        try
        {
            var text = enc.GetString(bytes);
            return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;  // pandas drops a UTF BOM
        }
        catch (DecoderFallbackException)
        {
            throw new SourceError($"{Path.GetFileName(path)} is not valid {encoding} text: choose another encoding");
        }
    }

    private static Encoding EncodingFor(string name) => name.ToLowerInvariant().Replace('_', '-') switch
    {
        "utf-8" or "utf8" or "utf-8-sig" => new UTF8Encoding(false, true),
        "latin-1" or "latin1" or "iso-8859-1" => Encoding.Latin1,
        "utf-16" or "utf16" => new UnicodeEncoding(false, true, true),
        "utf-16-le" => new UnicodeEncoding(false, false, true),
        "utf-16-be" => new UnicodeEncoding(true, false, true),
        "ascii" => new ASCIIEncoding(),
        _ => Encoding.GetEncoding(name),
    };

    /// <summary>The delimiter Python would sniff from the first 64 K characters.</summary>
    public static char SniffDelimiter(string path, string encoding = "utf-8")
    {
        var text = ReadText(path, encoding);
        return CsvSniffer.Sniff(text.Length > 65536 ? text[..65536] : text);
    }

    public static Table Read(string path, CsvOptions? options = null)
    {
        var o = options ?? new CsvOptions();
        var text = ReadText(path, o.Encoding);
        var sep = string.IsNullOrEmpty(o.Delimiter) ? CsvSniffer.Sniff(text.Length > 65536 ? text[..65536] : text) : o.Delimiter[0];
        var rows = Split(text, sep);

        List<string> names;
        if (o.Header)
        {
            names = rows.Count > 0 ? HeaderNames(rows[0]) : [];
            rows = rows.Skip(1).ToList();
        }
        else
        {
            var width = rows.Count == 0 ? 0 : rows.Max(r => r.Length);
            names = Enumerable.Range(1, width).Select(i => $"column_{i}").ToList();
        }
        for (var r = 0; r < rows.Count; r++)
        {
            if (rows[r].Length > names.Count)
                throw new SourceError($"Error tokenizing data. C error: Expected {names.Count} fields in line {r + (o.Header ? 2 : 1)}, saw {rows[r].Length}");
        }

        var textCols = o.ColumnTypes.Where(kv => kv.Value is "category" or "text").Select(kv => kv.Key).ToHashSet();
        var columns = new List<Column>();
        for (var c = 0; c < names.Count; c++)
        {
            var raw = new string?[rows.Count];
            for (var r = 0; r < rows.Count; r++)
            {
                var v = c < rows[r].Length ? rows[r][c] : null;
                raw[r] = v is null || NaValues.Contains(v) ? null : v;
            }
            columns.Add(textCols.Contains(names[c]) ? Column.FromTexts(names[c], raw) : Infer(names[c], raw, o.Decimal));
        }
        var table = Dates.DetectAll(new Table(columns), o.ColumnTypes.Keys.ToHashSet());

        foreach (var (col, type) in o.ColumnTypes)
        {
            if (!table.Has(col)) throw new SourceError($"column type set for unknown column {Py.Repr(col)}");
            if (type == "number") table = table.With(ToNumeric(table[col]));
            else if (type == "date") table = table.With(Dates.Coerce(table[col]));
        }
        return table;
    }

    /// <summary>Fields of every non-blank line (quotes and doubled quotes as in RFC 4180).</summary>
    private static List<string[]> Split(string text, char sep)
    {
        var rows = new List<string[]>();
        using var reader = Sep.New(sep).Reader(o => o with
        {
            HasHeader = false,
            Unescape = true,
            DisableColCountCheck = true,
        }).FromText(text);
        foreach (var row in reader)
        {
            var fields = new string[row.ColCount];
            for (var i = 0; i < fields.Length; i++) fields[i] = row[i].ToString();
            if (fields.Length == 1 && fields[0].Length == 0) continue;  // pandas skips blank lines
            rows.Add(fields);
        }
        return rows;
    }

    /// <summary>pandas column names: empty ones become "Unnamed: i", repeats get ".1", ".2", …</summary>
    private static List<string> HeaderNames(string[] header)
    {
        var names = new List<string>();
        var seen = new Dictionary<string, int>();
        for (var i = 0; i < header.Length; i++)
        {
            var n = header[i].Length == 0 ? $"Unnamed: {i}" : header[i];
            var name = n;
            while (seen.TryGetValue(name, out var count))
            {
                seen[n] = count + 1;
                name = $"{n}.{count}";
                if (!seen.ContainsKey(name)) break;
            }
            seen.TryAdd(n, 1);
            seen.TryAdd(name, 1);
            names.Add(name);
        }
        return names;
    }

    /// <summary>pandas' C parser: int64, else float64, else bool, else text (all blank → float64).</summary>
    private static Column Infer(string name, string?[] raw, string decimalSep)
    {
        var present = raw.Where(v => v is not null).Select(v => v!).ToList();
        if (present.Count == 0) return Column.FromNumbers(name, raw.Select(_ => double.NaN).ToArray());

        if (present.All(IsInt))
        {
            var values = raw.Select(v => v is null ? double.NaN : (double)long.Parse(v.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)).ToArray();
            return Column.FromNumbers(name, values, isInteger: present.Count == raw.Length);
        }
        var nums = new double[raw.Length];
        var allNumbers = true;
        for (var i = 0; i < raw.Length && allNumbers; i++)
        {
            if (raw[i] is null) nums[i] = double.NaN;
            else if (TryFloat(raw[i]!, decimalSep, out var d)) nums[i] = d;
            else allNumbers = false;
        }
        if (allNumbers) return Column.FromNumbers(name, nums);
        if (raw.Length == present.Count && present.All(v => TrueValues.Contains(v) || FalseValues.Contains(v)))
            return Column.FromBools(name, raw.Select(v => (bool?)TrueValues.Contains(v!)).ToArray());
        if (present.All(v => TrueValues.Contains(v) || FalseValues.Contains(v)))
            return Column.FromTexts(name, raw.Select(v => v is null ? null : TrueValues.Contains(v) ? "True" : "False").ToArray());
        return Column.FromTexts(name, raw);
    }

    private static bool IsInt(string s)
    {
        var t = s.Trim();
        var i = t.Length > 0 && (t[0] == '+' || t[0] == '-') ? 1 : 0;
        if (i >= t.Length) return false;
        for (; i < t.Length; i++)
        {
            if (t[i] is < '0' or > '9') return false;
        }
        return long.TryParse(t, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>pandas' float parsing: [+-]digits[.digits][e[+-]digits], inf; the decimal mark is configurable.</summary>
    private static bool TryFloat(string s, string decimalSep, out double value)
    {
        value = double.NaN;
        var t = s.Trim();
        if (t.Length == 0) return false;
        var lower = t.ToLowerInvariant().TrimStart('+');
        if (lower is "inf" or "infinity") { value = double.PositiveInfinity; return true; }
        if (lower is "-inf" or "-infinity") { value = double.NegativeInfinity; return true; }
        var dec = decimalSep.Length > 0 ? decimalSep[0] : '.';
        var sb = new StringBuilder(t.Length);
        var i = 0;
        if (t[i] is '+' or '-') sb.Append(t[i++]);
        var digits = 0;
        while (i < t.Length && char.IsAsciiDigit(t[i])) { sb.Append(t[i++]); digits++; }
        if (i < t.Length && t[i] == dec)
        {
            sb.Append('.');
            i++;
            while (i < t.Length && char.IsAsciiDigit(t[i])) { sb.Append(t[i++]); digits++; }
        }
        if (digits == 0) return false;
        if (i < t.Length && t[i] is 'e' or 'E')
        {
            sb.Append('e');
            i++;
            if (i < t.Length && t[i] is '+' or '-') sb.Append(t[i++]);
            var expDigits = 0;
            while (i < t.Length && char.IsAsciiDigit(t[i])) { sb.Append(t[i++]); expDigits++; }
            if (expDigits == 0) return false;
        }
        if (i != t.Length) return false;
        return double.TryParse(sb.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>pd.to_numeric(errors="coerce").</summary>
    public static Column ToNumeric(Column c) => c.Kind switch
    {
        ColumnKind.Number => c,
        ColumnKind.Bool => Column.FromNumbers(c.Name, c.Bools!.Select(b => b is null ? double.NaN : b.Value ? 1 : 0).ToArray()),
        ColumnKind.Text => Column.FromNumbers(c.Name, c.Texts!.Select(t =>
            t is not null && TryFloat(t, ".", out var d) ? d : double.NaN).ToArray()),
        _ => Column.FromNumbers(c.Name, c.Dates!.Select(d =>
            d is null ? double.NaN : (d.Value - DateTime.UnixEpoch).Ticks * 100.0).ToArray()),
    };
}
