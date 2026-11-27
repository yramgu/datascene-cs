using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DataScene.Core.Projects;
using DataScene.Core.Sources;

namespace DataScene.App.Services;

/// <summary>An autosaved project: what it holds, which project file it belongs to, and when it was written.</summary>
public sealed record AutosaveEntry(string File, JsonObject Project, string? Of, DateTime SavedAt);

/// <summary>
/// A copy of the unsaved project in the app-data folder, never over the user's own file (Python ui/autosave.py).
/// Each project (or "untitled") has one autosave file, with absolute data paths so it restores from anywhere.
/// Saving or discarding removes it.
/// </summary>
public sealed class Autosave(string? folder = null)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly string dir = folder ?? Path.Combine(AppPaths.DataDir, "autosave");

    private static string Key(string? projectPath)
    {
        if (projectPath is null) return "untitled";
        var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectPath).ToLowerInvariant()));
        return Convert.ToHexStringLower(bytes)[..16];
    }

    public string FileFor(string? projectPath) => Path.Combine(dir, Key(projectPath) + ".json");

    /// <summary>Write the session's project (dataset paths made absolute).</summary>
    public string Write(Session session)
    {
        var d = session.Project.ToJson();
        var datasets = d["datasets"]!.AsArray();
        for (var i = 0; i < session.Project.Datasets.Count; i++)
            datasets[i]!["path"] = Loader.ResolvePath(session.Project.Datasets[i], session.BaseDir);
        Directory.CreateDirectory(dir);
        var target = FileFor(session.Path);
        var payload = new JsonObject
        {
            ["autosave_of"] = session.Path,
            ["saved_at"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["project"] = d,
        };
        var tmp = target + ".tmp";
        File.WriteAllText(tmp, payload.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        File.Move(tmp, target, overwrite: true);
        return target;
    }

    /// <summary>The autosave of a project, if it is newer than the project file itself.</summary>
    public AutosaveEntry? Find(string? projectPath)
    {
        var f = FileFor(projectPath);
        if (!File.Exists(f)) return null;
        AutosaveEntry entry;
        try
        {
            var payload = JsonNode.Parse(File.ReadAllText(f))!.AsObject();
            entry = new AutosaveEntry(f, payload["project"]!.AsObject().DeepClone().AsObject(),
                                      payload["autosave_of"]?.GetValue<string>(),
                                      DateTime.Parse(payload["saved_at"]!.GetValue<string>(), CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is JsonException or IOException or FormatException or InvalidOperationException or NullReferenceException)
        {
            TryDelete(f);  // unreadable: nothing to restore
            return null;
        }
        if (projectPath is not null && File.Exists(projectPath) && File.GetLastWriteTimeUtc(projectPath) >= File.GetLastWriteTimeUtc(f))
        {
            TryDelete(f);  // the project was saved after the autosave
            return null;
        }
        return entry;
    }

    public void Remove(string? projectPath) => TryDelete(FileFor(projectPath));

    private static void TryDelete(string f)
    {
        try
        {
            File.Delete(f);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // best effort
        }
    }
}
