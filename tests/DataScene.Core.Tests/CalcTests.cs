using System.Globalization;
using System.Text.Json.Nodes;
using DataScene.Core.Calc;
using DataScene.Core.Data;
using DataScene.Core.Spec;
using Microsoft.Data.Sqlite;

namespace DataScene.Core.Tests;

public class CalcTests
{
    private static JsonNode G => Golden.Load("calc");

    private static readonly Lazy<Table> Lab = new(() =>
        Sources.SqliteSource.Read(Path.Combine(Golden.Demo, "lab_results.sqlite"), table: "rf_measurements"));

    private static readonly Lazy<Table> Mixed = new(() => Sources.CsvSource.Read(Path.Combine(Golden.Fixtures, "mixed.csv")));

    private static List<string> RunCases(JsonArray cases, Table table, string section)
    {
        var failures = new List<string>();
        foreach (var c in cases)
        {
            var expr = c!["expr"]!.GetValue<string>();
            string? error = null;
            Column? result = null;
            try
            {
                result = CalcEngine.Evaluate(expr, table);
            }
            catch (CalcError ex)
            {
                error = ex.Message;
            }
            if (c["error"] is { } expected)
            {
                if (error != expected.GetValue<string>())
                    failures.Add($"{section} {expr}: expected error {expected}, got {error ?? "a result"}");
            }
            else if (result is null)
            {
                failures.Add($"{section} {expr}: expected a result, got error {error}");
            }
            else
            {
                failures.AddRange(Golden.ColumnDiff(c["result"]!, result, $"{section} {expr}"));
            }
        }
        return failures;
    }

    private static void AssertNone(List<string> failures) =>
        Assert.True(failures.Count == 0, $"{failures.Count} failures:\n" + string.Join("\n", failures.Take(40)));

    [Fact]
    public void Lab_expressions_match_python() => AssertNone(RunCases(G["lab"]!.AsArray(), Lab.Value, "lab"));

    [Fact]
    public void Mixed_expressions_match_python() => AssertNone(RunCases(G["mixed"]!.AsArray(), Mixed.Value, "mixed"));

    [Fact]
    public void Spaced_names_match_python()
    {
        var spaced = G["spaced"]!;
        var table = TestTables.FromGolden(spaced["table"]!);
        AssertNone(RunCases(spaced["cases"]!.AsArray(), table, "spaced"));
    }

    [Fact]
    public void Apply_matches_python()
    {
        var failures = new List<string>();
        foreach (var c in G["apply"]!.AsArray())
        {
            var calcs = c!["calcs"]!.AsArray().Select(x => new CalcField(x!["name"]!.GetValue<string>(), x["expr"]!.GetValue<string>())).ToList();
            var (table, errors) = CalcEngine.Apply(Lab.Value, calcs);
            var expectedErrors = c["errors"]!.AsObject().ToDictionary(kv => kv.Key, kv => kv.Value!.GetValue<string>());
            Assert.Equal(expectedErrors, errors);
            foreach (var (name, col) in c["columns"]!.AsObject())
                failures.AddRange(Golden.ColumnDiff(col!, table[name], $"apply {name}"));
            var expectedNew = c["columns"]!.AsObject().Select(kv => kv.Key).ToList();
            var actualNew = table.Names.Where(n => !Lab.Value.Has(n)).ToList();
            Assert.Equal(expectedNew, actualNew);
        }
        AssertNone(failures);
    }

    [Fact]
    public void Referenced_fields_match_python()
    {
        foreach (var c in G["referenced_fields"]!.AsArray())
        {
            var expected = c!["fields"]!.AsArray().Select(x => x!.GetValue<string>()).ToList();
            var actual = CalcEngine.ReferencedFields(c["expr"]!.GetValue<string>()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public void Rename_field_matches_python()
    {
        foreach (var c in G["rename_field"]!.AsArray())
        {
            var actual = CalcEngine.RenameField(c!["expr"]!.GetValue<string>(), c["old"]!.GetValue<string>(), c["new"]!.GetValue<string>());
            Assert.Equal(c["result"]!.GetValue<string>(), actual);
        }
    }

    [Fact]
    public void Check_name_matches_python()
    {
        foreach (var c in G["check_name"]!.AsArray())
        {
            var actual = CalcEngine.CheckName(c!["name"]!.GetValue<string>(), Lab.Value.Names);
            Assert.Equal(c["result"]?.GetValue<string>(), actual);
        }
    }

    [Fact]
    public void Functions_and_help_match_python()
    {
        var expected = G["functions"]!.AsObject();
        Assert.Equal(expected.Select(kv => kv.Key), CalcEngine.Functions.Select(f => f.Name));
        foreach (var f in CalcEngine.Functions)
        {
            Assert.Equal(expected[f.Name]!["min"]!.GetValue<int>(), f.MinArgs);
            Assert.Equal(expected[f.Name]!["max"]!.GetValue<int>(), f.MaxArgs);
            Assert.Equal(expected[f.Name]!["help"]!.GetValue<string>(), f.Help);
        }
        Assert.Equal(CalcEngine.OperatorsHelp, G["operators_help"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("1 +* 2")]
    [InlineData("a b")]
    [InlineData("'unterminated")]
    [InlineData("x)")]
    public void Syntax_errors_are_reported(string expr)
    {
        var ex = Assert.Throws<CalcError>(() => CalcEngine.Evaluate(expr, Lab.Value));
        Assert.StartsWith("The expression is incomplete or has a syntax error", ex.Message);
    }
}

/// <summary>
/// Test-only loaders standing in for the real Sources readers (CSV and SQLite) while those are written:
/// just enough of pandas read_sql_query / read_csv + detect_dates for the calc golden inputs.
/// </summary>
internal static class TestTables
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>A table written in the golden files' format ({columns, data: {name: {kind, dtype, values}}}).</summary>
    public static Table FromGolden(JsonNode t)
    {
        var cols = new List<Column>();
        foreach (var name in t["columns"]!.AsArray().Select(x => x!.GetValue<string>()))
        {
            var c = t["data"]![name]!;
            var values = c["values"]!.AsArray();
            cols.Add(c["kind"]!.GetValue<string>() switch
            {
                "number" => Column.FromNumbers(name, values.Select(x => x is null ? double.NaN : Golden.Num(x)).ToArray(),
                                               c["dtype"]!.GetValue<string>() == "int64"),
                "bool" => Column.FromBools(name, values.Select(x => x?.GetValue<bool>()).ToArray()),
                "date" => Column.FromDates(name, values.Select(x => x is null ? (DateTime?)null : DateTime.Parse(x.GetValue<string>(), Inv)).ToArray()),
                _ => Column.FromTexts(name, values.Select(x => x?.GetValue<string>()).ToArray()),
            });
        }
        return new Table(cols);
    }
}
