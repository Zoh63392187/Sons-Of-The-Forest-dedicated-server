using System.Text;
using System.Text.RegularExpressions;

namespace SotfServerManager.Services;

/// <summary>
/// Watches the dedicated server's own error lines ("#DSE") during startup. When a startup self-test fails
/// (e.g. "[Self-Tests] [Networking] UDP GamePort [8766] is closed. Please fix and restart.") the server stops
/// loading and never accepts players, although its process keeps running or exits. This explains the failure
/// in the log, writes one crash report per server run and raises <see cref="Detected"/>.
/// </summary>
public sealed partial class SelfTestWatcher
{
    readonly LogService _log;
    readonly CrashReportService _crashes;
    readonly ServerProcessService _server;
    readonly object _lock = new();
    readonly List<string> _lines = new();
    DateTime? _run;
    bool _pending;
    bool _reported;

    public SelfTestWatcher(LogService log, CrashReportService crashes, ServerProcessService server)
    {
        _log = log;
        _crashes = crashes;
        _server = server;
    }

    /// <summary>Raised (any thread) once per server run when a failed self-test was recorded. Argument: summary.</summary>
    public event Action<string>? Detected;

    /// <summary>True if the current or last server run failed its startup self-test.</summary>
    public bool FailedThisRun
    {
        get { lock (_lock) return _reported && _run == _server.LastStartedAt; }
    }

    [GeneratedRegex(@"UDP (\w+) \[(\d+)\] is closed", RegexOptions.IgnoreCase)]
    private static partial Regex ClosedPortRegex();

    [GeneratedRegex(@"against public ip ([0-9a-fA-F.:]+)", RegexOptions.IgnoreCase)]
    private static partial Regex PublicIpRegex();

    /// <summary>Called for each "#DSE" server output line (background thread).</summary>
    public void OnServerError(string line)
    {
        bool final = line.Contains("Please restart the server", StringComparison.OrdinalIgnoreCase);
        lock (_lock)
        {
            if (_run != _server.LastStartedAt)
            {
                _run = _server.LastStartedAt;
                _lines.Clear();
                _pending = false;
                _reported = false;
            }
            if (!line.Contains("[Self-Tests]", StringComparison.OrdinalIgnoreCase) || _reported) return;
            if (_lines.Count < 50) _lines.Add(line.Trim());
            if (_pending && !final) return;
            _pending = true;
        }
        // The server's last self-test line: report now (synchronously, so the flag is set before the process can exit).
        if (final) { Report(); return; }
        // Otherwise wait for the rest of the self-test lines (each port test takes ~2 s).
        _ = Task.Run(async () =>
        {
            await Task.Delay(8000);
            Report();
        });
    }

    void Report()
    {
        string summary, details;
        List<string> lines;
        lock (_lock)
        {
            if (_reported) return;
            _reported = true;
            _pending = false;
            lines = _lines.ToList();
        }

        var ports = lines.Select(l => ClosedPortRegex().Match(l)).Where(m => m.Success)
            .Select(m => (Name: m.Groups[1].Value, Port: m.Groups[2].Value)).Distinct().ToList();
        var recent = _log.RecentLines(400);
        var ip = recent.Select(l => PublicIpRegex().Match(l)).LastOrDefault(m => m.Success)?.Groups[1].Value;

        summary = ports.Count > 0
            ? $"Server self-test failed: UDP port(s) {string.Join(", ", ports.Select(p => p.Port))} closed from the internet"
            : "Server self-test failed: " + StripPrefix(lines.FirstOrDefault() ?? "");
        details = Details(lines, ports, ip);

        _log.Error("Manager", summary + ". The server stops loading and will not accept players.");
        if (ports.Count > 0)
            _log.Warn("Manager", $"Fix: forward UDP {string.Join(", ", ports.Select(p => p.Port))} in the router to this PC and allow them in the firewall (Network tab), " +
                                 "then restart. For a LAN-only server: Server config → LanOnly on and skip the network accessibility test.");
        else
            _log.Warn("Manager", "Fix the problem the server reports above, then restart the server.");

        if (_crashes.Write(CrashKinds.ServerSelfTest, summary, details,
                new Dictionary<string, string> { ["selftest-lines.txt"] = string.Join(Environment.NewLine, lines) }) != null)
            _log.Warn("Manager", "A report was saved (Crashes tab).");
        Detected?.Invoke(summary);
    }

    static string StripPrefix(string line)
    {
        int i = line.IndexOf("#DSE", StringComparison.Ordinal);
        return i >= 0 ? line[(i + 4)..].Trim() : line.Trim();
    }

    string Details(List<string> lines, List<(string Name, string Port)> ports, string? ip)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## Dedicated server startup self-test failed");
        sb.AppendLine();
        sb.AppendLine($"- Server started: {_server.LastStartedAt:yyyy-MM-dd HH:mm:ss}");
        if (ip != null) sb.AppendLine($"- Public IP tested by the server: {ip}");
        sb.AppendLine("- Effect: the server stops after the self-test (\"Please restart the server\") and never loads the world.");
        sb.AppendLine();
        sb.AppendLine("Server error lines:");
        sb.AppendLine();
        sb.AppendLine("```");
        foreach (var l in lines.Take(20)) sb.AppendLine(l);
        sb.AppendLine("```");
        if (ports.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("### Closed ports");
            sb.AppendLine();
            foreach (var (name, port) in ports) sb.AppendLine($"- {name}: UDP {port}");
            sb.AppendLine();
            sb.AppendLine("### How to fix");
            sb.AppendLine();
            sb.AppendLine("- Public server: forward these UDP ports in the router to this PC's local IP, and allow them in Windows Firewall (manager → Network tab → add firewall rule). On a VPS/cloud machine, also open them in the provider's firewall/security group.");
            sb.AppendLine("- Check that no other program uses the ports (Network tab shows UDP port use).");
            sb.AppendLine("- LAN-only server: Server config → `LanOnly: true` and tick **Skip the network accessibility test at startup** (`SkipNetworkAccessibilityTest: true`).");
        }
        return sb.ToString();
    }
}
