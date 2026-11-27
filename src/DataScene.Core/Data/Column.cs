namespace DataScene.Core.Data;

/// <summary>What a column holds. Python: float64/int64 → Number, datetime64 → Date, bool → Bool, str/object → Text.</summary>
public enum ColumnKind { Number, Date, Text, Bool }

/// <summary>
/// One typed column. Exactly one of the value arrays is set, according to <see cref="Kind"/>.
/// Blanks: NaN for numbers, null otherwise.
/// </summary>
public sealed class Column
{
    private Column(string name, ColumnKind kind, int length)
    {
        Name = name;
        Kind = kind;
        Length = length;
    }

    public string Name { get; }
    public ColumnKind Kind { get; }
    public int Length { get; }

    /// <summary>Number values; NaN is a blank.</summary>
    public double[]? Numbers { get; private init; }

    public DateTime?[]? Dates { get; private init; }
    public string?[]? Texts { get; private init; }
    public bool?[]? Bools { get; private init; }

    /// <summary>
    /// A number column holding whole numbers only and no blanks (pandas int64). Display keys are the same either
    /// way; it matters for calculated fields (pandas keeps int64 through + − * // %).
    /// </summary>
    public bool IsInteger { get; private init; }

    public static Column FromNumbers(string name, double[] values, bool isInteger = false) =>
        new(name, ColumnKind.Number, values.Length) { Numbers = values, IsInteger = isInteger };

    public static Column FromDates(string name, DateTime?[] values) =>
        new(name, ColumnKind.Date, values.Length) { Dates = values };

    public static Column FromTexts(string name, string?[] values) =>
        new(name, ColumnKind.Text, values.Length) { Texts = values };

    public static Column FromBools(string name, bool?[] values) =>
        new(name, ColumnKind.Bool, values.Length) { Bools = values };

    public bool IsBlank(int i) => Kind switch
    {
        ColumnKind.Number => double.IsNaN(Numbers![i]),
        ColumnKind.Date => Dates![i] is null,
        ColumnKind.Text => Texts![i] is null,
        _ => Bools![i] is null,
    };

    public bool HasBlanks()
    {
        for (var i = 0; i < Length; i++)
            if (IsBlank(i)) return true;
        return false;
    }

    /// <summary>The value at row i as an object (double, DateTime, string, bool), or null for a blank.</summary>
    public object? Get(int i) => Kind switch
    {
        ColumnKind.Number => double.IsNaN(Numbers![i]) ? null : Numbers[i],
        ColumnKind.Date => Dates![i],
        ColumnKind.Text => Texts![i],
        _ => Bools![i],
    };

    public Column Rename(string name) => Kind switch
    {
        ColumnKind.Number => FromNumbers(name, Numbers!, IsInteger),
        ColumnKind.Date => FromDates(name, Dates!),
        ColumnKind.Text => FromTexts(name, Texts!),
        _ => FromBools(name, Bools!),
    };

    /// <summary>The given rows, in the given order.</summary>
    public Column Take(IReadOnlyList<int> rows) => Kind switch
    {
        ColumnKind.Number => FromNumbers(Name, Pick(Numbers!, rows), IsInteger),
        ColumnKind.Date => FromDates(Name, Pick(Dates!, rows)),
        ColumnKind.Text => FromTexts(Name, Pick(Texts!, rows)),
        _ => FromBools(Name, Pick(Bools!, rows)),
    };

    private static T[] Pick<T>(T[] values, IReadOnlyList<int> rows)
    {
        var result = new T[rows.Count];
        for (var i = 0; i < result.Length; i++) result[i] = values[rows[i]];
        return result;
    }

    /// <summary>Number of distinct non-blank values (pandas nunique(dropna=True)).</summary>
    public int CountDistinct() => Kind switch
    {
        // -0.0 == 0.0 for pandas too; NaN excluded.
        ColumnKind.Number => Numbers!.Where(v => !double.IsNaN(v)).Select(v => v == 0 ? 0.0 : v).Distinct().Count(),
        ColumnKind.Date => Dates!.Where(v => v is not null).Distinct().Count(),
        ColumnKind.Text => Texts!.Where(v => v is not null).Distinct(StringComparer.Ordinal).Count(),
        _ => Bools!.Where(v => v is not null).Distinct().Count(),
    };

    public override string ToString() => $"{Name} ({Kind}, {Length} rows)";
}
