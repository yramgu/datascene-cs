using System.IO;
using System.Text.Json.Nodes;
using DataScene.Core.Export;
using DataScene.Core.Spec;
using DataScene.Core.State;
using Microsoft.JSInterop;

namespace DataScene.App.Services;

/// <summary>
/// Images from the page's plotly.js: PNG and SVG from Plotly.toImage, PDF as that SVG printed by WebView2 on a
/// page the plot's size. Always from the full-size figure, never a compact grid cell.
/// </summary>
public sealed class PlotEngine(INativeHost host)
{
    /// <summary>Set by the page once it runs (the JS runtime belongs to the web view).</summary>
    public IJSRuntime? Js { get; set; }

    private IJSRuntime Runtime => Js ?? throw new InvalidOperationException("the plot engine has not started yet");

    /// <summary>A data URL (base64 PNG, or URL-encoded SVG).</summary>
    public async Task<string> ToImage(string plotId, string format, int width, int height, double scale, JsonObject figure) =>
        await Runtime.InvokeAsync<string>("ds.toImage", plotId, format, width, height, scale, figure.ToJsonString());

    public async Task WriteImage(string format, string path, int width, int height, double scale, string plotId, JsonObject figure)
    {
        var url = await ToImage(plotId, format == "pdf" ? "svg" : format, width, height, format == "png" ? scale : 1, figure);
        if (format != "pdf")
        {
            HtmlExport.WriteDataUrl(url, path);
            return;
        }
        await Runtime.InvokeVoidAsync("ds.preparePrint", url, width, height);
        try
        {
            await host.PrintPageToPdf(path, width, height);
        }
        finally
        {
            await Runtime.InvokeVoidAsync("ds.clearPrint");
        }
    }

    public async Task<byte[]> Png(string plotId, int width, int height, double scale, JsonObject figure)
    {
        var url = await ToImage(plotId, "png", width, height, scale, figure);
        return Convert.FromBase64String(url[(url.IndexOf(',') + 1)..]);
    }
}

/// <summary>What the Export dialog asks for. Scope: "plot" (one file), "all" (one file per plot in a folder), "report".</summary>
public sealed record ExportRequest(string Scope, string Format, string Target, int Width = 1200, int Height = 600,
                                   int Scale = 2, string PlotlyJs = "embed", bool Tables = false, string Title = "");

public sealed record ExportResult(List<string> Written, List<(string Path, string Error)> Failed);

/// <summary>Runs an ExportRequest (Python ui/export_dialog.py Exporter). Plots that can't be drawn are listed, not fatal.</summary>
public sealed class Exporter(ProjectState state, PlotEngine engine, UiState ui)
{
    public static string FileName(PlotSpec spec, string ext) =>
        $"{spec.Id}_{HtmlExport.Slug(spec.Title.Length > 0 ? spec.Title : spec.Id)}.{ext}";

    public async Task<ExportResult> Run(ExportRequest req)
    {
        var session = state.Session!;
        var result = new ExportResult([], []);
        var plots = req.Scope == "plot" ? [state.Spec()!] : state.Project.Plots.ToList();
        static string Title(PlotSpec p) => p.Title.Length > 0 ? p.Title : p.Id;
        if (req.Scope == "report")
        {
            try
            {
                var sections = plots.Select(p => new HtmlExport.Section(Title(p), session.Figure(p.Id), req.Tables ? session.Pivot(p.Id) : null)).ToList();
                await File.WriteAllTextAsync(req.Target, HtmlExport.ReportDocument(req.Title.Length > 0 ? req.Title : "Report", sections, req.PlotlyJs));
                result.Written.Add(req.Target);
            }
            catch (Exception ex)
            {
                result.Failed.Add((req.Target, ex.Message.Split("; ")[0]));
            }
            return result;
        }
        if (req.Scope == "all") Directory.CreateDirectory(req.Target);
        foreach (var p in plots)
        {
            var path = req.Scope == "plot" ? req.Target : Path.Combine(req.Target, FileName(p, req.Format));
            ui.ShowMessage($"Exporting {Path.GetFileName(path)}…");
            try
            {
                var fig = session.Figure(p.Id);  // full-size style, whatever the layout
                if (req.Format == "html") await File.WriteAllTextAsync(path, HtmlExport.HtmlDocument(fig, Title(p), req.PlotlyJs));
                else await engine.WriteImage(req.Format, path, req.Width, req.Height, req.Scale, p.Id, fig);
                result.Written.Add(path);
            }
            catch (Exception ex)
            {
                result.Failed.Add((path, ex.Message.Split("; ")[0]));
            }
        }
        return result;
    }
}
