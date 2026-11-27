using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DataScene.App.Services;

/// <summary>
/// Per-user settings in %LOCALAPPDATA%\DataScene.NET\settings.json (separate from the Python app's): recent files,
/// export options and style templates. A damaged file is treated as empty. Also where the Open dialogs start, which
/// is kept for the session only.
/// </summary>
public sealed class Settings(string? path = null)
{
    private readonly string file = path ?? Path.Combine(AppPaths.DataDir, "settings.json");
    private JsonObject? data;
    private string? openedDir;  // folder of the last file picked in an Open dialog: this session only, never saved

    private JsonObject Data
    {
        get
        {
            if (data is not null) return data;
            try
            {
                data = File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                data = null;
            }
            return data ??= new JsonObject();
        }
    }

    public JsonNode? Get(string key) => Data[key];

    public string? GetString(string key) => Data[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public void Put(string key, JsonNode? value)
    {
        Data[key] = value?.DeepClone();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience: the app works without saving them.
        }
    }

    /// <summary>
    /// Where the Open dialogs (projects and data files) start: the folder of the last file picked in one during this
    /// session, else the app's folder. Not saved: every session starts in the app's folder.
    /// </summary>
    public string OpenDir() => openedDir is { } d && Directory.Exists(d) ? d : AppPaths.AppDir;

    public void RememberOpened(string path) => openedDir = Path.GetDirectoryName(Path.GetFullPath(path));
}

/// <summary>A dialog the page shows on request: Show() returns when it is closed (null = cancelled).</summary>
public sealed class Modal<TArgs, TResult> where TResult : class
{
    private TaskCompletionSource<TResult?>? done;

    public event Action? Changed;

    public bool IsOpen => done is not null;
    public TArgs? Args { get; private set; }

    public Task<TResult?> Show(TArgs args)
    {
        done?.TrySetResult(null);
        Args = args;
        done = new TaskCompletionSource<TResult?>();
        Changed?.Invoke();
        return done.Task;
    }

    public void Close(TResult? result)
    {
        var d = done;
        done = null;
        Changed?.Invoke();
        d?.TrySetResult(result);
    }
}

/// <summary>Which dataset and (when editing) which calculated field the calculated-field dialog is for.</summary>
public sealed record CalcRequest(string Dataset, string? Name);
