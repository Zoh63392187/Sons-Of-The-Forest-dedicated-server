using System.Text;

namespace SotfServerManager.Services;

/// <summary>
/// One log file per server run (%APPDATA%\SotfServerManager\logs\server-yyyy-MM-dd_HHmmss.log) with only the
/// server's own output. Every line is written to disk at once (no buffering), and the file is shared for
/// reading, so it can be followed live while the server runs (e.g. Get-Content -Wait, or a log viewer).
/// </summary>
public sealed class ServerLogFile : IDisposable
{
    const int KeepFiles = 30;
    const string Pattern = "server-*.log";

    readonly object _lock = new();
    StreamWriter? _writer;

    public string Path { get; }

    ServerLogFile(string path, StreamWriter writer)
    {
        Path = path;
        _writer = writer;
    }

    public static ServerLogFile Create(DateTime startedAt)
    {
        Directory.CreateDirectory(AppPaths.LogDirectory);
        var path = System.IO.Path.Combine(AppPaths.LogDirectory, $"server-{startedAt:yyyy-MM-dd_HHmmss}.log");
        // WriteThrough: each flushed line goes straight to the disk, not just to the OS cache.
        var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 1, FileOptions.WriteThrough);
        var writer = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
        DeleteOld();
        return new ServerLogFile(path, writer);
    }

    /// <summary>Newest server log file, or null.</summary>
    public static string? Latest()
    {
        if (!Directory.Exists(AppPaths.LogDirectory)) return null;
        return Directory.EnumerateFiles(AppPaths.LogDirectory, Pattern)
            .OrderByDescending(File.GetLastWriteTime).FirstOrDefault();
    }

    /// <summary>The newest <paramref name="count"/> server log files.</summary>
    public static IEnumerable<string> Newest(int count) =>
        Directory.Exists(AppPaths.LogDirectory)
            ? Directory.EnumerateFiles(AppPaths.LogDirectory, Pattern).OrderByDescending(File.GetLastWriteTime).Take(count)
            : [];

    public void WriteLine(string text)
    {
        lock (_lock)
        {
            if (_writer == null) return;
            try { _writer.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}"); }
            catch { /* Logging must never crash the app. */ }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            try { _writer?.Dispose(); } catch { }
            _writer = null;
        }
    }

    static void DeleteOld()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(AppPaths.LogDirectory, Pattern)
                         .OrderByDescending(File.GetLastWriteTime).Skip(KeepFiles))
            {
                try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
