using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DataScene.Core.Pipeline;

namespace DataScene.Core.Export;

/// <summary>
/// Exports that don't need the web view: a standalone interactive HTML plot, a multi-plot HTML report, file names,
/// and decoding what Plotly.toImage returns. Python export.py.
/// </summary>
public static partial class HtmlExport
{
    /// <summary>
    /// plotly.min.js shipped next to the app: Core's Resources copy (CLI, tests, debug builds), or the web page's
    /// own copy in wwwroot (the published app keeps only that one).
    /// </summary>
    public static string PlotlyJsPath { get; set; } =
        new[] { Path.Combine(AppContext.BaseDirectory, "Resources", "plotly.min.js"),
                Path.Combine(AppContext.BaseDirectory, "wwwroot", "plotly.min.js") }
            .FirstOrDefault(File.Exists) ?? Path.Combine(AppContext.BaseDirectory, "Resources", "plotly.min.js");

    private static readonly JsonSerializerOptions FigJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    [GeneratedRegex(@"plotly\.js v(\d+\.\d+\.\d+)")]
    private static partial Regex VersionRegex();

    public static string PlotlyJsVersion()
    {
        using var reader = new StreamReader(PlotlyJsPath);
        var head = new char[300];
        var n = reader.Read(head, 0, head.Length);
        var m = VersionRegex().Match(new string(head, 0, n));
        return m.Success ? m.Groups[1].Value : throw new InvalidOperationException($"cannot read the plotly.js version from {PlotlyJsPath}");
    }

    private static (string Path, string Text)? plotlyJs;

    /// <summary>plotly.min.js, read once per path.</summary>
    private static string PlotlyJsText()
    {
        if (plotlyJs is not { } cached || cached.Path != PlotlyJsPath)
        {
            cached = (PlotlyJsPath, File.ReadAllText(PlotlyJsPath));
            plotlyJs = cached;
        }
        return cached.Text;
    }

    /// <summary>"embed" (works offline, ~4.8 MB) or "cdn" (small file, needs internet access to view).</summary>
    private static string PlotlyScript(string plotlyjs) => plotlyjs switch
    {
        "embed" => "<script>" + PlotlyJsText() + "</script>",
        "cdn" => $"<script src=\"https://cdn.plot.ly/plotly-{PlotlyJsVersion()}.min.js\" charset=\"utf-8\"></script>",
        _ => throw new ArgumentException("plotlyjs must be one of ('embed', 'cdn')"),
    };

    /// <summary>Compact JSON in which "&lt;/" cannot close the &lt;script&gt; element.</summary>
    public static string FigureJson(JsonObject fig) => fig.ToJsonString(FigJson).Replace("</", "<\\/");

    private static string Esc(string s) => WebUtility.HtmlEncode(s).Replace("&#39;", "&#x27;");

    /// <summary>One interactive plot filling the page.</summary>
    public static string HtmlDocument(JsonObject fig, string title, string plotlyjs = "embed") =>
        $$"""
        <!doctype html>
        <html lang="en">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{Esc(title)}}</title>
        {{PlotlyScript(plotlyjs)}}
        <style>html,body{margin:0;height:100%}#plot{width:100%;height:100vh}</style>
        </head>
        <body>
        <div id="plot"></div>
        <script>
        const fig = {{FigureJson(fig)}};
        Plotly.newPlot("plot", fig.data, fig.layout, Object.assign({responsive: true}, fig.config || {}));
        </script>
        </body>
        </html>

        """.Replace("\r\n", "\n");

    public sealed record Section(string Title, JsonObject Figure, PivotTable? Table = null);

