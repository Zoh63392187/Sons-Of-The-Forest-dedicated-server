using System.Globalization;
using System.Text.Json.Serialization;

namespace SotfServerManager.Models;

/// <summary>Settings of the manager app itself (stored in %APPDATA%\SotfServerManager\settings.json).</summary>
public sealed class AppSettings
{
    // Paths
    public string ServerDirectory { get; set; } = "";
    public string UserDataDirectory { get; set; } = "";
    public string BackupDirectory { get; set; } = "";

    // Server start/stop
    public bool VerboseLogging { get; set; }
    public string ExtraArguments { get; set; } = "";
    public bool AutoStartServerOnLaunch { get; set; }
    public int StopTimeoutSeconds { get; set; } = 60;
    /// <summary>Press "Ignore" on Steam's "Assert Dialog" popups from the server, so they cannot freeze it (unexpected ones are recorded as crash reports).</summary>
    public bool AutoDismissAssertDialogs { get; set; } = true;

    // Crash handling and scheduled restarts
    public bool RestartOnCrash { get; set; } = true;
    public int MaxCrashRestarts { get; set; } = 3;
    public int CrashRestartDelaySeconds { get; set; } = 10;
    public bool ScheduledRestartEnabled { get; set; }
    public string ScheduledRestartTimes { get; set; } = "05:00";
    public bool BackupBeforeScheduledRestart { get; set; } = true;
    public bool UpdateBeforeScheduledRestart { get; set; } = true;

    // Backups
    public bool AutoBackupEnabled { get; set; } = true;
    public int AutoBackupIntervalMinutes { get; set; } = 60;
    public int BackupRetentionCount { get; set; } = 30;
    public bool BackupBeforeUpdate { get; set; } = true;
    public bool BackupOnServerStop { get; set; } = true;

    // Discord
    public bool DiscordEnabled { get; set; }
    public string DiscordWebhookUrl { get; set; } = "";
    public bool NotifyOnStart { get; set; } = true;
    public bool NotifyOnStop { get; set; } = true;
    public bool NotifyOnCrash { get; set; } = true;
    public bool NotifyOnUpdate { get; set; } = true;
    public bool NotifyOnScheduledRestart { get; set; } = true;
    public bool NotifyOnBackupFailure { get; set; } = true;

    [JsonIgnore] public string ServerExe => Path.Combine(ServerDirectory, Constants.ServerExeName);
    [JsonIgnore] public string SteamCmdDirectory => Path.Combine(ServerDirectory, "steamcmd_sotf_auto");
    [JsonIgnore] public string ConfigFile => Path.Combine(UserDataDirectory, "dedicatedserver.cfg");
    [JsonIgnore] public string WhitelistFile => Path.Combine(UserDataDirectory, "ownerswhitelist.txt");
    [JsonIgnore] public string SlotsDirectory => Path.Combine(UserDataDirectory, "Saves", "DedicatedServer", "Multiplayer");

    /// <summary>Parses <see cref="ScheduledRestartTimes"/> ("05:00, 17:30"). Invalid parts are returned in <paramref name="invalid"/>.</summary>
    public List<TimeOnly> ParseRestartTimes(out List<string> invalid)
    {
        var result = new List<TimeOnly>();
        invalid = new List<string>();
        foreach (var part in ScheduledRestartTimes.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TimeOnly.TryParseExact(part, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                result.Add(t);
            else
                invalid.Add(part);
        }
        return result.Distinct().OrderBy(t => t).ToList();
    }

    public AppSettings Clone() =>
        System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(this))!;
}
