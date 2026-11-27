using System.Globalization;
using System.IO;
using Microsoft.Extensions.Logging;

namespace DataScene.App.Services;

/// <summary>
/// Errors the app did not expect, appended to %LOCALAPPDATA%\DataScene.NET\error.log (newest last, the file kept
/// under 1 MB), so a user can send it. Also an ILogger for the page's own errors (Blazor component exceptions).
/// </summary>
public static class ErrorLog
{
    private const long MaxBytes = 1_000_000;
    private static readonly object Gate = new();

    public static string File { get; set; } = Path.Combine(AppPaths.DataDir, "error.log");

    public static void Write(string what, Exception? ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File)!);
                if (System.IO.File.Exists(File) && new FileInfo(File).Length > MaxBytes) System.IO.File.Delete(File);
                var stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                System.IO.File.AppendAllText(File, $"[{stamp}] DataScene {AppCommands.Version} · {what}\n{ex}\n\n");
            }
        }
        catch (Exception)
        {
            // logging must never take the app down
        }
    }

    public sealed class Provider : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => new Logger(categoryName);

        public void Dispose()
        {
        }
    }

    private sealed class Logger(string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                                Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Write($"{category}: {formatter(state, exception)}", exception);
        }
    }
}
