using System.Globalization;
using DataScene.Core;
using DataScene.Core.Calc;
using DataScene.Core.Export;
using DataScene.Core.Pipeline;
using DataScene.Core.Projects;
using DataScene.Core.Sources;
using DataScene.Core.Spec;

namespace DataScene.Cli;

/// <summary>
/// Command line: inspect projects, export plots, build reports, print pivot tables. Same commands, options and
/// output as the Python app's `python -m datascene.cli`.
/// </summary>
public static class CliApp
{
    public const string Usage = """
        usage: datascene-cli {info,export,report,pivot} ...

        Command line: inspect projects, export plots, build reports, print pivot tables.

          datascene-cli info    PROJECT
          datascene-cli export  PROJECT [--plot ID ...] [--format html|html-cdn] [--out DIR]
          datascene-cli report  PROJECT -o REPORT.html [--cdn] [--tables] [--plot ID ...] [--title TITLE]
          datascene-cli pivot   PROJECT --plot ID [-o TABLE.csv]

        commands:
          info      list datasets, fields and plots
          export    export plots, one file per plot (html embeds plotly.js and works offline; html-cdn loads it
                    from the internet). PNG, SVG and PDF: export them from the DataScene app.
          report    all plots on one HTML page (--cdn: load plotly.js from the CDN; --tables: add each plot's
                    pivot table under it)
          pivot     print or save (-o, CSV) a plot's pivot table
        """;

    private static readonly string[] Formats = ["html", "html-cdn", "png", "svg", "pdf"];

