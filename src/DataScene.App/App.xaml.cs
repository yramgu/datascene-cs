using System.IO;
using System.Windows;
using DataScene.App.Services;
using Microsoft.Web.WebView2.Core;

namespace DataScene.App;

/// <summary>Command line: DataScene [PROJECT.dplot] [--plot ID] [--benchmark FILE.json] [--export-test DIR].</summary>
public sealed record StartupArgs(string? Project, string? Plot, string? Benchmark, string? ExportTest)
{
    public bool Automated => Benchmark is not null || ExportTest is not null;

    public static StartupArgs Parse(string[] args)
    {
        string? project = null, plot = null, bench = null, export = null;
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i])
            {
                case "--plot": plot = Next(); break;
                case "--benchmark": bench = Next() is { } b ? Path.GetFullPath(b) : null; break;
                case "--export-test": export = Next() is { } e ? Path.GetFullPath(e) : null; break;
                default: project ??= Path.GetFullPath(args[i]); break;
            }
        }
        return new StartupArgs(project, plot, bench, export);
    }
}

/// <summary>The command line the app started with (kept out of the WPF Application class, for tests).</summary>
public static class AppStartup
{
    public static StartupArgs Args { get; set; } = new(null, null, null, null);
}

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        Timings.Mark("dotnet_ready");
        AppStartup.Args = StartupArgs.Parse(e.Args);
        DispatcherUnhandledException += (_, ev) =>
        {
            ErrorLog.Write("unhandled error", ev.Exception);
            ev.Handled = true;
            if (!AppStartup.Args.Automated) ShowError(ev.Exception);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => ErrorLog.Write("unhandled error (fatal)", ev.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            ErrorLog.Write("background task", ev.Exception);
            ev.SetObserved();
        };
        try
        {
            Timings.Info["webview2"] = CoreWebView2Environment.GetAvailableBrowserVersionString();
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show("DataScene needs the Microsoft Edge WebView2 Runtime, which is not installed on this PC.\n\n"
                            + "Ask IT to install the \"Evergreen WebView2 Runtime\" from Microsoft.",
                            "DataScene", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(3);
            return;
        }
        Timings.Info["dotnet"] = Environment.Version.ToString();
        new MainWindow().Show();
        Timings.Mark("window_shown");
    }

    private static void ShowError(Exception ex) =>
        MessageBox.Show($"Something went wrong: {ex.Message}\n\nThe details are in {ErrorLog.File}. "
                        + "Unsaved changes are autosaved every minute.",
                        "DataScene", MessageBoxButton.OK, MessageBoxImage.Warning);
}
