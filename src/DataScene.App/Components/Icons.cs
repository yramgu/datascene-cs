namespace DataScene.App.Components;

/// <summary>SVG paths (16×16 viewBox) of the mockup's icons, as the Python app's ui/icons.py.</summary>
public static class Icons
{
    public const string Source = "M3 4c0-1.1 2.2-2 5-2s5 .9 5 2-2.2 2-5 2-5-.9-5-2zM3 4v8c0 1.1 2.2 2 5 2M13 4v4M3 8c0 1.1 2.2 2 5 2M12 10.5v4M10 12.5h4";
    public const string Plus = "M8 3.5v9M3.5 8h9";
    public const string Duplicate = "M5.5 5.5h7v7h-7zM3.5 10.5v-7h7";
    public const string Delete = "M3 4.5h10M6.5 4.5V3h3v1.5M4.5 4.5l.6 8.5h5.8l.6-8.5";
    public const string Save = "M3 3h8l2 2v8H3zM5.5 3v3h5V3M5.5 13V9.5h5V13";
    public const string Undo = "M5.5 3.5 2.5 6.5l3 3M2.5 6.5h7a3.5 3.5 0 0 1 0 7H7";
    public const string Redo = "M10.5 3.5l3 3-3 3M13.5 6.5h-7a3.5 3.5 0 0 0 0 7H9";
    public const string Tabs = "M2 5h12v8.5H2zM2 5V2.5h5V5";
    public const string Grid = "M2.5 2.5h4.5v4.5H2.5zM9 2.5h4.5v4.5H9zM2.5 9h4.5v4.5H2.5zM9 9h4.5v4.5H9z";
    public const string Export = "M8 2.5v7.5M5 7l3 3 3-3M3 12.5h10";
    public const string File = "M4 1.5h5.5l3 3v10h-8.5zM9.5 1.5v3h3";
    public const string Db = "M3 4c0-1.1 2.2-2 5-2s5 .9 5 2-2.2 2-5 2-5-.9-5-2zM3 4v8c0 1.1 2.2 2 5 2s5-.9 5-2V4M3 8c0 1.1 2.2 2 5 2s5-.9 5-2";
    public const string Chevron = "M6 3.5 10.5 8 6 12.5";
    public const string Close = "M4 4l8 8M12 4l-8 8";
    public const string Table = "M2.5 3.5h11v9h-11zM2.5 6.5h11M6.5 6.5v6";
    public const string Plot = "M2 12.5 5.5 8l3 2.5L14 4M1.5 14.5h13";

    public static readonly IReadOnlyDictionary<string, string> Charts = new Dictionary<string, string>
    {
        ["line"] = "M2 12.5 5.5 8l3 2.5L14 4",
        ["bar"] = "M2.5 13.5h11M3.5 13.5v-5h2.5v5M7 13.5V4h2.5v9.5M10.5 13.5v-7H13v7",
        ["scatter"] = "M3.5 11a1 1 0 1 0 2 0a1 1 0 1 0-2 0M6.5 6a1 1 0 1 0 2 0a1 1 0 1 0-2 0M9.5 9.5a1 1 0 1 0 2 0a1 1 0 1 0-2 0M11 3.5a1 1 0 1 0 2 0a1 1 0 1 0-2 0",
        ["box"] = "M4.5 2v3M4.5 11v3M3 2h3M3 14h3M2.5 5h4v6h-4zM2.5 8h4M11.5 3.5V6M11.5 10.5v2M10 3.5h3M10 12.5h3M9.5 6h4v4.5h-4zM9.5 8.5h4",
        ["heatmap"] = "M2.5 2.5h11v11h-11zM2.5 6.17h11M2.5 9.83h11M6.17 2.5v11M9.83 2.5v11",
        ["parcoords"] = "M2.5 2.5v11M8 2.5v11M13.5 2.5v11M2.5 4.5 8 10l5.5-4.5M2.5 11 8 5.5l5.5 6",
        ["contour"] = "M2.8 8a5.5 4.5 0 1 0 11 0a5.5 4.5 0 1 0-11 0M5.6 8.3a3.2 2.5 0 1 0 6.4 0a3.2 2.5 0 1 0-6.4 0"
                      + "M8.1 8.5a1.1 .8 0 1 0 2.2 0a1.1 .8 0 1 0-2.2 0",
    };

    /// <summary>The chart-type button that opens the dialog with every chart type.</summary>
    public const string MoreCharts = "M2.5 8a1 1 0 1 0 2 0a1 1 0 1 0-2 0M7 8a1 1 0 1 0 2 0a1 1 0 1 0-2 0M11.5 8a1 1 0 1 0 2 0a1 1 0 1 0-2 0";
}
