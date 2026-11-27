namespace DataScene.Core.Data;

/// <summary>
/// A field's type and role. Role "dimension": used to group or split (X categories, colour, facet, value
/// filters). Role "measure": numbers that get aggregated, binned when used as a dimension.
/// </summary>
public sealed record FieldInfo(string Name, string Dtype, string Role, int NDistinct)
{
    /// <summary>A number with this many distinct values or fewer is a dimension (e.g. temp_C, vbat_V).</summary>
    public const int NumericDimensionMaxDistinct = 12;

    public bool IsNumber => Dtype == "number";
    public bool IsMeasure => Role == "measure";

    public static FieldInfo Infer(Column c)
    {
        var n = c.CountDistinct();
        return c.Kind switch
        {
            ColumnKind.Bool => new(c.Name, "bool", "dimension", n),
            ColumnKind.Number => new(c.Name, "number", n <= NumericDimensionMaxDistinct ? "dimension" : "measure", n),
            ColumnKind.Date => new(c.Name, "date", "dimension", n),
            _ => new(c.Name, "category", "dimension", n),
        };
    }
}

public static class Schema
{
    public static Dictionary<string, FieldInfo> Infer(Table t) =>
        t.Columns.ToDictionary(c => c.Name, FieldInfo.Infer);
}
