using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataScene.Core.Spec;
using Project = DataScene.Core.Spec.Project;

namespace DataScene.Core.Projects;

/// <summary>Project files (.dplot): JSON in the same format as the Python app writes, so both apps share them.</summary>
public static class ProjectFile
{
    public const string Suffix = ".dplot";

    // As Python's json.dumps(indent=2, ensure_ascii=False) + "\n".
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, IndentSize = 2, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static Project Load(string path)
    {
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));
        }
        catch (JsonException ex)
        {
            throw new SpecError($"{Path.GetFileName(path)} is not a valid project file: {ex.Message}");
        }
        return Project.FromJson(node);
    }

    /// <summary>The file's text: dataset paths become relative to the project folder when possible.</summary>
    public static string Text(Project project, string path)
    {
        var full = Path.GetFullPath(path);
        var d = project.ToJson();
        foreach (var ds in d["datasets"]!.AsArray())
            ds!["path"] = PortablePath(ds["path"]!.GetValue<string>(), Path.GetDirectoryName(full)!);
        return d.ToJsonString(Options) + "\n";
    }

    /// <summary>Write atomically (a temporary file, then replace).</summary>
    public static void Save(Project project, string path)
    {
        var full = Path.GetFullPath(path);
        var tmp = full + ".tmp";
        File.WriteAllText(tmp, Text(project, full), new UTF8Encoding(false));
        File.Move(tmp, full, overwrite: true);
    }

    /// <summary>Absolute paths relative to <paramref name="baseDir"/> (not across drives), with forward slashes.</summary>
    public static string PortablePath(string p, string baseDir)
    {
        if (Path.IsPathFullyQualified(p))
        {
            var rel = Path.GetRelativePath(baseDir, p);
            if (!Path.IsPathFullyQualified(rel)) p = rel;  // GetRelativePath returns p itself across drives
        }
        return p.Replace('\\', '/');
    }
}
