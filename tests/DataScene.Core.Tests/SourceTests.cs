using System.Text.Json.Nodes;
using DataScene.Core.Data;
using DataScene.Core.Sources;
using DataScene.Core.Spec;

namespace DataScene.Core.Tests;

public class SourceTests
{
    private static JsonNode G => Golden.Load("sources");

    public static TheoryData<string> Cases() =>
        new(G["cases"]!.AsArray().Select(c => c!["name"]!.GetValue<string>()));

    [Theory]
    [MemberData(nameof(Cases))]
    public void Source_matches_python(string name)
    {
        var c = G["cases"]!.AsArray().First(x => x!["name"]!.GetValue<string>() == name)!;
        var r = DatasetRef.FromJson(c["ref"]!.DeepClone());

        if (c["sniffed"] is { } sniffed)
            Assert.Equal(sniffed.GetValue<string>(), CsvSource.SniffDelimiter(Loader.ResolvePath(r, Golden.Fixtures), r.Csv.Encoding).ToString());

        Table table;
        try
        {
            table = Loader.Load(r, Golden.Fixtures);
        }
        catch (Exception ex) when (c["error"] is not null)
        {
            var expected = c["error"]!.GetValue<string>();
            if (expected == "FileNotFoundError") Assert.IsType<FileNotFoundException>(ex);
            else Assert.Equal(expected[(expected.IndexOf(": ", StringComparison.Ordinal) + 2)..], ex.Message);
            return;
        }
        Assert.Null(c["error"]);

        var expectedTable = c["table"]!;
        Assert.Equal(expectedTable["columns"]!.AsArray().Select(x => x!.GetValue<string>()), table.Names);
        var diffs = new List<string>();
        foreach (var col in table.Columns)
            diffs.AddRange(Golden.ColumnDiff(expectedTable["data"]![col.Name]!, col, col.Name));
        Assert.True(diffs.Count == 0, string.Join("\n", diffs.Take(10)));

        var schema = Schema.Infer(table).Values.Select(f => new JsonObject
        {
            ["name"] = f.Name, ["dtype"] = f.Dtype, ["role"] = f.Role, ["n_distinct"] = f.NDistinct,
        });
        Golden.AssertSame(c["schema"], new JsonArray(schema.ToArray<JsonNode?>()), "schema");
    }

    [Fact]
    public void Sqlite_objects() =>
        Assert.Equal(G["sqlite_objects"]!.AsArray().Select(x => x!.GetValue<string>()),
                     SqliteSource.Objects(Path.Combine(Golden.Fixtures, "types.sqlite")));
}
