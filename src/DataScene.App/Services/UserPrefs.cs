using System.IO;
using System.Text.Json.Nodes;
using DataScene.Core.Spec;
using DataScene.Core.State;

namespace DataScene.App.Services;

/// <summary>Recent projects and style templates, kept in the settings file (Python ui/settings.py, ui/templates.py).</summary>
public sealed class UserPrefs(Settings settings)
{
    public const int MaxRecent = 8;

    // ---- recent files ----

    public List<string> RecentFiles() =>
        settings.Get("recent") is JsonArray a ? a.Select(x => x?.GetValue<string>()).OfType<string>().ToList() : [];

    public void AddRecent(string path)
    {
        var full = Path.GetFullPath(path);
        var items = RecentFiles().Where(p => !string.Equals(p, full, StringComparison.OrdinalIgnoreCase)).Prepend(full).Take(MaxRecent);
        settings.Put("recent", new JsonArray(items.Select(p => (JsonNode?)p).ToArray()));
    }

    public void RemoveRecent(string path) =>
        settings.Put("recent", new JsonArray(RecentFiles().Where(p => !string.Equals(p, path, StringComparison.OrdinalIgnoreCase))
                                                         .Select(p => (JsonNode?)p).ToArray()));

    public void ClearRecent() => settings.Put("recent", new JsonArray());

    // ---- style templates: the built-in ones plus the user's own (available in every project) ----

    public Dictionary<string, JsonObject> UserTemplates()
    {
        var result = new Dictionary<string, JsonObject>();
        if (settings.Get("style_templates") is not JsonObject stored) return result;
        foreach (var (name, tpl) in stored)
        {
            try
            {
                if (tpl is JsonObject o) result[name] = StyleTemplates.Validated(o);
            }
            catch (SpecError)
            {
                // a damaged entry is skipped, not fatal
            }
        }
        return result;
    }

    public Dictionary<string, JsonObject> AllTemplates()
    {
        var all = StyleTemplates.Builtin.ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var (k, v) in UserTemplates()) all[k] = v;
        return all;
    }

    public void SaveTemplate(string name, Style style)
    {
        if (StyleTemplates.IsBuiltin(name)) throw new InvalidOperationException($"“{name}” is a built-in template: choose another name");
        var user = UserTemplates();
        user[name] = style.Template();
        Store(user);
    }

    public void DeleteTemplate(string name)
    {
        var user = UserTemplates();
        user.Remove(name);
        Store(user);
        if (DefaultTemplate() == name) SetDefaultTemplate(StyleTemplates.Default);
    }

    private void Store(Dictionary<string, JsonObject> user) =>
        settings.Put("style_templates", new JsonObject(user.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value.DeepClone()))));

    public string DefaultTemplate() =>
        settings.GetString("default_style_template") is { } n && AllTemplates().ContainsKey(n) ? n : StyleTemplates.Default;

    public void SetDefaultTemplate(string name) => settings.Put("default_style_template", name);

    /// <summary>The style of a new plot.</summary>
    public Style DefaultStyle() => StyleTemplates.Apply(new Style(), AllTemplates()[DefaultTemplate()]);

    public string? Matching(Style style) => StyleTemplates.Matching(style, AllTemplates());

    // ---- export options ----

    public int GetInt(string key, int fallback) =>
        settings.Get(key) is JsonValue v && v.TryGetValue<int>(out var i) ? i : fallback;

    public bool GetBool(string key, bool fallback) =>
        settings.Get(key) is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    public string GetString(string key, string fallback) => settings.GetString(key) ?? fallback;

    public void Put(string key, JsonNode? value) => settings.Put(key, value);
}
