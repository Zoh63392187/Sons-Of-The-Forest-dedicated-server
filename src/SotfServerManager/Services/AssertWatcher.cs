using System.Diagnostics;
using System.Text;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

/// <summary>
/// Watches for Steam client assertions in the server: "Assertion Failed" lines in its output and the modal
/// "Assert Dialog" popup (Abort / Retry / Ignore) that steamclient64.dll shows. The popup blocks the server
/// thread that hit it until someone clicks, so it is answered with "Ignore" (continue and show no more asserts)
/// when <see cref="AppSettings.AutoDismissAssertDialogs"/> is on. Each server run gets at most one crash report;
/// later lines and dialogs are added to it.
/// The known harmless assertion of the startup port test (see <see cref="IsKnownHarmless"/>) gets no report,
/// unless the server is still running but has not loaded within <see cref="LoadTimeout"/>. A failed self-test
/// or an unexpected exit writes its own report, with the assertion lines in its console.log.
/// </summary>
public sealed class AssertWatcher
{
    const string DialogTitle = "Assert Dialog";
    const int IdIgnore = 5; // standard Win32 message box button ID

    readonly LogService _log;
    readonly CrashReportService _crashes;
    readonly ServerProcessService _server;
    readonly Func<bool> _selfTestFailed;
    readonly object _lock = new();
    readonly HashSet<IntPtr> _seenDialogs = new();
    readonly List<string> _lines = new();
    readonly List<string> _dialogs = new();
    DateTime? _run;
    string? _reportDir;
    bool _reportPending;
    bool _holding;
    bool _loaded;
    bool _loadTimedOut;
    string? _stage;

    /// <summary>How long the server may take to load after a harmless startup assertion before a report is written anyway.</summary>
    public TimeSpan LoadTimeout { get; init; } = TimeSpan.FromMinutes(10);

    public AssertWatcher(LogService log, CrashReportService crashes, ServerProcessService server, Func<bool> selfTestFailed)
    {
        _selfTestFailed = selfTestFailed;
        _log = log;
        _crashes = crashes;
        _server = server;
    }

    /// <summary>Raised (any thread) once per server run when an assertion report is written. Argument: summary.</summary>
    public event Action<string>? Detected;

    void ResetIfNewRun()
    {
        if (_run == _server.LastStartedAt) return;
        _run = _server.LastStartedAt;
        _lines.Clear();
        _dialogs.Clear();
        _reportDir = null;
        _reportPending = false;
        _holding = false;
        _loaded = false;
        _loadTimedOut = false;
        _stage = null;
    }

