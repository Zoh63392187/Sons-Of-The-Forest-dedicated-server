using System.Collections.ObjectModel;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>Editor for ownerswhitelist.txt (server owners can administrate the server from inside the game).</summary>
public sealed class WhitelistViewModel : ObservableObject
{
    readonly MainViewModel _host;
    WhitelistEntry? _selected;
    string _newSteamId = "";
    string _newName = "";
    string _status = "";

    public WhitelistViewModel(MainViewModel host)
    {
        _host = host;
        AddCommand = new RelayCommand(Add, () => !string.IsNullOrWhiteSpace(NewSteamId));
        RemoveCommand = new RelayCommand(Remove, () => Selected != null);
        SaveCommand = new RelayCommand(Save);
        ReloadCommand = new RelayCommand(Load);
        OpenFileCommand = new RelayCommand(() => FileOps.OpenInExplorer(_host.S.WhitelistFile));
    }

    public MainViewModel Host => _host;
    public ObservableCollection<WhitelistEntry> Entries { get; } = new();
    public WhitelistEntry? Selected { get => _selected; set => Set(ref _selected, value); }
    public string NewSteamId { get => _newSteamId; set => Set(ref _newSteamId, value); }
    public string NewName { get => _newName; set => Set(ref _newName, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    public ICommand AddCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand ReloadCommand { get; }
    public ICommand OpenFileCommand { get; }

    public void Load()
    {
        Entries.Clear();
        try
        {
            foreach (var e in _host.WhitelistService.Load(_host.S.WhitelistFile)) Entries.Add(e);
            Status = File.Exists(_host.S.WhitelistFile)
                ? $"{Entries.Count} owner(s) in {_host.S.WhitelistFile}"
                : "ownerswhitelist.txt does not exist yet; saving creates it.";
        }
        catch (Exception ex)
        {
            Status = $"Could not read the file: {ex.Message}";
            _host.Log.Error("Owners", Status);
        }
    }

    void Add()
    {
        var id = NewSteamId.Trim();
        if (!WhitelistService.IsValidSteamId(id))
        {
            Dialogs.Warn("That is not a Steam64 ID. It has 17 digits and starts with 7656119.\n\n" +
                         "Find it in Steam: click your name (top right) → Account details.");
            return;
        }
        if (Entries.Any(e => e.SteamId == id))
        {
            Dialogs.Info("That Steam ID is already in the list.");
            return;
        }
        Entries.Add(new WhitelistEntry { SteamId = id, Name = NewName.Trim(), Enabled = true });
        NewSteamId = "";
        NewName = "";
        Status = "Not saved yet.";
    }

    void Remove()
    {
        if (Selected != null) Entries.Remove(Selected);
        Status = "Not saved yet.";
    }

    void Save()
    {
        var invalid = Entries.Where(e => !WhitelistService.IsValidSteamId(e.SteamId)).Select(e => e.SteamId).ToList();
        if (invalid.Count > 0)
        {
            Dialogs.Warn("These are not valid Steam64 IDs (17 digits, starting with 7656119):\n\n" + string.Join("\n", invalid));
            return;
        }
        _host.WhitelistService.Save(_host.S.WhitelistFile, Entries);
        _host.Log.Success("Owners", $"ownerswhitelist.txt saved ({Entries.Count(e => e.Enabled)} active owner(s)).");
        Load();
        if (_host.IsServerActive)
            Dialogs.Info("Saved. The server reads the owner list when it starts, so restart it for the change to take effect.");
    }
}