    /// <summary>Several plots on one page, each optionally with its pivot table.</summary>
    public static string ReportDocument(string title, IReadOnlyList<Section> sections, string plotlyjs = "embed",
                                        DateTime? now = null)
    {
        var parts = new StringBuilder();
        var scripts = new List<string>();
        for (var i = 0; i < sections.Count; i++)
        {
            var sec = sections[i];
            var table = sec.Table is null ? "" : "<div class=\"tbl\">" + TableHtml(sec.Table) + "</div>";
            parts.Append($"<section><h2>{Esc(sec.Title)}</h2><div class=\"plot\" id=\"plot{i}\"></div>{table}</section>");
            var fig = sec.Figure.DeepClone().AsObject();
            var layout = fig["layout"] as JsonObject ?? new JsonObject();
            layout["title"] = new JsonObject { ["text"] = "" };  // the <h2> is the title
            fig["layout"] = layout;
            scripts.Add($"Plotly.newPlot(\"plot{i}\", ...(f => [f.data, f.layout, Object.assign({{responsive: true}}, f.config || {{}})])({FigureJson(fig)}));");
        }
        var stamp = (now ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        return $$"""
            <!doctype html>
            <html lang="en">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <title>{{Esc(title)}}</title>
            {{PlotlyScript(plotlyjs)}}
            <style>
            body{margin:0 auto;max-width:1100px;padding:24px 16px;font-family:"Segoe UI",system-ui,sans-serif;color:#0b0b0b}
            h1{font-size:22px;margin:0 0 4px} .meta{color:#52514e;font-size:13px;margin-bottom:24px}
            h2{font-size:16px;margin:32px 0 8px} .plot{width:100%;height:460px}
            .tbl{overflow-x:auto;margin-top:8px} table{border-collapse:collapse;font-size:12px}
            th,td{padding:4px 10px;border-bottom:1px solid #e3e2dd;text-align:right;white-space:nowrap}
            th{background:#f6f6f4} tr:last-child td,td:last-child{font-weight:600}
            </style>
            </head>
            <body>
            <h1>{{Esc(title)}}</h1>
            <div class="meta">Generated {{stamp}}</div>
            {{parts}}
            <script>
            {{string.Join("\n", scripts)}}
            </script>
            </body>
            </html>

            """.Replace("\r\n", "\n");
    }

    /// <summary>A pivot table as pandas DataFrame.to_html(float_format="{:.4g}", na_rep="—", border=0) writes it.</summary>
    public static string TableHtml(PivotTable t)
    {
        static string E(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        var sb = new StringBuilder();
        sb.Append("<table class=\"dataframe\">\n  <thead>\n    <tr style=\"text-align: right;\">\n");
        sb.Append($"      <th>{E(t.ColumnsName ?? "")}</th>\n");
        foreach (var c in t.Columns) sb.Append($"      <th>{E(c)}</th>\n");
        sb.Append("    </tr>\n    <tr>\n");
        sb.Append($"      <th>{E(t.IndexName)}</th>\n");
        foreach (var _ in t.Columns) sb.Append("      <th></th>\n");
        sb.Append("    </tr>\n  </thead>\n  <tbody>\n");
        for (var r = 0; r < t.Index.Count; r++)
        {
            sb.Append($"    <tr>\n      <th>{E(t.Index[r])}</th>\n");
            for (var c = 0; c < t.Columns.Count; c++) sb.Append($"      <td>{PivotFormat.Cell(t, r, c, "—")}</td>\n");
            sb.Append("    </tr>\n");
        }
        sb.Append("  </tbody>\n</table>");
        return sb.ToString();
    }

    /// <summary>Python f"{v:.{precision}g}".</summary>
    public static string FormatG(double v, int precision)
    {
        if (double.IsNaN(v)) return "nan";
        if (double.IsInfinity(v)) return v > 0 ? "inf" : "-inf";
        if (v == 0) return double.IsNegative(v) ? "-0" : "0";
        var e = v.ToString("E" + (precision - 1), CultureInfo.InvariantCulture);  // d.dddE+xxx, correctly rounded
        var exp = int.Parse(e[(e.IndexOf('E') + 1)..], CultureInfo.InvariantCulture);
        if (exp < -4 || exp >= precision)
        {
            var mant = e[..e.IndexOf('E')];
            if (mant.Contains('.')) mant = mant.TrimEnd('0').TrimEnd('.');
            return $"{mant}e{(exp < 0 ? "-" : "+")}{Math.Abs(exp):00}";
        }
        var s = v.ToString("F" + Math.Max(0, precision - 1 - exp), CultureInfo.InvariantCulture);
        return s.Contains('.') ? s.TrimEnd('0').TrimEnd('.') : s;
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    /// <summary>A file-name-safe version of a title: lower case, runs of other characters → "_".</summary>
    public static string Slug(string text)
    {
        var s = NonSlug().Replace(text.ToLowerInvariant(), "_").Trim('_');
        return s.Length > 0 ? s : "plot";
    }

    /// <summary>Write the result of Plotly.toImage: base64 PNG/JPEG, or URL-encoded SVG.</summary>
    public static void WriteDataUrl(string dataUrl, string path)
    {
        var comma = dataUrl.IndexOf(',');
        var header = comma >= 0 ? dataUrl[..comma] : dataUrl;
        if (!header.StartsWith("data:", StringComparison.Ordinal)) throw new ArgumentException("not a data URL");
        var payload = dataUrl[(comma + 1)..];
        if (header.EndsWith(";base64", StringComparison.Ordinal)) File.WriteAllBytes(path, Convert.FromBase64String(payload));
        else File.WriteAllText(path, Uri.UnescapeDataString(payload));
    }
}