    /// <summary>
    /// Run a command; returns the exit code (0 ok, 1 unknown plot, 2 error). <paramref name="now"/> fixes the
    /// report's "Generated" time (tests).
    /// </summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr, DateTime? now = null)
    {
        Options o;
        try
        {
            o = Options.Parse(args);
            o.Now = now;
        }
        catch (UsageException ex)
        {
            if (ex.Message.Length == 0)
            {
                stdout.WriteLine(Usage.Replace("\r\n", "\n"));
                return 0;
            }
            stderr.WriteLine("usage: datascene-cli {info,export,report,pivot} ... (see datascene-cli --help)");
            stderr.WriteLine($"datascene-cli: error: {ex.Message}");
            return 2;
        }

        try
        {
            if (!File.Exists(o.Project))
                throw new FileNotFoundException($"[Errno 2] No such file or directory: {Py.Repr(o.Project)}");
            var session = Session.Open(o.Project);
            return o.Command switch
            {
                "info" => Info(session, stdout),
                "export" => Export(session, o, stdout),
                "report" => Report(session, o, stdout),
                _ => Pivot(session, o, stdout),
            };
        }
        catch (UnknownPlotException ex)
        {
            stderr.WriteLine($"no plot with id {Py.Repr(ex.Message)}; see `info`");
            return 1;
        }
        catch (Exception ex) when (ex is SpecError or FileNotFoundException or SourceError or PlotError or CalcError
                                       or FormatNotSupportedException)
        {
            stderr.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    private sealed class UnknownPlotException(string id) : Exception(id);

    private sealed class FormatNotSupportedException(string message) : Exception(message);

    private static List<PlotSpec> Plots(Session s, List<string> ids)
    {
        if (ids.Count == 0) return [.. s.Project.Plots];
        return ids.Select(id => s.Project.Plots.FirstOrDefault(p => p.Id == id) ?? throw new UnknownPlotException(id)).ToList();
    }

    private static int Info(Session s, TextWriter w)
    {
        var p = s.Project;
        w.Write($"Project {s.Path}  (layout {p.Layout}, linked {(p.Linked ? "True" : "False")})\n");
        foreach (var r in p.Datasets)
        {
            var ds = s.Dataset(r.Id);
            var src = r.Kind == "sqlite" ? r.Table ?? "SQL query" : "";
            w.Write($"\nDataset {r.Id}: {r.Name}  [{r.Kind} {r.Path} {src}]  {ds.RowCount.ToString("N0", CultureInfo.InvariantCulture)} rows\n");
            foreach (var f in ds.Schema.Values)
                w.Write($"  {f.Name,-16} {f.Dtype,-9} {f.Role,-10} {f.NDistinct} distinct\n");
            foreach (var f in p.DatasetFilters.GetValueOrDefault(r.Id) ?? [])
                w.Write($"  filter (all plots): {Py.Repr(f.ToJson())}\n");
        }
        w.Write("\nPlots:\n");
        foreach (var x in p.Plots)
        {
            w.Write($"  {x.Id,-4} {x.Chart,-8} {Py.Repr(x.Title)}  x={None(x.X)} y={None(x.Y)} agg={x.Agg} "
                    + $"color={None(x.Color)} facet={None(x.Facet)}"
                    + (x.Chart == "parcoords" ? $" axes={string.Join(",", x.Axes.Select(a => x.AggregateAxes.Contains(a) ? $"{x.Agg}({a})" : a))}" : "") + "\n");
        }
        return 0;
    }

    private static string None(string? s) => s ?? "None";

    /// <summary>A path joined as Python's pathlib shows it on Windows.</summary>
    private static string Join(string dir, string name) => Path.Combine(dir, name).Replace('/', '\\');

    private static int Export(Session s, Options o, TextWriter w)
    {
        if (!o.Format.StartsWith("html", StringComparison.Ordinal))
        {
            throw new FormatNotSupportedException(
                $"{o.Format} export needs the plot engine: export it from the DataScene app, or use --format html");
        }
        var plots = Plots(s, o.Plots);
        var figs = plots.ToDictionary(p => p.Id, p => s.Figure(p.Id));
        Directory.CreateDirectory(o.Out);
        foreach (var p in plots)
        {
            var path = Join(o.Out, $"{p.Id}_{HtmlExport.Slug(p.Title.Length > 0 ? p.Title : p.Id)}.html");
            var html = HtmlExport.HtmlDocument(figs[p.Id], p.Title.Length > 0 ? p.Title : p.Id, o.Format == "html-cdn" ? "cdn" : "embed");
            File.WriteAllText(path, html);
            w.Write($"wrote {path}\n");
        }
        return 0;
    }

    private static int Report(Session s, Options o, TextWriter w)
    {
        var sections = Plots(s, o.Plots).Select(p => new HtmlExport.Section(
            p.Title.Length > 0 ? p.Title : p.Id, s.Figure(p.Id), o.Tables ? s.Pivot(p.Id) : null)).ToList();
        var title = !string.IsNullOrEmpty(o.Title) ? o.Title : s.Path is null ? "Report" : Path.GetFileNameWithoutExtension(s.Path);
        File.WriteAllText(o.Output!, HtmlExport.ReportDocument(title, sections, o.Cdn ? "cdn" : "embed", o.Now));
        w.Write($"wrote {o.Output}\n");
        return 0;
    }

    private static int Pivot(Session s, Options o, TextWriter w)
    {
        var t = s.Pivot(Plots(s, [o.Plots[0]])[0].Id);
        if (o.Output is not null)
        {
            PivotFormat.WriteCsv(t, o.Output);
            w.Write($"wrote {o.Output}\n");
        }
        else
        {
            w.Write(PivotFormat.Text(t) + "\n");
        }
        return 0;
    }

    internal sealed class UsageException(string message) : Exception(message);

    internal sealed class Options
    {
        public string Command { get; private set; } = "";
        public string Project { get; private set; } = "";
        public List<string> Plots { get; } = [];
        public string Format { get; private set; } = "html";
        public string Out { get; private set; } = "exports";
        public string? Output { get; private set; }
        public string? Title { get; private set; }
        public bool Cdn { get; private set; }
        public bool Tables { get; private set; }

        /// <summary>For tests: a fixed time for the report's "Generated" line.</summary>
        public DateTime? Now { get; set; }

        public static Options Parse(string[] args)
        {
            if (args.Length == 0) throw new UsageException("the following arguments are required: command");
            if (args[0] is "-h" or "--help") throw new UsageException("");
            var o = new Options { Command = args[0] };
            if (o.Command is not ("info" or "export" or "report" or "pivot"))
                throw new UsageException($"argument command: invalid choice: {Py.Repr(o.Command)} (choose from 'info', 'export', 'report', 'pivot')");

            // Which options each command takes (as the Python argparse sub-parsers).
            var takes = o.Command switch
            {
                "info" => Array.Empty<string>(),
                "export" => ["--plot", "--format", "--out", "--width", "--height", "--scale"],
                "report" => ["-o", "--output", "--plot", "--title", "--cdn", "--tables"],
                _ => ["--plot", "-o", "--output"],
            };
            var unrecognized = new List<string>();
            for (var i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (a is "-h" or "--help") throw new UsageException("");
                string? inline = null;
                if (a.StartsWith("--", StringComparison.Ordinal) && a.Contains('='))
                {
                    inline = a[(a.IndexOf('=') + 1)..];
                    a = a[..a.IndexOf('=')];
                }
                if (!a.StartsWith('-') || a == "-")
                {
                    if (o.Project.Length == 0) o.Project = a;
                    else unrecognized.Add(a);
                    continue;
                }
                if (!takes.Contains(a))
                {
                    unrecognized.Add(args[i]);
                    continue;
                }
                if (a is "--cdn" or "--tables")
                {
                    if (a == "--cdn") o.Cdn = true;
                    else o.Tables = true;
                    continue;
                }
                var value = inline ?? (i + 1 < args.Length ? args[++i] : throw new UsageException($"argument {a}: expected one argument"));
                switch (a)
                {
                    case "--plot": o.Plots.Add(value); break;
                    case "--format":
                        if (!Formats.Contains(value))
                            throw new UsageException($"argument --format: invalid choice: {Py.Repr(value)} (choose from {string.Join(", ", Formats.Select(Py.Repr))})");
                        o.Format = value;
                        break;
                    case "--out": o.Out = value; break;
                    case "-o" or "--output": o.Output = value; break;
                    case "--title": o.Title = value; break;
                    case "--width" or "--height":
                        if (!int.TryParse(value, CultureInfo.InvariantCulture, out _))
                            throw new UsageException($"argument {a}: invalid int value: {Py.Repr(value)}");
                        break;
                    case "--scale":
                        if (!double.TryParse(value, CultureInfo.InvariantCulture, out _))
                            throw new UsageException($"argument {a}: invalid float value: {Py.Repr(value)}");
                        break;
                }
            }
            var missing = new List<string>();
            if (o.Project.Length == 0) missing.Add("project");
            if (o.Command == "report" && o.Output is null) missing.Add("-o/--output");
            if (o.Command == "pivot" && o.Plots.Count == 0) missing.Add("--plot");
            if (missing.Count > 0) throw new UsageException($"the following arguments are required: {string.Join(", ", missing)}");
            if (unrecognized.Count > 0) throw new UsageException($"unrecognized arguments: {string.Join(" ", unrecognized)}");
            return o;
        }
    }
}
