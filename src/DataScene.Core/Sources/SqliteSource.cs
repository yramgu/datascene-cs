using System.Globalization;
using System.Text.RegularExpressions;
using DataScene.Core.Data;
using Microsoft.Data.Sqlite;

namespace DataScene.Core.Sources;

/// <summary>
/// SQLite tables, views and queries, opened read-only. Column types follow pandas.read_sql_query: whole numbers
/// only → integer column, numbers with NULLs or reals → number column, text → text (ISO dates → date).
/// </summary>
public static partial class SqliteSource
{
    /// <summary>Tables and views a SQLite file offers, for the source picker.</summary>
    public static List<string> Objects(string path)
    {
        using var con = Open(path);
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table', 'view') "
                          + "AND name NOT LIKE 'sqlite_%' ORDER BY name";
        using var r = cmd.ExecuteReader();
        var names = new List<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }

    /// <summary>Tables and views with their size: ("rf_measurements", "view · 2,430 rows"), for the source dialog.</summary>
    public static List<(string Name, string Info)> ObjectsWithInfo(string path)
    {
        using var con = Open(path);
        var objects = new List<(string, string)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT name, type FROM sqlite_master WHERE type IN ('table', 'view') "
                              + "AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var r = cmd.ExecuteReader();
            while (r.Read()) objects.Add((r.GetString(0), r.GetString(1)));
        }
        return objects.Select(o =>
        {
            string info;
            try
            {
                using var count = con.CreateCommand();
                count.CommandText = $"SELECT count(*) FROM \"{o.Item1.Replace("\"", "\"\"")}\"";
                info = $"{Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture).ToString("N0", CultureInfo.InvariantCulture)} rows";
            }
            catch (SqliteException)
            {
                info = "";
            }
            return (o.Item1, o.Item2 == "view" ? $"view · {info}" : info);
        }).ToList();
    }

    /// <summary>One table/view, or the result of a query (give exactly one of table and sql).</summary>
    public static Table Read(string path, string? table = null, string? sql = null)
    {
        if ((table is null) == (sql is null)) throw new ArgumentException("give exactly one of table or sql");
        if (table is not null)
        {
            if (!Objects(path).Contains(table))
                throw new SourceError($"{Path.GetFileName(path)} has no table or view named {Py.Repr(table)}");
            sql = $"SELECT * FROM \"{table.Replace("\"", "\"\"")}\"";
        }
        using var con = Open(path);
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        try
        {
            using var r = cmd.ExecuteReader();
            var names = Enumerable.Range(0, r.FieldCount).Select(r.GetName).ToList();
            var values = names.Select(_ => new List<object?>()).ToList();
            while (r.Read())
            {
                for (var i = 0; i < names.Count; i++) values[i].Add(r.IsDBNull(i) ? null : r.GetValue(i));
            }
            return Dates.DetectAll(new Table(names.Select((n, i) => ToColumn(n, values[i]))));
        }
        catch (SqliteException ex)
        {
            throw new SourceError($"Execution failed on sql {Py.Repr(sql!)}: {SqliteMessage(ex)}");
        }
    }

    internal static SqliteConnection Open(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException(full, full);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = full, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        con.Open();
        return con;
    }

    [GeneratedRegex(@"^SQLite Error \d+: '(.*)'\.$", RegexOptions.Singleline)]
    private static partial Regex ErrorText();

    private static string SqliteMessage(SqliteException ex)
    {
        var m = ErrorText().Match(ex.Message);
        return m.Success ? m.Groups[1].Value : ex.Message;
    }

    /// <summary>pandas' type inference over the Python values a column holds.</summary>
    private static Column ToColumn(string name, List<object?> values)
    {
        var present = values.Where(v => v is not null).ToList();
        if (present.Count > 0 && present.All(v => v is long))
        {
            return Column.FromNumbers(name, values.Select(v => v is long l ? l : double.NaN).ToArray(),
                                      isInteger: present.Count == values.Count);
        }
        if (present.Count > 0 && present.All(v => v is long or double))
            return Column.FromNumbers(name, values.Select(v => v is null ? double.NaN : Convert.ToDouble(v, CultureInfo.InvariantCulture)).ToArray());
        return Column.FromTexts(name, values.Select(v => v switch
        {
            null => null,
            string s => s,
            long l => l.ToString(CultureInfo.InvariantCulture),
            double d => Py.FloatRepr(d),
            byte[] b => "b'" + string.Concat(b.Select(x => x is >= 32 and < 127 && x != '\'' && x != '\\' ? ((char)x).ToString() : $"\\x{x:x2}")) + "'",
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        }).ToArray());
    }
}
