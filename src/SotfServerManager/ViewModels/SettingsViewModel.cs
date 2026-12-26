using System.Windows.Input;
using Microsoft.Win32;
using SotfServerManager.Infrastructure;
using SotfServerManager.Models;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>Edits a copy of the app settings; nothing changes until Save.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    readonly MainViewModel _host;
    AppSettings _edit;

    public SettingsViewModel(MainViewModel host)
    {
        _host = host;
        _edit = host.SettingsService.Current.Clone();
        SaveCommand = new RelayCommand(Save);
        RevertCommand = new RelayCommand(() => Edit = _host.SettingsService.Current.Clone());
        BrowseServerDirCommand = new RelayCommand(() => Browse(p => Edit.ServerDirectory = p, Edit.ServerDirectory));
        BrowseUserDataDirCommand = new RelayCommand(() => Browse(p => Edit.UserDataDirectory = p, Edit.UserDataDirectory));
        BrowseBackupDirCommand = new RelayCommand(() => Browse(p => Edit.BackupDirectory = p, Edit.BackupDirectory));
        TestDiscordCommand = new AsyncRelayCommand(TestDiscordAsync, () => !string.IsNullOrWhiteSpace(Edit.DiscordWebhookUrl));
        OpenAppDataCommand = new RelayCommand(() => FileOps.OpenInExplorer(AppPaths.AppDataDirectory));
    }

    public AppSettings Edit
    {
        get => _edit;
        private set { _edit = value; OnPropertyChanged(); }
    }

    public string SettingsFile => AppPaths.SettingsFile;

    public ICommand SaveCommand { get; }
    public ICommand RevertCommand { get; }
    public ICommand BrowseServerDirCommand { get; }
    public ICommand BrowseUserDataDirCommand { get; }
    public ICommand BrowseBackupDirCommand { get; }
    public ICommand TestDiscordCommand { get; }
    public ICommand OpenAppDataCommand { get; }

    void Browse(Action<string> apply, string current)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = Directory.Exists(current) ? current : "" };
        if (dialog.ShowDialog() != true) return;
        apply(dialog.FolderName);
        OnPropertyChanged(nameof(Edit)); // re-read all bindings through Edit
    }

    void Save()
    {
        var problems = new List<string>();
        if (!File.Exists(Path.Combine(Edit.ServerDirectory, Constants.ServerExeName)))
            problems.Add($"{Constants.ServerExeName} is not in the server folder.");
        if (Edit.ScheduledRestartEnabled)
        {
            var times = Edit.ParseRestartTimes(out var invalid);
            if (invalid.Count > 0) problems.Add($"Invalid restart time(s): {string.Join(", ", invalid)} (use HH:mm, e.g. 05:00).");
            if (times.Count == 0) problems.Add("Scheduled restarts are on, but no restart time is set.");
        }
        if (Edit.DiscordEnabled && !DiscordNotifier.IsValidWebhookUrl(Edit.DiscordWebhookUrl))
            problems.Add("The Discord webhook URL must look like https://discord.com/api/webhooks/...");

        if (problems.Count > 0 &&
            !Dialogs.ConfirmWarning("Please check:\n\n• " + string.Join("\n• ", problems) + "\n\nSave anyway?"))
            return;

        bool pathsChanged = Edit.ServerDirectory != _host.S.ServerDirectory || Edit.UserDataDirectory != _host.S.UserDataDirectory;
        if (pathsChanged && _host.IsServerActive)
        {
            Dialogs.Warn("Stop the server before changing the server or data folder.");
            return;
        }

        _host.SettingsService.Save(Edit);
        Edit = _host.SettingsService.Current.Clone();
        _host.Log.Success("Manager", "Settings saved.");
        _host.ReloadAll();
    }

    async Task TestDiscordAsync()
    {
        if (await _host.Discord.SendAsync(Edit.DiscordWebhookUrl, "✅ Test message from SOTF Server Manager."))
            Dialogs.Info("The test message was sent. Check your Discord channel.");
        else
            Dialogs.Warn("The test message could not be sent. See the Console tab for details.");
    }
}
