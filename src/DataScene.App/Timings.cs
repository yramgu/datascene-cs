using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace DataScene.App;

/// <summary>Startup marks in seconds since process creation, like the Python app's --benchmark.</summary>
public static class Timings
{
    private static readonly DateTime ProcessStart = Process.GetCurrentProcess().StartTime.ToUniversalTime();

    public static Dictionary<string, double> Marks { get; } = new();
    public static Dictionary<string, string> Info { get; } = new();

    public static double Mark(string name)
    {
        if (!Marks.ContainsKey(name)) Marks[name] = Math.Round((DateTime.UtcNow - ProcessStart).TotalSeconds, 4);
        return Marks[name];
    }

    public static string Summary() => string.Join(" · ", Marks.Select(kv => $"{kv.Key} {kv.Value:0.00}s"));

    public static void Write(string path) =>
        File.WriteAllText(path, JsonSerializer.Serialize(new { marks = Marks, info = Info },
                                                         new JsonSerializerOptions { WriteIndented = true }));
}
