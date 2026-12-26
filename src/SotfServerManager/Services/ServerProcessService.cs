using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

public enum ServerState { Stopped, Starting, Running, Stopping, Updating }

/// <summary>Starts, stops and watches SonsOfTheForestDS.exe (replaces StartSOTFDedicated.bat).</summary>
public sealed class ServerProcessService
{
    readonly LogService _log;
    readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    Process? _process;
    bool _stopRequested;

    public ServerProcessService(LogService log) => _log = log;

    public ServerState State { get; private set; } = ServerState.Stopped;
    public DateTime? StartedAt { get; private set; }

    /// <summary>Start time of the current or last run (kept after the process exits, for crash reports).</summary>
    public DateTime? LastStartedAt { get; private set; }

    /// <summary>PID of the server started by this app, or null.</summary>
    public int? ProcessId
    {
        get { try { return _process?.Id; } catch { return null; } }
    }

    /// <summary>Raised on the UI thread.</summary>
    public event Action? StateChanged;

    /// <summary>Raised on a background thread for server output lines containing "Assertion Failed".</summary>
    public event Action<string>? AssertionLogged;

    /// <summary>Real-time log file of the current or last server run, or null.</summary>
    public string? ServerLogPath { get; private set; }

    ServerLogFile? _serverLog;

