using System.Text.Json;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

public sealed class SettingsService
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public AppSettings Current { get; private set; }
    public string? LoadError { get; }

    public SettingsService()
    {
        AppSettings? loaded = null;
        try
        {
            if (File.Exists(AppPaths.SettingsFile))
                loaded = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), Options);
        }
        catch (Exception ex)
        {
            LoadError = $"Could not read {AppPaths.SettingsFile}: {ex.Message}. Using default settings.";
        }
        Current = loaded ?? new AppSettings();
        ApplyDefaults(Current);
    }

    public static void ApplyDefaults(AppSettings s)
    {
        // Older versions could save the single-file extraction folder (%TEMP%\.net\...) as the server folder.
        if (AppPaths.IsInExtractionFolder(s.ServerDirectory)) s.ServerDirectory = "";
        if (AppPaths.IsInExtractionFolder(s.BackupDirectory)) s.BackupDirectory = "";
        if (string.IsNullOrWhiteSpace(s.ServerDirectory)) s.ServerDirectory = AppPaths.FindServerDirectory();
        if (string.IsNullOrWhiteSpace(s.UserDataDirectory)) s.UserDataDirectory = AppPaths.DefaultUserDataDirectory;
        if (string.IsNullOrWhiteSpace(s.BackupDirectory)) s.BackupDirectory = Path.Combine(s.ServerDirectory, "Backups");
        s.ServerDirectory = Path.TrimEndingDirectorySeparator(s.ServerDirectory.Trim());
        s.UserDataDirectory = Path.TrimEndingDirectorySeparator(s.UserDataDirectory.Trim());
        s.BackupDirectory = Path.TrimEndingDirectorySeparator(s.BackupDirectory.Trim());
        s.StopTimeoutSeconds = Math.Clamp(s.StopTimeoutSeconds, 5, 600);
        s.MaxCrashRestarts = Math.Clamp(s.MaxCrashRestarts, 0, 20);
        s.CrashRestartDelaySeconds = Math.Clamp(s.CrashRestartDelaySeconds, 0, 600);
        s.AutoBackupIntervalMinutes = Math.Clamp(s.AutoBackupIntervalMinutes, 5, 1440);
        s.BackupRetentionCount = Math.Clamp(s.BackupRetentionCount, 1, 1000);
        s.ExtraArguments ??= "";
        s.DiscordWebhookUrl = (s.DiscordWebhookUrl ?? "").Trim();
        s.ScheduledRestartTimes ??= "";
    }

    public void Save(AppSettings settings)
    {
        ApplyDefaults(settings);
        Directory.CreateDirectory(AppPaths.AppDataDirectory);
        File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, Options));
        Current = settings;
    }
}
