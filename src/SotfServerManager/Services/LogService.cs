using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Text;
using System.Windows.Threading;

namespace SotfServerManager.Services;

public enum LogLevel { Info, Success, Warning, Error }

public sealed record LogEntry(DateTime Time, string Source, LogLevel Level, string Text)
{
    public string Display => $"{Time:HH:mm:ss}  [{Source}]  {Text}";
}

/// <summary>
/// Thread-safe log shared by the server output, SteamCMD and the manager itself.
/// Lines are queued from any thread and flushed to <see cref="Entries"/> on the UI thread in batches.
/// Everything is also appended to a daily file in %APPDATA%\SotfServerManager\logs.
/// </summary>
public sealed class LogService
{
    const int MaxEntries = 5000;

    readonly ConcurrentQueue<LogEntry> _pending = new();
    readonly object _fileLock = new();
    readonly DispatcherTimer _timer;
    StreamWriter? _file;
    DateTime _fileDate;

    public ObservableCollection<LogEntry> Entries { get; } = new();

    /// <summary>Raised on the UI thread after new entries were added.</summary>
    public event Action? Flushed;

    public LogService()
    {
        _timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background,
            (_, _) => Flush(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    public void Info(string source, string text) => Write(source, text, LogLevel.Info);
    public void Success(string source, string text) => Write(source, text, LogLevel.Success);
    public void Warn(string source, string text) => Write(source, text, LogLevel.Warning);
    public void Error(string source, string text) => Write(source, text, LogLevel.Error);

    public void Write(string source, string text, LogLevel? level = null)
    {
        var entry = new LogEntry(DateTime.Now, source, level ?? Classify(text), text);
        _pending.Enqueue(entry);
        WriteToFile(entry);
    }

    public void Clear() => Entries.Clear();

    /// <summary>The last <paramref name="count"/> lines (all sources, file format), for crash reports. Thread-safe.</summary>
    public List<string> RecentLines(int count = RecentCapacity)
    {
        lock (_fileLock) return _recent.Skip(Math.Max(0, _recent.Count - count)).ToList();
    }

    const int RecentCapacity = 2000;
    readonly Queue<string> _recent = new();

    void Flush()
    {
        if (_pending.IsEmpty) return;
        while (_pending.TryDequeue(out var e)) Entries.Add(e);
        while (Entries.Count > MaxEntries) Entries.RemoveAt(0);
        Flushed?.Invoke();
    }

    void WriteToFile(LogEntry e)
    {
        lock (_fileLock)
        {
            _recent.Enqueue($"{e.Time:yyyy-MM-dd HH:mm:ss} [{e.Source}] [{e.Level}] {e.Text}");
            while (_recent.Count > RecentCapacity) _recent.Dequeue();
            try
            {
                if (_file == null || _fileDate != e.Time.Date)
                {
                    _file?.Dispose();
                    Directory.CreateDirectory(AppPaths.LogDirectory);
                    var path = Path.Combine(AppPaths.LogDirectory, $"manager-{e.Time:yyyy-MM-dd}.log");
                    var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                    _file = new StreamWriter(fs, new UTF8Encoding(false)) { AutoFlush = true };
                    _fileDate = e.Time.Date;
                }
                _file.WriteLine($"{e.Time:yyyy-MM-dd HH:mm:ss} [{e.Source}] [{e.Level}] {e.Text}");
            }
            catch
            {
                // Logging must never crash the app.
            }
        }
    }

    static LogLevel Classify(string text)
    {
        if (text.Contains("exception", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("error", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("failed", StringComparison.OrdinalIgnoreCase))
            return LogLevel.Error;
        if (text.Contains("warn", StringComparison.OrdinalIgnoreCase))
            return LogLevel.Warning;
        return LogLevel.Info;
    }
}
