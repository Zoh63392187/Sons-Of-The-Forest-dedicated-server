using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

public static class CrashKinds
{
    public const string ServerExit = "server-exit";      // server process exited without being asked to
    public const string ServerAssert = "server-assert";  // Steam "Assertion Failed" in the server (console line and/or popup)
    public const string AppException = "app-exception";  // unhandled exception in this app
    public const string ServerSelfTest = "server-selftest"; // the server's startup self-test failed ("#DSE [Self-Tests]", e.g. closed ports)
}

public sealed record CrashReportInfo(string Directory, DateTime Time, string Kind, string Summary)
{
    public string FolderName => Path.GetFileName(Directory);
    public string TimeText => Time.ToString("yyyy-MM-dd HH:mm:ss");
    public string KindText => Kind switch
    {
        CrashKinds.ServerExit => "Server crashed",
        CrashKinds.ServerAssert => "Steam assert",
        CrashKinds.AppException => "Manager error",
        CrashKinds.ServerSelfTest => "Self-test failed",
        _ => Kind,
    };
    public string ReportFile => Path.Combine(Directory, "report.md");
}

/// <summary>
/// Writes crash reports to %APPDATA%\SotfServerManager\crashes\&lt;yyyyMMdd_HHmmss&gt;_&lt;kind&gt;\ and exports them
/// (with recent logs and the redacted server config) as a zip that can be handed to Claude Code.
/// Each report folder has report.md (human/AI readable), report.json (metadata), console.log (recent log lines)
/// and any extra files (Unity crash dumps, Windows event log entries, the Steam assert dialog text).
/// </summary>
public sealed class CrashReportService
{
    const int MaxReports = 50;
    const long MaxLogBytesInExport = 5 * 1024 * 1024;
    const long MaxDumpBytes = 200L * 1024 * 1024;

    readonly LogService _log;
    readonly object _lock = new();

    /// <summary>The app's instance, so App-level exception handlers can write reports.</summary>
    public static CrashReportService? Current { get; private set; }

    public CrashReportService(LogService log)
    {
        _log = log;
        Current = this;
    }

    /// <summary>Raised (on any thread) after a report was written or changed.</summary>
    public event Action? Changed;

    // ------------------------------------------------------------------ listing

