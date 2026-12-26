using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Windows.Threading;
using SotfServerManager.Infrastructure;
using SotfServerManager.Models;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>
/// Owns the services and orchestrates everything that involves the server process:
/// start/stop/restart, updates, backups, crash restarts and scheduled restarts.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    public LogService Log { get; } = new();
    public SettingsService SettingsService { get; } = new();
    public ServerConfigService ConfigService { get; } = new();
    public BackupService BackupService { get; } = new();
    public WorldService WorldService { get; } = new();
    public CompanionService CompanionService { get; } = new();
    public WhitelistService WhitelistService { get; } = new();
    public ServerProcessService Server { get; }
    public SteamCmdService SteamCmd { get; }
    public DiscordNotifier Discord { get; }
    public CrashReportService CrashReports { get; }
    public AssertWatcher Asserts { get; }
    public SelfTestWatcher SelfTest { get; }

    public ConsoleViewModel Console { get; }
    public ConfigViewModel Config { get; }
    public WorldsViewModel Worlds { get; }
    public BackupsViewModel Backups { get; }
    public WhitelistViewModel Whitelist { get; }
    public NetworkViewModel Network { get; }
    public SettingsViewModel Settings { get; }
    public CrashesViewModel Crashes { get; }

    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RestartCommand { get; }
    public ICommand KillCommand { get; }
    public ICommand UpdateCommand { get; }
    public ICommand CancelUpdateCommand { get; }
    public ICommand BackupNowCommand { get; }
    public ICommand OpenServerFolderCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    public AppSettings S => SettingsService.Current;
    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.0.0";
    public string WindowTitle => $"SOTF Server Manager {Version}";

    readonly DispatcherTimer _timer;
    readonly List<DateTime> _crashRestarts = new();
    DateTime _lastTick = DateTime.Now;
    DateTime _lastAutoBackup = DateTime.Now;
    DateTime? _lastBackup;
    bool _expectStop;
    int _busyDepth;
    string _busyText = "";
    CancellationTokenSource? _updateCts;

    public MainViewModel()
    {
        Server = new ServerProcessService(Log);
        SteamCmd = new SteamCmdService(Log);
        Discord = new DiscordNotifier(SettingsService, Log);
        CrashReports = new CrashReportService(Log);
        SelfTest = new SelfTestWatcher(Log, CrashReports, Server);
        Asserts = new AssertWatcher(Log, CrashReports, Server, () => SelfTest.FailedThisRun);

        Console = new ConsoleViewModel(Log);
        Config = new ConfigViewModel(this);
        Worlds = new WorldsViewModel(this);
        Backups = new BackupsViewModel(this);
        Whitelist = new WhitelistViewModel(this);
        Network = new NetworkViewModel(this);
        Settings = new SettingsViewModel(this);
        Crashes = new CrashesViewModel(this);

        AsyncRelayCommand.ErrorHandler = ex =>
        {
            Log.Error("Manager", ex.Message);
            Dialogs.Error(ex.Message);
        };

        Server.StateChanged += RaiseStatus;
        Server.ProcessExited += OnServerExited;
        Server.AssertionLogged += Asserts.OnAssertionLogged;
        Server.ServerLoaded += Asserts.OnServerLoaded;
        var ui = Dispatcher.CurrentDispatcher;
        Asserts.Detected += summary => ui.BeginInvoke(() => Notify(S.NotifyOnCrash, $"⚠ {summary} (crash report saved)."));
        Server.ServerErrorLogged += SelfTest.OnServerError;
        SelfTest.Detected += summary => ui.BeginInvoke(() =>
        {
            RaiseStatus();
            Notify(S.NotifyOnCrash, $"⚠ {summary}. The server will not accept players until this is fixed and it is restarted.");
        });
        ConfigService.Saved += SyncActiveWorldProfile;

        StartCommand = new AsyncRelayCommand(StartServerAsync, () => State == ServerState.Stopped && !IsBusy);
        StopCommand = new AsyncRelayCommand(() => StopServerAsync(byUser: true, backup: true),
            () => State is ServerState.Running or ServerState.Starting && !IsBusy);
        RestartCommand = new AsyncRelayCommand(RestartServerAsync, () => State == ServerState.Running && !IsBusy);
        KillCommand = new RelayCommand(KillServer, () => State is ServerState.Running or ServerState.Starting or ServerState.Stopping);
        UpdateCommand = new AsyncRelayCommand(UpdateServerAsync, () => State is ServerState.Stopped or ServerState.Running && !IsBusy);
        CancelUpdateCommand = new RelayCommand(() => _updateCts?.Cancel(), () => State == ServerState.Updating);
        BackupNowCommand = new AsyncRelayCommand(() => CreateBackupAsync("manual", interactive: true), () => !IsBusy);
        OpenServerFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(S.ServerDirectory));
        OpenDataFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(S.UserDataDirectory));

        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => OnTick(), Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    // ------------------------------------------------------------------ status

    public ServerState State => Server.State;
    public bool IsBusy => _busyDepth > 0;
    public bool IsServerActive => State != ServerState.Stopped;
    public bool CanChangeFiles => State == ServerState.Stopped && !IsBusy;

    public string StateText
    {
        get
        {
            var text = State switch
            {
                ServerState.Stopped => "Stopped",
                ServerState.Starting => "Starting",
                ServerState.Running => "Running",
                ServerState.Stopping => "Stopping",
                ServerState.Updating => "Updating",
                _ => State.ToString(),
            };
            if (State == ServerState.Running && SelfTest.FailedThisRun) text = "Running – self-test failed (see Console)";
            return IsBusy && _busyText.Length > 0 ? $"{text} – {_busyText}…" : text;
        }
    }

    public string StateColor => State switch
    {
        ServerState.Running when SelfTest.FailedThisRun => "#E53935",
        ServerState.Running => "#43A047",
        ServerState.Starting => "#FFB300",
        ServerState.Stopping => "#FB8C00",
        ServerState.Updating => "#1E88E5",
        _ => "#9E9E9E",
    };

    public string StatusDetails
    {
        get
        {
            var parts = new List<string>();
            if (Worlds.ActiveWorld is { } w) parts.Add($"World: {w.Name} (slot {w.Slot})");
            if (Server.StartedAt is { } started)
            {
                var up = DateTime.Now - started;
                parts.Add($"Uptime {(int)up.TotalHours}:{up.Minutes:00}:{up.Seconds:00}");
            }
            if (NextScheduledRestart() is { } next) parts.Add($"Next restart {next:ddd HH:mm}");
            parts.Add(_lastBackup is { } b ? $"Last backup {b:yyyy-MM-dd HH:mm}" : "No backups yet");
            return string.Join("   ·   ", parts);
        }
    }

    public string ServerDisplayName => string.IsNullOrWhiteSpace(Config.ServerName) ? "SOTF server" : Config.ServerName;

    public void RaiseStatus()
    {
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsServerActive));
        OnPropertyChanged(nameof(CanChangeFiles));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateColor));
        OnPropertyChanged(nameof(StatusDetails));
        CommandManager.InvalidateRequerySuggested();
    }

    IDisposable BeginBusy(string text)
    {
        _busyDepth++;
        var previous = _busyText;
        _busyText = text;
        RaiseStatus();
        return new ActionDisposable(() =>
        {
            _busyDepth--;
            _busyText = _busyDepth > 0 ? previous : "";
            RaiseStatus();
        });
    }

    sealed class ActionDisposable(Action action) : IDisposable
    {
        bool _done;
        public void Dispose()
        {
            if (_done) return;
            _done = true;
            action();
        }
    }

    void Notify(bool enabled, string message) => Discord.Notify(enabled, $"**{ServerDisplayName}**: {message}");

    // ------------------------------------------------------------------ startup / shutdown

    public async Task InitializeAsync()
    {
        if (SettingsService.LoadError != null) Log.Warn("Manager", SettingsService.LoadError);
        Log.Info("Manager", $"SOTF Server Manager {Version}. Server folder: {S.ServerDirectory}");
        Log.Info("Manager", $"Server data folder: {S.UserDataDirectory}");
        if (!File.Exists(S.ServerExe))
            Log.Warn("Manager", $"{Constants.ServerExeName} was not found in the server folder. Check Settings or run 'Update / validate'.");
        var external = Server.FindExternalServers();
        if (external.Length > 0)
            Log.Warn("Manager", $"A server is already running outside this app (PID {string.Join(", ", external.Select(p => p.Id))}). " +
                                "It will be offered to be stopped when you press Start.");

        ReloadAll();
        _lastBackup = BackupService.List(S.BackupDirectory).FirstOrDefault()?.Created;
        RaiseStatus();

        if (S.AutoStartServerOnLaunch)
        {
            Log.Info("Manager", "Auto-start is enabled; starting the server.");
            await StartServerAsync();
        }
    }

    public void ReloadAll()
    {
        OnPropertyChanged(nameof(S));
        Config.Load();
        Worlds.Refresh();
        Backups.Refresh();
        Whitelist.Load();
        Network.Refresh();
        RaiseStatus();
    }

    /// <summary>Called when the window is closing. Returns true if the app may exit.</summary>
    public async Task<bool> PrepareExitAsync()
    {
        if (State == ServerState.Stopped && !IsBusy) return true;
        if (State == ServerState.Updating)
        {
            if (!Dialogs.Confirm("An update is running. Cancel it and exit?")) return false;
            _updateCts?.Cancel();
            while (State == ServerState.Updating) await Task.Delay(100);
            return true;
        }
        if (!Dialogs.Confirm("The server is running. Stop the server and exit?\n\n(The server cannot keep running without this app.)"))
            return false;
        await StopServerAsync(byUser: true, backup: S.BackupOnServerStop);
        return true;
    }

    // ------------------------------------------------------------------ start / stop

    public async Task StartServerAsync()
    {
        if (State != ServerState.Stopped) return;

        var external = Server.FindExternalServers();
        if (external.Length > 0)
        {
            if (!Dialogs.ConfirmWarning(
                    $"Another Sons Of The Forest server is already running (PID {string.Join(", ", external.Select(p => p.Id))}), " +
                    "not started by this app.\n\nKill it and start the server from here?\n\nUnsaved progress on that server is lost."))
                return;
            foreach (var p in external)
            {
                try { p.Kill(entireProcessTree: true); await p.WaitForExitAsync(); }
                catch (Exception ex) { Log.Error("Manager", $"Could not stop PID {p.Id}: {ex.Message}"); return; }
            }
        }

        if (!File.Exists(S.ConfigFile))
            Log.Warn("Manager", "dedicatedserver.cfg does not exist yet; the server creates it with default values on first start.");

        _expectStop = false;
        Server.Start(S);
        _lastAutoBackup = DateTime.Now;
        Notify(S.NotifyOnStart, $"Server started (world: {Worlds.ActiveWorld?.Name ?? "?"}).");
    }

    public async Task StopServerAsync(bool byUser, bool backup)
    {
        if (State is ServerState.Stopped or ServerState.Updating) return;
        using var busy = BeginBusy("stopping");
        _expectStop = true;
        await Server.StopAsync(TimeSpan.FromSeconds(S.StopTimeoutSeconds));
        if (byUser) Notify(S.NotifyOnStop, "Server stopped.");
        if (backup && S.BackupOnServerStop) await CreateBackupAsync("on-stop", interactive: false);
    }

    async Task RestartServerAsync()
    {
        using var busy = BeginBusy("restarting");
        await StopServerAsync(byUser: false, backup: S.BackupOnServerStop);
        await StartServerAsync();
    }

    void KillServer()
    {
        if (!Dialogs.ConfirmWarning("Force-kill the server process?\n\nProgress since the last autosave is lost."))
            return;
        _expectStop = true;
        Server.Kill();
    }

    /// <summary>
    /// Runs <paramref name="work"/> with the server stopped. If the server was running it is stopped first
    /// (after asking, unless <paramref name="askFirst"/> is false) and started again afterwards.
    /// Returns false if the user declined.
    /// </summary>
    public async Task<bool> RunWithServerStoppedAsync(string description, Func<Task> work, bool askFirst = true)
    {
        if (State == ServerState.Updating)
        {
            Dialogs.Info("Wait for the update to finish first.");
            return false;
        }
        bool wasRunning = State != ServerState.Stopped;
        if (wasRunning && askFirst &&
            !Dialogs.Confirm($"The server must be stopped to {description}.\n\nStop the server now, {description}, and start it again afterwards?"))
            return false;

        using var busy = BeginBusy(description);
        if (wasRunning) await StopServerAsync(byUser: false, backup: false);
        try
        {
            await work();
        }
        finally
        {
            if (wasRunning) await StartServerAsync();
        }
        return true;
    }

    async void OnServerExited(int exitCode, bool expected)
    {
        try
        {
            EnsureContinueMode();
            Worlds.Refresh();

            if (expected || _expectStop)
            {
                Log.Info("Manager", $"Server stopped (exit code {exitCode}).");
                return;
            }

            Log.Error("Manager", $"The server exited unexpectedly (exit code {exitCode}).");
            Notify(S.NotifyOnCrash, $"⚠ The server stopped unexpectedly (exit code {exitCode}).");
            var world = Worlds.ActiveWorld is { } w ? $"{w.Name} (slot {w.Slot})" : "?";
            if (await CrashReports.CaptureServerCrashAsync(exitCode, Server.LastStartedAt, world, S) is { } report)
                Log.Warn("Manager", $"Crash report saved: {Path.GetFileName(report)} (Crashes tab → Export for Claude Code).");
            if (!S.RestartOnCrash) return;
            if (SelfTest.FailedThisRun)
            {
                Log.Warn("Manager", "Not restarting: the server failed its startup self-test, and a restart fails the same way until the problem is fixed.");
                return;
            }

            var now = DateTime.Now;
            _crashRestarts.RemoveAll(t => now - t > TimeSpan.FromMinutes(30));
            if (_crashRestarts.Count >= S.MaxCrashRestarts)
            {
                Log.Error("Manager", $"Not restarting: {_crashRestarts.Count} crash restarts in the last 30 minutes.");
                Notify(S.NotifyOnCrash, "Gave up restarting after repeated crashes – please check the server.");
                return;
            }
            _crashRestarts.Add(now);
            Log.Warn("Manager", $"Restarting in {S.CrashRestartDelaySeconds} s (attempt {_crashRestarts.Count} of {S.MaxCrashRestarts}).");
            await Task.Delay(TimeSpan.FromSeconds(S.CrashRestartDelaySeconds));
            if (State == ServerState.Stopped && !_expectStop && !IsBusy)
                await StartServerAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Manager", $"Restart after crash failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ update

    async Task UpdateServerAsync()
    {
        bool wasRunning = State == ServerState.Running;
        if (wasRunning && !Dialogs.Confirm("The server must be stopped to update. Stop it, update, and start it again afterwards?"))
            return;
        await RunUpdateAsync(restartAfter: wasRunning, backup: S.BackupBeforeUpdate);
    }

    async Task<bool> RunUpdateAsync(bool restartAfter, bool backup)
    {
        using var busy = BeginBusy("updating");
        if (State != ServerState.Stopped) await StopServerAsync(byUser: false, backup: false);
        if (backup) await CreateBackupAsync("pre-update", interactive: false);

        _updateCts = new CancellationTokenSource();
        Server.SetUpdating(true);
        bool ok = false;
        try
        {
            ok = await SteamCmd.UpdateServerAsync(S, _updateCts.Token);
        }
        catch (Exception ex)
        {
            Log.Error("SteamCMD", ex.Message);
        }
        finally
        {
            Server.SetUpdating(false);
            _updateCts.Dispose();
            _updateCts = null;
        }
        Notify(S.NotifyOnUpdate, ok ? "Server update/validation finished." : "⚠ Server update failed – check the log.");
        if (restartAfter) await StartServerAsync();
        return ok;
    }

    // ------------------------------------------------------------------ backups

    public async Task<BackupInfo?> CreateBackupAsync(string reason, bool interactive)
    {
        // Automatic backups on a fresh install (server never started): nothing to back up yet, so skip quietly.
        if (!interactive && !Directory.Exists(S.UserDataDirectory))
        {
            Log.Info("Backup", $"Skipped {reason} backup: the server data folder does not exist yet (the server creates it on first start).");
            return null;
        }
        try
        {
            var info = await BackupService.CreateAsync(S.UserDataDirectory, S.BackupDirectory, reason, msg => Log.Warn("Backup", msg));
            int pruned = BackupService.Prune(S.BackupDirectory, S.BackupRetentionCount);
            Log.Success("Backup", $"Backup created: {info.FileName} ({info.SizeText})" +
                                  (pruned > 0 ? $"; removed {pruned} old automatic backup(s)." : "."));
            _lastBackup = info.Created;
            OnPropertyChanged(nameof(StatusDetails));
            Backups.Refresh();
            return info;
        }
        catch (Exception ex)
        {
            Log.Error("Backup", $"Backup failed: {ex.Message}");
            Notify(S.NotifyOnBackupFailure, $"⚠ Backup failed: {ex.Message}");
            if (interactive) Dialogs.Error($"Backup failed: {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ worlds / config sync

    /// <summary>Stores the current dedicatedserver.cfg as the settings profile of the active world.</summary>
    void SyncActiveWorldProfile()
    {
        try
        {
            var cfg = ConfigService.Load(S.ConfigFile);
            if (JsonHelpers.GetLong(cfg["SaveSlot"]) is not { } slot) return;
            var profile = WorldService.LoadProfile(S, slot) ?? new WorldProfile
            {
                Slot = slot,
                Name = WorldService.List(S, slot).FirstOrDefault(w => w.Slot == slot)?.Name ?? $"Slot {slot}",
            };
            profile.Config = (JsonObject)cfg.DeepClone();
            WorldService.SaveProfile(S, profile);
        }
        catch (Exception ex)
        {
            Log.Warn("Worlds", $"Could not update the world profile: {ex.Message}");
        }
    }

    /// <summary>After a "New" world has been saved once, switch SaveMode to Continue so it is not replaced on the next start.</summary>
    void EnsureContinueMode()
    {
        try
        {
            if (!File.Exists(S.ConfigFile)) return;
            var cfg = ConfigService.Load(S.ConfigFile);
            if (!string.Equals(JsonHelpers.GetString(cfg["SaveMode"]), "New", StringComparison.OrdinalIgnoreCase)) return;
            if (JsonHelpers.GetLong(cfg["SaveSlot"]) is not { } slot) return;
            if (!SaveFiles.HasSave(WorldService.SlotPath(S, slot))) return;
            cfg["SaveMode"] = "Continue";
            ConfigService.Save(S.ConfigFile, cfg);
            Config.Load();
            Log.Info("Worlds", "The new world has been saved; SaveMode is now 'Continue' so it is not replaced on the next start.");
        }
        catch (Exception ex)
        {
            Log.Warn("Worlds", $"Could not check SaveMode: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ timer: uptime, auto-backup, scheduled restart

    DateTime? NextScheduledRestart()
    {
        if (!S.ScheduledRestartEnabled) return null;
        var times = S.ParseRestartTimes(out _);
        if (times.Count == 0) return null;
        var now = DateTime.Now;
        return times.Select(t => now.Date + t.ToTimeSpan())
            .Concat(times.Select(t => now.Date.AddDays(1) + t.ToTimeSpan()))
            .Where(d => d > now)
            .Min();
    }

    void OnTick()
    {
        var now = DateTime.Now;
        var last = _lastTick;
        _lastTick = now;
        OnPropertyChanged(nameof(StatusDetails));

        // Steam's assert popup can appear in any phase (also while stopping) and freezes the server until answered.
        if (Server.ProcessId != null) Asserts.CheckForDialogs(S);

        if (State != ServerState.Running || IsBusy) return;

        if (S.AutoBackupEnabled && now - _lastAutoBackup >= TimeSpan.FromMinutes(S.AutoBackupIntervalMinutes))
        {
            _lastAutoBackup = now;
            _ = CreateBackupAsync("auto", interactive: false);
        }

        if (S.ScheduledRestartEnabled)
        {
            foreach (var t in S.ParseRestartTimes(out _))
            {
                var due = now.Date + t.ToTimeSpan();
                if (due > last && due <= now)
                {
                    _ = ScheduledRestartAsync();
                    break;
                }
            }
        }
    }

    async Task ScheduledRestartAsync()
    {
        try
        {
            Log.Info("Manager", "Scheduled restart.");
            Notify(S.NotifyOnScheduledRestart, "Scheduled restart – back in a few minutes.");
            using var busy = BeginBusy("scheduled restart");
            if (S.BackupBeforeScheduledRestart) await CreateBackupAsync("scheduled", interactive: false);
            await StopServerAsync(byUser: false, backup: false);
            if (S.UpdateBeforeScheduledRestart) await RunUpdateAsync(restartAfter: false, backup: false);
            await StartServerAsync();
        }
        catch (Exception ex)
        {
            Log.Error("Manager", $"Scheduled restart failed: {ex.Message}");
            Notify(S.NotifyOnCrash, $"⚠ Scheduled restart failed: {ex.Message}");
        }
    }
}
