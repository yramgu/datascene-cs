using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace DataScene.App.Services;

/// <summary>Where the app keeps things.</summary>
public static class AppPaths
{
    /// <summary>%LOCALAPPDATA%\DataScene.NET: settings, autosaves, the web view's data. Separate from the Python app.</summary>
    public static string DataDir { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DataScene.NET");

    /// <summary>The app's own folder, where DataScene.exe is.</summary>
    public static string AppDir { get; } = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    public static string DemoDir { get; } = Path.Combine(AppContext.BaseDirectory, "Demo");
    public static string DemoProject => Path.Combine(DemoDir, "demo.dplot");
    public static string Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    public static bool IsDemo(string? path) =>
        path is not null && string.Equals(Path.GetDirectoryName(Path.GetFullPath(path))?.TrimEnd('\\'),
                                          DemoDir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}

/// <summary>What the page needs from the native window (tests use a fake).</summary>
public interface INativeHost
{
    /// <summary>Set by the page: called when the user closes the window (it may ask to save first).</summary>
    Func<Task>? CloseRequested { get; set; }

    string Title { get; set; }
    string? AskOpenFile(string title, string filter, string? startDir = null);
    string? AskSaveFile(string title, string filter, string fileName, string? startDir = null);
    void CloseWindow();
    void Quit(int code = 0);
    Task PrintPageToPdf(string path, int width, int height);
    void SetClipboardText(string text);
    void SetClipboardImage(byte[] png);
    string? AskFolder(string title, string? startDir = null);
    void OpenFolder(string path);
}

/// <summary>The native side the Razor components call: file dialogs, the window title, closing.</summary>
public sealed class NativeHost(MainWindow window) : INativeHost
{
    public const string ProjectFilter = "DataScene projects (*.dplot)|*.dplot";
    public const string DataFilter = "Data files (*.csv;*.tsv;*.txt;*.sqlite;*.sqlite3;*.db)|*.csv;*.tsv;*.txt;*.sqlite;*.sqlite3;*.db"
                                     + "|CSV files (*.csv;*.tsv;*.txt)|*.csv;*.tsv;*.txt|SQLite databases (*.sqlite;*.sqlite3;*.db)|*.sqlite;*.sqlite3;*.db";

    public Func<Task>? CloseRequested { get; set; }

    public string Title
    {
        get => window.Title;
        set => window.Title = value;
    }

    public string? AskOpenFile(string title, string filter, string? startDir = null)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, InitialDirectory = ExistingDir(startDir) };
        return dlg.ShowDialog(window) == true ? dlg.FileName : null;
    }

    public string? AskSaveFile(string title, string filter, string fileName, string? startDir = null)
    {
        var ext = Path.GetExtension(fileName).TrimStart('.');
        var dlg = new SaveFileDialog
        {
            Title = title, Filter = filter, FileName = fileName, DefaultExt = ext, AddExtension = true,
            InitialDirectory = ExistingDir(startDir), OverwritePrompt = true,
        };
        return dlg.ShowDialog(window) == true ? dlg.FileName : null;
    }

    private static string ExistingDir(string? dir) => dir is not null && Directory.Exists(dir) ? dir : AppPaths.Documents;

    public void CloseWindow() => window.CloseConfirmed();

    public void SetClipboardText(string text) => System.Windows.Clipboard.SetText(text);

    public void SetClipboardImage(byte[] png)
    {
        using var stream = new MemoryStream(png);
        var image = new System.Windows.Media.Imaging.BitmapImage();
        image.BeginInit();
        image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        image.EndInit();
        System.Windows.Clipboard.SetImage(image);
    }

    public string? AskFolder(string title, string? startDir = null)
    {
        var dlg = new OpenFolderDialog { Title = title, InitialDirectory = ExistingDir(startDir) };
        return dlg.ShowDialog(window) == true ? dlg.FolderName : null;
    }

    public void OpenFolder(string path) =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { path }, UseShellExecute = false });

    public void Quit(int code = 0) => Application.Current.Shutdown(code);

    /// <summary>
    /// Vector PDF: the page has put the plot's SVG in its print-only element, so printing the app page prints just
    /// the plot, on a page exactly its size (C0 spike).
    /// </summary>
    public async Task PrintPageToPdf(string path, int width, int height)
    {
        var core = window.WebView.WebView.CoreWebView2;
        var settings = core.Environment.CreatePrintSettings();
        settings.PageWidth = width / 96.0;  // CSS px → inches
        settings.PageHeight = height / 96.0;
        settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = 0;
        settings.ShouldPrintBackgrounds = true;
        settings.ShouldPrintHeaderAndFooter = false;
        if (!await core.PrintToPdfAsync(path, settings)) throw new IOException("WebView2 could not print the PDF");
    }
}