    /// <summary>
    /// The assertion pair Steam prints on every start while the server cleans up the web request of its
    /// "Testing public accessibility..." self-test. Startup continues normally after it.
    /// </summary>
    static bool IsKnownHarmless(string text) =>
        text.Contains("IClientHTTP::ReleaseHTTPRequest returned failure code 12", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Attempt to call interface with invalid hSteamUser", StringComparison.OrdinalIgnoreCase);

    /// <summary>Called when the server has loaded its world (background thread).</summary>
    public void OnServerLoaded()
    {
        lock (_lock)
        {
            ResetIfNewRun();
            _loaded = true;
        }
    }

    /// <summary>Reports an assertion, or only waits for the server to load if it is the known harmless one.</summary>
    void Handle(bool harmless)
    {
        DateTime? run;
        lock (_lock)
        {
            // The last server "#DSL" status line before the assertion shows which startup step it happened in.
            if (_stage == null)
            {
                var recent = _log.RecentLines(400);
                _stage = recent.LastOrDefault(l => l.Contains("#DSL"))?.Trim() ?? "(none)";
            }
            harmless = harmless && !_loaded && _reportDir == null;
            if (harmless && _holding) return;
            if (harmless) _holding = true;
            run = _run;
        }
        if (!harmless) { ScheduleReport(); return; }

        _log.Info("Manager", "Known harmless Steam assertion during the startup port test. No crash report is saved unless the server then fails to load.");
        _ = Task.Run(async () =>
        {
            await Task.Delay(LoadTimeout);
            if (_server.LastStartedAt != run || _server.State != ServerState.Running || _selfTestFailed()) return;
            lock (_lock)
            {
                if (_run != run || _loaded || _reportDir != null) return;
                _loadTimedOut = true;
            }
            ScheduleReport();
        });
    }

    /// <summary>Called for each server output line containing "Assertion Failed" (background thread).</summary>
    public void OnAssertionLogged(string line)
    {
        lock (_lock)
        {
            ResetIfNewRun();
            if (_lines.Count < 100) _lines.Add(line.Trim());
        }
        Handle(IsKnownHarmless(line));
    }

    /// <summary>Looks for the server's assert popup. Call about once a second while the server process exists (UI thread).</summary>
    public void CheckForDialogs(AppSettings s)
    {
        List<NativeMethods.DialogInfo> dialogs;
        try { dialogs = NativeMethods.FindDialogs(DialogTitle); }
        catch { return; }

        foreach (var d in dialogs)
        {
            if (!IsServerProcess(d.ProcessId, s)) continue;

            bool first;
            bool harmless = IsKnownHarmless(d.Text);
            lock (_lock)
            {
                ResetIfNewRun();
                first = _seenDialogs.Add(d.Handle);
                if (first) _dialogs.Add($"[{DateTime.Now:HH:mm:ss}] PID {d.ProcessId}\n{d.Text}");
            }
            if (first)
            {
                _log.Write("Manager", $"The server shows a Steam \"Assert Dialog\": {d.Text.Replace(Environment.NewLine, " ")}",
                    harmless ? LogLevel.Warning : LogLevel.Error);
                // A popup that stays open freezes the server, so then even the known assertion needs a report.
                if (!s.AutoDismissAssertDialogs) harmless = false;
                Handle(harmless);
            }

            if (s.AutoDismissAssertDialogs)
            {
                // By control ID: the button text is in the Windows language (e.g. Danish "Ignorer").
                var ignore = d.Buttons.FirstOrDefault(b => b.ControlId == IdIgnore)
                             ?? d.Buttons.FirstOrDefault(b => b.Text.Equals("Ignore", StringComparison.OrdinalIgnoreCase));
                if (ignore != null && NativeMethods.ClickDialogButton(d.Handle, ignore))
                {
                    if (first) _log.Warn("Manager", "Pressed \"Ignore\" on the Assert Dialog so the server can continue (setting: auto-dismiss Steam assert popups).");
                }
                else if (first)
                {
                    _log.Warn("Manager", "Could not press \"Ignore\" on the Assert Dialog; click it yourself or the server stays frozen.");
                    Handle(harmless: false);
                }
            }
            else if (first)
            {
                _log.Warn("Manager", "The Assert Dialog is left open (auto-dismiss is off in Settings). The server may be frozen until it is clicked.");
            }
        }

        // Forget closed dialogs so the set does not grow.
        lock (_lock) _seenDialogs.IntersectWith(dialogs.Select(d => d.Handle));
    }

    bool IsServerProcess(int pid, AppSettings s)
    {
        if (pid == _server.ProcessId) return true;
        try
        {
            using var p = Process.GetProcessById(pid);
            var file = p.MainModule?.FileName;
            return file != null && Path.GetDirectoryName(file) is { } dir &&
                   Path.TrimEndingDirectorySeparator(dir).Equals(Path.TrimEndingDirectorySeparator(s.ServerDirectory), StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    /// <summary>Writes the report a few seconds after the first assertion (so the following lines are in it) and updates it afterwards.</summary>
    void ScheduleReport()
    {
        lock (_lock)
        {
            if (_reportPending) return;
            _reportPending = true;
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(3000);
            string? created = null;
            string summary;
            lock (_lock)
            {
                _reportPending = false;
                summary = Summary();
                if (_reportDir == null)
                {
                    _reportDir = _crashes.Write(CrashKinds.ServerAssert, summary, Details(), Files());
                    created = _reportDir;
                }
                else
                {
                    foreach (var (name, text) in Files()) _crashes.AddFile(_reportDir, name, text);
                    _crashes.AddFile(_reportDir, "console.log", string.Join(Environment.NewLine, _log.RecentLines()));
                }
            }
            if (created != null)
            {
                _log.Warn("Manager", "Steam assertion in the server; a crash report was saved (Crashes tab).");
                Detected?.Invoke(summary);
            }
        });
    }

    string Summary()
    {
        var first = _lines.FirstOrDefault() ?? _dialogs.FirstOrDefault()?.Split('\n').LastOrDefault(l => l.Contains("Assertion")) ?? "Assert Dialog";
        int i = first.IndexOf("Assertion Failed:", StringComparison.OrdinalIgnoreCase);
        return "Steam assertion: " + (i >= 0 ? first[(i + 17)..].Trim() : first.Trim());
    }

    Dictionary<string, string> Files()
    {
        var files = new Dictionary<string, string>();
        if (_lines.Count > 0) files["assert-lines.txt"] = string.Join(Environment.NewLine, _lines);
        if (_dialogs.Count > 0) files["assert-dialog.txt"] = string.Join(Environment.NewLine + Environment.NewLine, _dialogs);
        return files;
    }

    string Details()
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Steam client assertion in the server");
        sb.AppendLine();
        sb.AppendLine($"- Server started: {_server.LastStartedAt:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"- Last server status line before it: `{_stage ?? "(none)"}`");
        if (_loadTimedOut)
            sb.AppendLine($"- **The server had still not loaded {LoadTimeout.TotalMinutes:0} minutes after the assertion**, although it was running and no self-test error was seen.");
        sb.AppendLine($"- Assert popup seen: {(_dialogs.Count > 0 ? "yes, see `assert-dialog.txt`" : "not (yet)")}");
        sb.AppendLine();
        sb.AppendLine("Assertion lines:");
        sb.AppendLine();
        sb.AppendLine("```");
        foreach (var l in _lines.Take(20)) sb.AppendLine(l);
        sb.AppendLine("```");

        if (_stage != null && _stage.Contains("accessibility", StringComparison.OrdinalIgnoreCase))
        {
            sb.AppendLine();
            sb.AppendLine("### Likely trigger");
            sb.AppendLine();
            sb.AppendLine("It happened during the server's network accessibility self-test (`Testing public accessibility...`), which uses Steam HTTP.");
            sb.AppendLine("This assertion is usually harmless: once the popup is answered with Ignore, the test goes on (`Testing server ports against public ip ...`).");
            sb.AppendLine("If the server still never loads, look for `#DSE` lines after it (e.g. `UDP GamePort [8766] is closed`): that is the real problem, and a `server-selftest` report explains the fix.");
            sb.AppendLine();
            sb.AppendLine("- Public server (`LanOnly: false`): keep the test on; it is what tells you whether players can reach the ports.");
            sb.AppendLine("- LAN-only server (`LanOnly: true`): the test is pointless; Server config → tick **Skip the network accessibility test at startup** (`SkipNetworkAccessibilityTest: true`) to avoid the assertion.");
            sb.AppendLine("- If it keeps happening, run **Update / validate** (outdated steamclient64.dll).");
        }
        return sb.ToString();
    }
}