    void OnOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        // The server prints its whole config at startup, password included: hide it before it reaches any log.
        line = CrashReportService.RedactPassword(line);
        _serverLog?.WriteLine(line);
        _log.Write("Server", line);
        if (line.Contains("Assertion Failed", StringComparison.OrdinalIgnoreCase)) AssertionLogged?.Invoke(line);
        if (line.Contains("#DSE", StringComparison.Ordinal)) ServerErrorLogged?.Invoke(line);
        if (line.Contains("#DSL Dedicated server loaded", StringComparison.Ordinal)) ServerLoaded?.Invoke();
    }

    /// <summary>Raised on a background thread when the server reports that its world is loaded.</summary>
    public event Action? ServerLoaded;

    /// <summary>Raised on a background thread for "#DSE" lines (the dedicated server's own error lines, e.g. a failed self-test).</summary>
    public event Action<string>? ServerErrorLogged;

    /// <summary>Raised on the UI thread: (exit code, stop was requested by us).</summary>
    public event Action<int, bool>? ProcessExited;

    void SetState(ServerState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke();
    }

    public void SetUpdating(bool updating)
    {
        if (updating && State != ServerState.Stopped)
            throw new InvalidOperationException("The server must be stopped before updating.");
        SetState(updating ? ServerState.Updating : ServerState.Stopped);
    }

    /// <summary>Server processes that were not started by this app (e.g. via the old .bat file).</summary>
    public Process[] FindExternalServers()
    {
        int? own = null;
        try { own = _process?.Id; } catch { }
        return Process.GetProcessesByName(Constants.ServerProcessName).Where(p => p.Id != own).ToArray();
    }

    public void Start(AppSettings settings)
    {
        if (State != ServerState.Stopped)
            throw new InvalidOperationException($"Cannot start while the server is {State}.");
        if (!File.Exists(settings.ServerExe))
            throw new FileNotFoundException(
                $"{Constants.ServerExeName} was not found in '{settings.ServerDirectory}'. " +
                "Use 'Update / validate' to install the server, or fix the server folder in Settings.");

        // Same as StartSOTFDedicated.bat: the server runs under the game's app ID.
        File.WriteAllText(Path.Combine(settings.ServerDirectory, "steam_appid.txt"), Constants.GameAppId.ToString());

        var psi = new ProcessStartInfo(settings.ServerExe)
        {
            WorkingDirectory = settings.ServerDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["SteamAppId"] = Constants.GameAppId.ToString();
        psi.Environment["SteamGameId"] = Constants.GameAppId.ToString();

        var args = new List<string>();
        if (settings.VerboseLogging) args.Add("-verboseLogging");
        if (!string.IsNullOrWhiteSpace(settings.ExtraArguments)) args.Add(settings.ExtraArguments.Trim());
        psi.Arguments = string.Join(' ', args);

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => OnOutput(e.Data);
        p.ErrorDataReceived += (_, e) => OnOutput(e.Data);
        p.Exited += OnExited;

        _stopRequested = false;
        SetState(ServerState.Starting);

        var startedAt = DateTime.Now;
        _serverLog?.Dispose();
        _serverLog = null;
        try
        {
            _serverLog = ServerLogFile.Create(startedAt);
            ServerLogPath = _serverLog.Path;
        }
        catch (Exception ex)
        {
            ServerLogPath = null;
            _log.Warn("Manager", $"Could not create the server log file: {ex.Message}");
        }

        try
        {
            p.Start();
        }
        catch
        {
            p.Dispose();
            _serverLog?.Dispose();
            _serverLog = null;
            SetState(ServerState.Stopped);
            throw;
        }

        _process = p;
        StartedAt = startedAt;
        LastStartedAt = StartedAt;
        var started = $"Server started (PID {p.Id}){(args.Count > 0 ? " with arguments: " + psi.Arguments : "")}.";
        _serverLog?.WriteLine($"[Manager] {started}");
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        _log.Success("Manager", started);
        if (ServerLogPath != null) _log.Info("Manager", $"Server log (updated live): {ServerLogPath}");
        SetState(ServerState.Running);
    }

    void OnExited(object? sender, EventArgs e)
    {
        var p = (Process)sender!;
        int code;
        try { code = p.ExitCode; } catch { code = -1; }
        bool expected = _stopRequested;

        // Let the output readers finish so the last lines reach the log file, then close it.
        // (Only the parameterless WaitForExit waits for the async readers; capped in case a child process keeps the pipe open.)
        try { Task.Run(() => p.WaitForExit()).Wait(5000); } catch { }
        var serverLog = _serverLog;
        if (serverLog != null && ReferenceEquals(_process, p))
        {
            serverLog.WriteLine($"[Manager] Server exited with code {code}{(expected ? " (stop requested)" : "")}.");
            serverLog.Dispose();
            _serverLog = null;
        }
        _ui.BeginInvoke(() =>
        {
            if (ReferenceEquals(_process, p))
            {
                _process = null;
                StartedAt = null;
            }
            SetState(ServerState.Stopped);
            ProcessExited?.Invoke(code, expected);
        });
    }

    /// <summary>Asks the server to shut down with Ctrl+C, and kills it if it has not exited within <paramref name="timeout"/>.</summary>
    public async Task StopAsync(TimeSpan timeout)
    {
        var p = _process;
        if (p == null || State == ServerState.Stopped) return;

        _stopRequested = true;
        SetState(ServerState.Stopping);
        _log.Info("Manager", "Stopping server (sending Ctrl+C)...");

        bool sent = false;
        try { sent = NativeMethods.SendCtrlC(p.Id); }
        catch (Exception ex) { _log.Warn("Manager", $"Ctrl+C could not be sent: {ex.Message}"); }

        try
        {
            if (!sent) _log.Warn("Manager", "Could not send Ctrl+C to the server; it will be killed.");
            using var cts = new CancellationTokenSource(sent ? timeout : TimeSpan.Zero);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                if (sent) _log.Warn("Manager", $"Server did not stop within {timeout.TotalSeconds:0} s; killing it.");
                KillProcess(p);
                await p.WaitForExitAsync();
            }
        }
        finally
        {
            await Task.Delay(300);
            NativeMethods.RestoreCtrlHandler();
        }

        // Let the queued Exited handler update the state.
        var until = DateTime.Now.AddSeconds(5);
        while (State != ServerState.Stopped && DateTime.Now < until) await Task.Delay(50);
    }

    public void Kill()
    {
        var p = _process;
        if (p == null) return;
        _stopRequested = true;
        _log.Warn("Manager", "Killing the server process.");
        KillProcess(p);
    }

    void KillProcess(Process p)
    {
        try
        {
            if (!p.HasExited) p.Kill(entireProcessTree: true);
        }
        catch (Exception ex)
        {
            _log.Error("Manager", $"Could not kill the server: {ex.Message}");
        }
    }
}
