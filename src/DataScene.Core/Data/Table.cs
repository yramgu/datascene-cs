namespace DataScene.Core.Data;

/// <summary>An immutable set of equally long columns with unique names, in source order.</summary>
public sealed class Table
{
    private readonly Dictionary<string, Column> byName;

    public Table(IEnumerable<Column> columns)
    {
        Columns = columns.ToList();
        byName = new Dictionary<string, Column>(StringComparer.Ordinal);
        foreach (var c in Columns)
        {
            if (!byName.TryAdd(c.Name, c)) throw new ArgumentException($"duplicate column {c.Name}");
        }
        RowCount = Columns.Count == 0 ? 0 : Columns[0].Length;
        if (Columns.Any(c => c.Length != RowCount)) throw new ArgumentException("columns differ in length");
    }

    public static Table Empty { get; } = new([]);

    public IReadOnlyList<Column> Columns { get; }
    public int RowCount { get; }
    public IEnumerable<string> Names => Columns.Select(c => c.Name);

    public Column this[string name] =>
        byName.TryGetValue(name, out var c) ? c : throw new KeyNotFoundException($"no field named {Py.Repr(name)}");

    public bool Has(string name) => byName.ContainsKey(name);

    public bool TryGet(string name, out Column column) => byName.TryGetValue(name, out column!);

    /// <summary>This table plus a column (replacing one of the same name in place).</summary>
    public Table With(Column column)
    {
        var cols = Columns.ToList();
        var i = cols.FindIndex(c => c.Name == column.Name);
        if (i >= 0) cols[i] = column;
        else cols.Add(column);
        return new Table(cols);
    }

    public Table Take(IReadOnlyList<int> rows) => new(Columns.Select(c => c.Take(rows)));
}
