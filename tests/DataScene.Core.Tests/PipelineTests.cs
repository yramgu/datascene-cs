using System.Text.Json.Nodes;
using DataScene.Core.Pipeline;
using DataScene.Core.Sources;
using DataScene.Core.Spec;

namespace DataScene.Core.Tests;

/// <summary>The datasets the plot golden cases use, loaded once (as export_golden.py's demo_datasets).</summary>
public static class GoldenDatasets
{
    private static readonly Lazy<Dictionary<string, Dataset>> All = new(Load);

    public static Dataset Get(string name) => All.Value[name];

    public static IEnumerable<string> Names => All.Value.Keys;

    private static Dictionary<string, Dataset> Load()
    {
        var project = Project.FromJson(JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.Demo, "demo.dplot"))));
        Dataset Demo(string id)
        {
            var r = project.Dataset(id);
            return new Dataset(Loader.Load(r, Golden.Demo), r.CategoryOrders, r.Name);
        }
        var orders = new Dictionary<string, List<string>> { ["code"] = ["x20"], ["grp"] = ["j", "nope", "c"] };
        return new()
        {
            ["lab"] = Demo("lab"),
            ["csv"] = Demo("csv"),
            ["mixed"] = new Dataset(CsvSource.Read(Path.Combine(Golden.Fixtures, "mixed.csv")), orders, "mixed"),
            ["large"] = new Dataset(CsvSource.Read(Path.Combine(Golden.Fixtures, "large.csv")), null, "large"),
        };
    }
}

public class DatasetTests
{
    public static TheoryData<string> Names() => new("lab", "csv", "mixed", "large");

    [Theory]
    [MemberData(nameof(Names))]
    public void Schema_domains_bins_and_keys_match_python(string name)
    {
        var expected = Golden.Load("datasets")["datasets"]![name]!;
        var ds = GoldenDatasets.Get(name);
        Assert.Equal(expected["columns"]!.AsArray().Select(c => c!.GetValue<string>()), ds.Schema.Keys);
        foreach (var (field, e) in expected["fields"]!.AsObject())
        {
            var info = ds.Field(field);
            var actual = new JsonObject
            {
                ["dtype"] = info.Dtype, ["role"] = info.Role, ["n_distinct"] = info.NDistinct,
                ["domain"] = new JsonArray(ds.Domain(field).Select(k => (JsonNode?)k).ToArray()),
                ["keys"] = new JsonArray(ds.KeysOf(field).Select(k => (JsonNode?)k).ToArray()),
            };
            if (info.IsMeasure)
            {
                var b = ds.BinsOf(field);
                actual["bins"] = new JsonObject
                {
                    ["start"] = b.Start, ["step"] = b.Step,
                    ["labels"] = new JsonArray(b.Labels.Select(l => (JsonNode?)l).ToArray()),
                };
            }
            Golden.AssertSame(e, actual, $"{name}.{field}");
        }
    }

    [Fact]
    public void Nice_steps_match_python()
    {
        foreach (var c in Golden.Load("format")["nice_step"]!.AsArray())
            Assert.Equal(Golden.Num(c!["step"]!), Bins.NiceStep(Golden.Num(c["raw"]!)), 12);
    }
}
