using DataScene.Core.Data;
using DataScene.Core.Spec;

namespace DataScene.Core.Sources;

/// <summary>Load a dataset from its <see cref="DatasetRef"/> (Python sources.load).</summary>
public static class Loader
{
    /// <summary>The dataset's file, relative paths taken from the project folder.</summary>
    public static string ResolvePath(DatasetRef r, string? baseDir)
    {
        var p = r.Path.Replace('/', Path.DirectorySeparatorChar);
        if (!Path.IsPathRooted(p) && baseDir is not null) p = Path.Combine(baseDir, p);
        return Path.GetFullPath(p);
    }

    public static Table Load(DatasetRef r, string? baseDir = null)
    {
        var path = ResolvePath(r, baseDir);
        return r.Kind == "csv" ? CsvSource.Read(path, r.Csv) : SqliteSource.Read(path, r.Table, r.Sql);
    }
}
