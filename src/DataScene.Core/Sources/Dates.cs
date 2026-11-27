using System.Globalization;
using System.Text.RegularExpressions;
using DataScene.Core.Data;

namespace DataScene.Core.Sources;

/// <summary>ISO dates in text columns (Python sources.detect_dates and pd.to_datetime for the "date" type).</summary>
public static partial class Dates
{
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}(?:[ T][0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:\.[0-9]+)?)?)?$")]
    private static partial Regex IsoDate();

    public static bool LooksIso(string s) => IsoDate().IsMatch(s);

    /// <summary>Parse an ISO date or datetime as pandas does (microsecond precision), or null.</summary>
    public static DateTime? ParseIso(string s)
    {
        if (!LooksIso(s)) return null;
        var date = s[..10];
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return null;
        if (s.Length == 10) return d;
        var time = s[11..];
        var parts = time.Split(':');
        var h = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var m = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var sec = 0;
        long micro = 0;
        if (parts.Length > 2)
        {
            var sp = parts[2].Split('.');
            sec = int.Parse(sp[0], CultureInfo.InvariantCulture);
            if (sp.Length > 1) micro = long.Parse(sp[1].PadRight(6, '0')[..6], CultureInfo.InvariantCulture);
        }
        if (h > 23 || m > 59 || sec > 59) return null;
        return d.AddHours(h).AddMinutes(m).AddSeconds(sec).AddTicks(micro * 10);
    }

    /// <summary>A text column whose values are all ISO dates becomes a date column; anything else is returned as is.</summary>
    public static Column Detect(Column c)
    {
        if (c.Kind != ColumnKind.Text) return c;
        var texts = c.Texts!;
        if (texts.All(t => t is null)) return c;
        var parsed = new DateTime?[texts.Length];
        for (var i = 0; i < texts.Length; i++)
        {
            if (texts[i] is not { } t) continue;
            parsed[i] = ParseIso(t);
            if (parsed[i] is null) return c;
        }
        return Column.FromDates(c.Name, parsed);
    }

    public static Table DetectAll(Table t, ISet<string>? skip = null) =>
        new(t.Columns.Select(c => skip is not null && skip.Contains(c.Name) ? c : Detect(c)));

    /// <summary>pd.to_datetime(errors="coerce") for a column the user typed as a date.</summary>
    public static Column Coerce(Column c) => c.Kind switch
    {
        ColumnKind.Date => c,
        ColumnKind.Text => Column.FromDates(c.Name, c.Texts!.Select(t => t is null ? null : ParseIso(t) ?? ParseLoose(t)).ToArray()),
        ColumnKind.Number => Column.FromDates(c.Name, c.Numbers!.Select(v =>
            double.IsNaN(v) ? (DateTime?)null : DateTime.UnixEpoch.AddTicks((long)(v / 100))).ToArray()),  // ns since 1970
        _ => Column.FromDates(c.Name, new DateTime?[c.Length]),
    };

    private static DateTime? ParseLoose(string s) =>
        DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var d) ? d : null;
}
