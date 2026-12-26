using System.Windows;
using System.Windows.Threading;
using SotfServerManager.Services;

namespace SotfServerManager;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnFatalException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        base.OnStartup(e);
    }

    /// <summary>True while Windows is logging off or shutting down: the window then really closes instead of hiding to the tray.</summary>
    public static bool IsSessionEnding { get; private set; }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        IsSessionEnding = true;
        base.OnSessionEnding(e);
    }

    static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var report = CrashReportService.WriteAppException(e.Exception, "UI thread", fatal: false);
        MessageBox.Show($"Unexpected error:\n\n{e.Exception.Message}" +
                        (report != null ? "\n\nA crash report was saved (Crashes tab → Export for Claude Code)." : ""),
            "SOTF Server Manager", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    /// <summary>Exception on a background thread: the process is going down, so only write the report.</summary>
    static void OnFatalException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            CrashReportService.WriteAppException(ex, "background thread", fatal: e.IsTerminating);
    }

    static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        CrashReportService.WriteAppException(e.Exception, "unobserved task", fatal: false);
        e.SetObserved();
    }
}
