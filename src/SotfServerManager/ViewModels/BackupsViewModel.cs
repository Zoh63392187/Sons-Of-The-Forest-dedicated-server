using System.Collections.ObjectModel;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

public sealed class BackupsViewModel : ObservableObject
{
    readonly MainViewModel _host;
    BackupInfo? _selected;
    string _summary = "";

    public BackupsViewModel(MainViewModel host)
    {
        _host = host;
        RefreshCommand = new RelayCommand(Refresh);
        RestoreCommand = new AsyncRelayCommand(RestoreAsync, () => Selected != null && !_host.IsBusy && _host.State != ServerState.Updating);
        DeleteCommand = new RelayCommand(Delete, () => Selected != null);
        OpenFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(Selected?.FilePath ?? _host.S.BackupDirectory));
    }

    public MainViewModel Host => _host;
    public ObservableCollection<BackupInfo> Items { get; } = new();
    public BackupInfo? Selected { get => _selected; set => Set(ref _selected, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string BackupDirectory => _host.S.BackupDirectory;

    public ICommand RefreshCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public void Refresh()
    {
        var keep = Selected?.FilePath;
        Items.Clear();
        try
        {
            foreach (var b in _host.BackupService.List(_host.S.BackupDirectory)) Items.Add(b);
        }
        catch (Exception ex)
        {
            _host.Log.Error("Backup", $"Could not list backups: {ex.Message}");
        }
        Selected = Items.FirstOrDefault(b => b.FilePath == keep);
        Summary = $"{Items.Count} backup(s), {FileOps.FormatSize(Items.Sum(b => b.SizeBytes))} in total. " +
                  $"Automatic backups beyond the newest {_host.S.BackupRetentionCount} are deleted; manual backups are kept.";
        OnPropertyChanged(nameof(BackupDirectory));
    }

    async Task RestoreAsync()
    {
        var b = Selected;
        if (b == null) return;
        if (!Dialogs.ConfirmWarning(
                $"Restore the backup from {b.CreatedText} ({b.Reason})?\n\n" +
                "This replaces ALL worlds, dedicatedserver.cfg, ownerswhitelist.txt and the world profiles with the content of the backup.\n\n" +
                "A safety backup of the current state is made first."))
            return;

        await _host.RunWithServerStoppedAsync("restore the backup", async () =>
        {
            if (await _host.CreateBackupAsync("pre-restore", interactive: true) == null)
                throw new InvalidOperationException("The safety backup failed, so nothing was restored.");
            await _host.BackupService.RestoreAsync(b.FilePath, _host.S.UserDataDirectory);
            _host.Log.Success("Backup", $"Restored {b.FileName}.");
            _host.ReloadAll();
        }, askFirst: false);
    }

    void Delete()
    {
        var b = Selected;
        if (b == null) return;
        if (!Dialogs.Confirm($"Move the backup '{b.FileName}' to the Recycle Bin?")) return;
        FileOps.MoveToRecycleBin(b.FilePath);
        _host.Log.Info("Backup", $"Moved {b.FileName} to the Recycle Bin.");
        Refresh();
    }
}
