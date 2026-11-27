using System.ComponentModel;
using System.IO;
using System.Windows;
using DataScene.App.Components;
using DataScene.App.Services;
using DataScene.Core.State;
using Microsoft.AspNetCore.Components.WebView;
using Microsoft.AspNetCore.Components.WebView.Wpf;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DataScene.App;

public partial class MainWindow : Window
{
    private readonly IServiceProvider services;
    private bool closeConfirmed;

    public MainWindow()
    {
        Host = new NativeHost(this);
        var sc = new ServiceCollection();
        sc.AddWpfBlazorWebView();
        sc.AddLogging(b => b.AddProvider(new ErrorLog.Provider()));
#if DEBUG
        sc.AddBlazorWebViewDeveloperTools();
#endif
        sc.AddSingleton<INativeHost>(Host);
        sc.AddSingleton<ProjectState>();
        sc.AddSingleton<Dialogs>();
        sc.AddSingleton<UiState>();
        sc.AddSingleton<AppCommands>();
        sc.AddSingleton<DragService>();
        sc.AddSingleton(new Settings());
        sc.AddSingleton<UserPrefs>();
        sc.AddSingleton(new Autosave());
        sc.AddSingleton<PlotEngine>();
        sc.AddSingleton<Exporter>();
        sc.AddSingleton<Modal<string, ExportRequest>>();
        sc.AddSingleton<Modal<object?, DataScene.Core.Spec.DatasetRef>>();
        sc.AddSingleton<Modal<CalcRequest, DataScene.Core.Spec.CalcField>>();
        services = sc.BuildServiceProvider();
        InitializeComponent();
    }

    public NativeHost Host { get; }

    public BlazorWebView WebView { get; private set; } = null!;

    /// <summary>
    /// The web view is created after the first paint: building it (WebView2 composition control) takes about
    /// 0.45 s, and doing that before Show() would delay the window instead of only the plot (C0 spike).
    /// </summary>
    private void OnContentRendered(object? sender, EventArgs e)
    {
        Timings.Mark("window_painted");
        WebView = new BlazorWebView { HostPage = @"wwwroot\index.html", Services = services };
        WebView.BlazorWebViewInitializing += OnWebViewInitializing;
        WebView.BlazorWebViewInitialized += OnWebViewInitialized;
        WebView.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Main) });
        Root.Children.Add(WebView);
    }

    private static void OnWebViewInitializing(object? sender, BlazorWebViewInitializingEventArgs e)
    {
        // Not next to the exe (the default): the app folder may be read-only.
        e.UserDataFolder = Path.Combine(AppPaths.DataDir, "WebView2");
    }

    private void OnWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
        Timings.Mark("webview_ready");
        var s = e.WebView.CoreWebView2.Settings;
        s.AreBrowserAcceleratorKeysEnabled = false;  // F5, Ctrl+P, Ctrl+F… are the app's, not the browser's
        s.IsZoomControlEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsPinchZoomEnabled = false;
#if !DEBUG
        s.AreDevToolsEnabled = false;
#endif
    }

    /// <summary>Closing with unsaved changes asks the page first (Save / Discard / Cancel).</summary>
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closeConfirmed || AppStartup.Args.Automated || Host.CloseRequested is null) return;
        e.Cancel = true;
        _ = Host.CloseRequested.Invoke();
    }

    /// <summary>Close without asking again (the page has dealt with unsaved changes).</summary>
    public void CloseConfirmed()
    {
        closeConfirmed = true;
        Close();
    }
}