    public List<CrashReportInfo> List()
    {
        var result = new List<CrashReportInfo>();
        if (!Directory.Exists(AppPaths.CrashDirectory)) return result;
        foreach (var dir in Directory.EnumerateDirectories(AppPaths.CrashDirectory))
        {
            try
            {
                var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "report.json")));
                result.Add(new CrashReportInfo(dir,
                    meta?["Time"]?.GetValue<DateTime>() ?? Directory.GetCreationTime(dir),
                    meta?["Kind"]?.GetValue<string>() ?? "?",
                    meta?["Summary"]?.GetValue<string>() ?? ""));
            }
            catch
            {
                result.Add(new CrashReportInfo(dir, Directory.GetCreationTime(dir), "?", "(report.json missing or unreadable)"));
            }
        }
        return result.OrderByDescending(r => r.Time).ToList();
    }

    // ------------------------------------------------------------------ writing

    /// <summary>Creates a report folder with report.md, report.json and console.log. Returns the folder. Never throws.</summary>
    public string? Write(string kind, string summary, string details, IDictionary<string, string>? extraTextFiles = null)
    {
        try
        {
            lock (_lock)
            {
                var now = DateTime.Now;
                Directory.CreateDirectory(AppPaths.CrashDirectory);
                var dir = Path.Combine(AppPaths.CrashDirectory, $"{now:yyyyMMdd_HHmmss}_{kind}");
                for (int i = 2; Directory.Exists(dir); i++)
                    dir = Path.Combine(AppPaths.CrashDirectory, $"{now:yyyyMMdd_HHmmss}_{kind}_{i}");
                Directory.CreateDirectory(dir);

                var md = new StringBuilder();
                md.AppendLine($"# Crash report: {kind}");
                md.AppendLine();
                md.AppendLine($"- Time: {now:yyyy-MM-dd HH:mm:ss} (local)");
                md.AppendLine($"- Summary: {summary}");
                md.AppendLine($"- SOTF Server Manager: {AppVersion}");
                md.AppendLine($"- Windows: {Environment.OSVersion.VersionString}, .NET {Environment.Version}");
                md.AppendLine();
                md.AppendLine(details.TrimEnd());
                md.AppendLine();
                md.AppendLine("Recent log lines (manager + server output) are in `console.log` next to this file.");

                File.WriteAllText(Path.Combine(dir, "report.md"), md.ToString(), Encoding.UTF8);
                File.WriteAllText(Path.Combine(dir, "report.json"),
                    JsonSerializer.Serialize(new { Time = now, Kind = kind, Summary = summary }), Encoding.UTF8);
                File.WriteAllLines(Path.Combine(dir, "console.log"), _log.RecentLines(), Encoding.UTF8);
                if (extraTextFiles != null)
                    foreach (var (name, text) in extraTextFiles)
                        File.WriteAllText(Path.Combine(dir, name), text, Encoding.UTF8);

                Prune();
                Changed?.Invoke();
                return dir;
            }
        }
        catch
        {
            return null; // crash reporting must never crash the app
        }
    }

    /// <summary>Adds (or replaces) a text file in an existing report.</summary>
    public void AddFile(string reportDir, string name, string text)
    {
        try
        {
            File.WriteAllText(Path.Combine(reportDir, name), text, Encoding.UTF8);
            Changed?.Invoke();
        }
        catch { }
    }

    /// <summary>Unhandled exception in this app. Safe to call from any thread, also while the app is dying.</summary>
    public static string? WriteAppException(Exception ex, string where, bool fatal)
    {
        var details = $"## Exception ({where}{(fatal ? ", fatal: the app closed" : ", the app kept running")})\n\n```\n{ex}\n```";
        var summary = $"{ex.GetType().Name}: {FirstLine(ex.Message)}";
        if (Current != null) return Current.Write(CrashKinds.AppException, summary, details);

        // Before the services exist: write a minimal report without log lines.
        try
        {
            var dir = Path.Combine(AppPaths.CrashDirectory, $"{DateTime.Now:yyyyMMdd_HHmmss}_{CrashKinds.AppException}");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "report.md"), $"# Crash report: {CrashKinds.AppException}\n\n- Summary: {summary}\n- SOTF Server Manager: {AppVersion}\n\n{details}\n");
            File.WriteAllText(Path.Combine(dir, "report.json"),
                JsonSerializer.Serialize(new { Time = DateTime.Now, Kind = CrashKinds.AppException, Summary = summary }));
            return dir;
        }
        catch { return null; }
    }

    /// <summary>
    /// The server exited without being asked to. Collects the exit code, Unity crash folders and Windows
    /// "Application Error" events created since <paramref name="startedAt"/>. Runs on a background thread.
    /// </summary>
    public Task<string?> CaptureServerCrashAsync(int exitCode, DateTime? startedAt, string worldText, AppSettings s) => Task.Run(() =>
    {
        var since = startedAt ?? DateTime.Now.AddMinutes(-30);
        var details = new StringBuilder();
        details.AppendLine("## Server process");
        details.AppendLine();
        details.AppendLine($"- Exit code: {exitCode} (0x{exitCode:X8}){ExitCodeMeaning(exitCode)}");
        details.AppendLine($"- Started: {(startedAt is { } st ? st.ToString("yyyy-MM-dd HH:mm:ss") : "unknown")}" +
                           (startedAt is { } st2 ? $", uptime {(DateTime.Now - st2):d\\.hh\\:mm\\:ss}" : ""));
        details.AppendLine($"- World: {worldText}");
        details.AppendLine($"- Server exe: {ServerExeVersion(s)}");
        details.AppendLine($"- Arguments: verboseLogging={s.VerboseLogging}, extra='{s.ExtraArguments}'");

        var extra = new Dictionary<string, string>();
        var events = WindowsCrashEvents(since);
        if (events.Length > 0)
        {
            extra["windows-event-log.txt"] = events;
            details.AppendLine("- Windows logged an Application Error for the server: see `windows-event-log.txt`.");
        }

        var dir = Write(CrashKinds.ServerExit, $"Server exited unexpectedly (exit code {exitCode}{ExitCodeMeaning(exitCode)})",
            details.ToString(), extra);
        if (dir != null) CopyUnityCrashFolders(since, Path.Combine(dir, "unity-crash"));
        return dir;
    });

    static string FirstLine(string s) => s.Split('\n')[0].Trim();

    static string AppVersion =>
        typeof(CrashReportService).Assembly.GetName().Version?.ToString(3) ?? "?";

    static string ExitCodeMeaning(int code) => unchecked((uint)code) switch
    {
        0xC0000005 => " = access violation",
        0xC00000FD => " = stack overflow",
        0xC0000409 => " = stack buffer overrun / fail-fast",
        0xC0000374 => " = heap corruption",
        0xC0000017 or 0xC000012D => " = out of memory",
        0xE0434352 => " = unhandled .NET exception",
        0xC000013A => " = Ctrl+C / console closed",
        0x40010004 => " = killed (debugger/terminate)",
        0xFFFFFFFF => " = killed or unknown",
        _ => "",
    };

    static string ServerExeVersion(AppSettings s)
    {
        try
        {
            var fi = new FileInfo(s.ServerExe);
            if (!fi.Exists) return "not found";
            var v = FileVersionInfo.GetVersionInfo(fi.FullName);
            return $"{v.FileVersion ?? "?"}, modified {fi.LastWriteTime:yyyy-MM-dd HH:mm}, {FileOps.FormatSize(fi.Length)}";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Recent "Application Error"/"Windows Error Reporting" events that mention the server (via wevtutil; no NuGet needed).</summary>
    static string WindowsCrashEvents(DateTime since)
    {
        try
        {
            var psi = new ProcessStartInfo("wevtutil.exe",
                "qe Application /q:\"*[System[(Provider[@Name='Application Error'] or Provider[@Name='Windows Error Reporting']) and TimeCreated[timediff(@SystemTime) <= " +
                $"{(long)Math.Max(60_000, (DateTime.Now - since).TotalMilliseconds + 120_000)}]]]\" /f:text /rd:true /c:20")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch { } return ""; }
            var blocks = output.Result.Split("Event[", StringSplitOptions.RemoveEmptyEntries)
                .Where(b => b.Contains(Constants.ServerProcessName, StringComparison.OrdinalIgnoreCase))
                .Select(b => "Event[" + b.TrimEnd());
            return string.Join(Environment.NewLine + Environment.NewLine, blocks);
        }
        catch { return ""; }
    }

    static void CopyUnityCrashFolders(DateTime since, string target)
    {
        try
        {
            if (!Directory.Exists(AppPaths.UnityCrashDirectory)) return;
            foreach (var dir in Directory.EnumerateDirectories(AppPaths.UnityCrashDirectory))
            {
                if (Directory.GetLastWriteTime(dir) < since.AddMinutes(-1)) continue;
                var dest = Path.Combine(target, Path.GetFileName(dir));
                Directory.CreateDirectory(dest);
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    if (new FileInfo(f).Length > MaxDumpBytes) continue;
                    File.Copy(f, Path.Combine(dest, Path.GetFileName(f)), overwrite: true);
                }
            }
        }
        catch { }
    }

    void Prune()
    {
        foreach (var old in List().Skip(MaxReports))
        {
            try { Directory.Delete(old.Directory, recursive: true); } catch { }
        }
    }

    public void Delete(CrashReportInfo report)
    {
        FileOps.MoveToRecycleBin(report.Directory);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ export for Claude Code

    /// <summary>
    /// Zips the given reports plus the manager logs of the last 3 days, the server's own log files, the
    /// server config (password removed) and system info. Personal data is redacted from all text files:
    /// Steam64 IDs, Discord webhook URLs and the Windows user name in paths. Saves and the owner list are never included.
    /// </summary>
    public Task ExportAsync(IReadOnlyList<CrashReportInfo> reports, string zipPath, AppSettings s) => Task.Run(() =>
    {
        var tmp = zipPath + ".tmp";
        if (File.Exists(tmp)) File.Delete(tmp);
        using (var zip = ZipFile.Open(tmp, ZipArchiveMode.Create))
        {
            AddText(zip, "README.md", Readme(reports, s));
            AddText(zip, "system.txt", SystemInfo(s));

            foreach (var r in reports)
                foreach (var f in Directory.EnumerateFiles(r.Directory, "*", SearchOption.AllDirectories))
                    AddFile(zip, $"crashes/{r.FolderName}/{Path.GetRelativePath(r.Directory, f).Replace('\\', '/')}", f);

            if (Directory.Exists(AppPaths.LogDirectory))
                foreach (var f in Directory.EnumerateFiles(AppPaths.LogDirectory, "manager-*.log")
                             .Where(f => File.GetLastWriteTime(f) >= DateTime.Now.Date.AddDays(-3)))
                    AddFile(zip, $"logs/{Path.GetFileName(f)}", f);
            foreach (var f in ServerLogFile.Newest(5))
                AddFile(zip, $"logs/{Path.GetFileName(f)}", f);

            if (File.Exists(s.ConfigFile))
                AddText(zip, "server/dedicatedserver.cfg", RedactedConfig(s.ConfigFile));
            if (Directory.Exists(s.UserDataDirectory))
            {
                var serverLogs = Directory.EnumerateFiles(s.UserDataDirectory, "*.log", SearchOption.TopDirectoryOnly);
                var logsDir = Path.Combine(s.UserDataDirectory, "logs");
                if (Directory.Exists(logsDir))
                    serverLogs = serverLogs.Concat(Directory.EnumerateFiles(logsDir, "*", SearchOption.AllDirectories)
                        .OrderByDescending(File.GetLastWriteTime).Take(10));
                foreach (var f in serverLogs)
                    AddFile(zip, $"server/logs/{Path.GetFileName(f)}", f);
            }
        }
        if (File.Exists(zipPath)) File.Delete(zipPath);
        File.Move(tmp, zipPath);
    });

    static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".log", ".md", ".json", ".cfg", ".xml", "" };

    static void AddFile(ZipArchive zip, string entryName, string path)
    {
        try
        {
            if (TextExtensions.Contains(Path.GetExtension(path)))
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (fs.Length > MaxLogBytesInExport) fs.Seek(-MaxLogBytesInExport, SeekOrigin.End); // keep the end
                using var reader = new StreamReader(fs, Encoding.UTF8);
                var text = reader.ReadToEnd();
                if (fs.Length > MaxLogBytesInExport) text = "[... start of file cut, only the last 5 MB are included ...]\n" + text;
                AddText(zip, entryName, text);
            }
            else
            {
                zip.CreateEntryFromFile(path, entryName, CompressionLevel.Optimal);
            }
        }
        catch (Exception ex)
        {
            AddText(zip, entryName + ".error.txt", $"Could not include {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    static void AddText(ZipArchive zip, string entryName, string text)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var w = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        w.Write(Redact(text));
    }

    static readonly Regex SteamIdRx = new(@"\b7656119\d{10}\b", RegexOptions.Compiled);
    static readonly Regex WebhookRx = new(@"https?://(?:[\w-]+\.)?discord(?:app)?\.com/api/webhooks/\S+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Removes personal data. 76561197960265728 (Steam's "no user" ID) is kept: it is not a person.</summary>
    public static string Redact(string text)
    {
        text = RedactPassword(text);
        text = SteamIdRx.Replace(text, m => m.Value == "76561197960265728" ? m.Value : "[steam64-id]");
        text = WebhookRx.Replace(text, "[discord-webhook]");
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3)
        {
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                       .Replace(profile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        return text;
    }

    // Matches "Password": "<value>" as the server prints it in its startup config dump (empty value is left alone).
    static readonly Regex PasswordRx = new("(\"Password\"\\s*:\\s*)\"(?:[^\"\\\\]|\\\\.)+\"", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static string RedactPassword(string text) =>
        text.Contains("Password", StringComparison.OrdinalIgnoreCase)
            ? PasswordRx.Replace(text, "$1\"[redacted]\"")
            : text;

    static string RedactedConfig(string path)
    {
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path));
            if (node is JsonObject o && o["Password"] is { } pw && !string.IsNullOrEmpty(pw.ToString()))
                o["Password"] = "[redacted, a password is set]";
            return node?.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) ?? "";
        }
        catch (Exception ex)
        {
            return $"(dedicatedserver.cfg could not be parsed, so it is left out: {ex.Message})";
        }
    }

    static string SystemInfo(AppSettings s)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Exported: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"SOTF Server Manager: {AppVersion}");
        sb.AppendLine($"Windows: {Environment.OSVersion.VersionString} ({(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit)");
        sb.AppendLine($".NET: {Environment.Version}");
        sb.AppendLine($"CPU cores: {Environment.ProcessorCount}");
        try
        {
            var gc = GC.GetGCMemoryInfo();
            sb.AppendLine($"Physical memory: {FileOps.FormatSize(gc.TotalAvailableMemoryBytes)}");
        }
        catch { }
        sb.AppendLine($"Server folder: {s.ServerDirectory}");
        sb.AppendLine($"Server exe: {ServerExeVersion(s)}");
        sb.AppendLine($"Server data folder: {s.UserDataDirectory}");
        sb.AppendLine($"Manager settings: verboseLogging={s.VerboseLogging}, extraArguments='{s.ExtraArguments}', " +
                      $"stopTimeout={s.StopTimeoutSeconds}s, restartOnCrash={s.RestartOnCrash}, autoDismissAssertDialogs={s.AutoDismissAssertDialogs}");
        sb.AppendLine($"Unity crash folder: {AppPaths.UnityCrashDirectory} (exists: {Directory.Exists(AppPaths.UnityCrashDirectory)})");
        return sb.ToString();
    }

    static string Readme(IReadOnlyList<CrashReportInfo> reports, AppSettings s)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# SOTF Server Manager crash export");
        sb.AppendLine();
        sb.AppendLine("This zip was made by **SOTF Server Manager** (a .NET WPF app that runs a Sons Of The Forest dedicated server, `SonsOfTheForestDS.exe`) for diagnosis with Claude Code.");
        sb.AppendLine("The app's source is in `src/SotfServerManager/` of the server folder project; see its `CLAUDE.md`.");
        sb.AppendLine();
        sb.AppendLine("**For Claude:** read `system.txt`, then each `crashes/*/report.md` and its `console.log`, then the logs.");
        sb.AppendLine("Find the root cause, say whether it is in the game server, Steam or the manager app, and propose a fix.");
        sb.AppendLine();
        sb.AppendLine("## Contents");
        sb.AppendLine();
        sb.AppendLine("| Path | What |");
        sb.AppendLine("|---|---|");
        sb.AppendLine("| `system.txt` | Versions, OS, folders, manager settings |");
        sb.AppendLine("| `crashes/<time>_<kind>/report.md` | What happened (kinds: `server-exit` = server process died, `server-assert` = Steam \"Assertion Failed\", `server-selftest` = the server's startup self-test failed (e.g. closed ports), `app-exception` = error in the manager) |");
        sb.AppendLine("| `crashes/*/console.log` | The last ~2000 log lines (manager + server output) at the time of the crash |");
        sb.AppendLine("| `crashes/*/unity-crash/` | Unity crash handler output (crash.dmp, error.log), if any |");
        sb.AppendLine("| `crashes/*/windows-event-log.txt` | Windows Application Error events for the server, if any |");
        sb.AppendLine("| `logs/manager-*.log` | Full manager logs (incl. server output) of the last 3 days |");
        sb.AppendLine("| `logs/server-*.log` | Server output only, one file per server run (newest 5) |");
        sb.AppendLine("| `server/dedicatedserver.cfg` | Server config (password removed) |");
        sb.AppendLine("| `server/logs/` | The server's own log files, if `LogFilesEnabled` is on |");
        sb.AppendLine();
        sb.AppendLine("Redacted: Steam64 IDs, Discord webhook URLs, the server password, and the Windows user folder (shown as `%USERPROFILE%`). Saves and the owner list are not included.");
        sb.AppendLine();
        sb.AppendLine($"## Crash reports ({reports.Count})");
        sb.AppendLine();
        if (reports.Count == 0) sb.AppendLine("None. Only logs and config are included.");
        foreach (var r in reports) sb.AppendLine($"- {r.TimeText}: **{r.KindText}**: {r.Summary} (`crashes/{r.FolderName}/`)");
        return sb.ToString();
    }
}
