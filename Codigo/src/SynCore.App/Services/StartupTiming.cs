using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SynCore.App.Services;

internal static class StartupTiming
{
    private static readonly DateTime Started = Process.GetCurrentProcess().StartTime.ToUniversalTime();
    internal static void Mark(string stage)
    {
        var path = Environment.GetEnvironmentVariable("GSH_STARTUP_TIMING_LOG");
        if (string.IsNullOrWhiteSpace(path)) return;
        try { File.AppendAllText(path, $"{Environment.ProcessId}|{stage}|{(DateTime.UtcNow-Started).TotalMilliseconds:F1}|thread={Environment.CurrentManagedThreadId}{Environment.NewLine}"); } catch { }
    }

    internal static void Observe(Window window)
    {
        window.ContentRendered += FirstFrame;
        void FirstFrame(object? sender, EventArgs args)
        {
            window.ContentRendered -= FirstFrame;
            Mark("FirstFrame");
            window.Dispatcher.BeginInvoke(() => Mark("InteractiveDispatcher"), DispatcherPriority.Input);
        }
    }
}
