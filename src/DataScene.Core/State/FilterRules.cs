using System.Globalization;
using System.Text.Json.Nodes;
using DataScene.Core.Data;
using DataScene.Core.Pipeline;
using DataScene.Core.Sources;
using DataScene.Core.Spec;

namespace DataScene.Core.State;

/// <summary>How filters are offered and edited (Python ui/filters.py).</summary>
public static class FilterRules
{
    public static readonly IReadOnlyDictionary<string, string> KindLabels =
        new Dictionary<string, string> { ["values"] = "is one of", ["range"] = "between", ["text"] = "contains" };

    /// <summary>Up to this many values: checkboxes; more: a searchable list.</summary>
    public const int CheckboxLimit = 12;

    /// <summary>Filter kinds that make sense for a field, the default first.</summary>
    public static IReadOnlyList<string> KindsFor(FieldInfo info)
    {
        if (info.IsMeasure) return ["range", "values"];
        if (info.Dtype is "number" or "date") return ["values", "range"];
        return ["values", "text"];
    }

    /// <summary>A new filter of the field's default kind; "is one of" starts with every value ticked.</summary>
    public static Filter New(string field, FieldInfo info, IReadOnlyList<string> domain)
    {
        var kind = KindsFor(info)[0];
        return new Filter { Field = field, Kind = kind, Values = kind == "values" ? [.. domain] : [] };
    }

    /// <summary>The same filter switched to another kind (values start all ticked; range and text empty).</summary>
    public static Filter WithKind(Filter f, string kind, IReadOnlyList<string> domain) =>
        new() { Field = f.Field, Kind = kind, Values = kind == "values" ? [.. domain] : [] };

    /// <summary>The smallest and largest value as text (the range boxes' placeholders), or ("", "").</summary>
    public static (string Lo, string Hi) Range(Dataset ds, string field)
    {
        var c = ds.Table[field];
        var present = Enumerable.Range(0, c.Length).Where(i => !c.IsBlank(i)).ToList();
        if (present.Count == 0) return ("", "");
        return c.Kind switch
        {
            ColumnKind.Number => (Keys.FormatNumber(present.Min(i => c.Numbers![i])), Keys.FormatNumber(present.Max(i => c.Numbers![i]))),
            ColumnKind.Date => (Keys.FormatDate(present.Min(i => c.Dates![i]!.Value)), Keys.FormatDate(present.Max(i => c.Dates![i]!.Value))),
            _ => ("", ""),
        };
    }

    /// <summary>
    /// A range box's text as stored in the filter: empty = no limit (null); a number, or for a date field the day
    /// as YYYY-MM-DD. False when the text is neither.
    /// </summary>
    public static bool TryParseBound(string text, bool isDate, out JsonNode? value)
    {
        value = null;
        var t = text.Trim();
        if (t.Length == 0) return true;
        if (isDate)
        {
            var d = Dates.ParseIso(t) ?? (DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) ? p : null);
            if (d is null) return false;
            value = d.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }
        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) return false;
        value = v;
        return true;
    }

    /// <summary>"all" / "3 of 6" for value filters, "set" for a range with a limit.</summary>
    public static string Summary(Filter f, IReadOnlyList<string> domain) => f.Kind switch
    {
        "values" => domain.Count(f.Values.Contains) is var n && n == domain.Count ? "all" : $"{n} of {domain.Count}",
        "range" => f.Min is null && f.Max is null ? "" : "set",
        _ => "",
    };
}
