using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>
/// Worlds: every save slot with its own server settings. Switching world stores the current
/// dedicatedserver.cfg in the old world's profile and writes the new world's settings.
/// Also: import from the game client, delete, rename, and reviving and tuning Kelvin/Virginia.
/// </summary>
public sealed class WorldsViewModel : ObservableObject
{
    readonly MainViewModel _host;
    WorldInfo? _selected;
    GameSaveInfo? _selectedGameSave;
    CompanionStatus? _kelvin, _virginia;
    string _companionNote = "";
    string _renameText = "";
    string _newWorldName = "";
    string _newWorldGameMode = "Normal";

    public WorldsViewModel(MainViewModel host)
    {
        _host = host;
        RefreshCommand = new RelayCommand(Refresh);
        SwitchCommand = new AsyncRelayCommand(SwitchAsync, () => Selected is { IsActive: false } && !_host.IsBusy && _host.State != ServerState.Updating);
        RenameCommand = new RelayCommand(Rename, () => Selected != null && !string.IsNullOrWhiteSpace(RenameText));
        DeleteCommand = new AsyncRelayCommand(DeleteAsync, () => Selected is { IsActive: false } && !_host.IsBusy);
        OpenFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(Selected?.FolderPath ?? _host.S.SlotsDirectory));
        CreateWorldCommand = new AsyncRelayCommand(CreateWorldAsync, () => !string.IsNullOrWhiteSpace(NewWorldName) && !_host.IsBusy);
        RefreshGameSavesCommand = new RelayCommand(RefreshGameSaves);
        ImportCommand = new AsyncRelayCommand(ImportAsync, () => SelectedGameSave != null && !_host.IsBusy);
        ReviveKelvinCommand = new AsyncRelayCommand(() => ReviveAsync(Constants.KelvinTypeId), CanRevive);
        ReviveVirginiaCommand = new AsyncRelayCommand(() => ReviveAsync(Constants.VirginiaTypeId), CanRevive);
        ReviveBothCommand = new AsyncRelayCommand(() => ReviveAsync(Constants.KelvinTypeId, Constants.VirginiaTypeId), CanRevive);

        CompanionRows = CompanionSettings.All
            .Select((s, i) => new CompanionSettingRow(s, i == 0 || CompanionSettings.All[i - 1].Group != s.Group)).ToList();
        ApplyCompanionsCommand = new AsyncRelayCommand(ApplyCompanionsAsync, () => CanRevive() && CompanionCells.Any(c => c.IsChanged));
        ReloadCompanionsCommand = new RelayCommand(LoadCompanions, () => Selected != null);
        LoyalPresetCommand = new RelayCommand(() => Fill(s => (s.Target, s.Field) switch
        {
            ("Player", "Sentiment") => 100,
            ("Player", _) => 0,
            (not null, "Fear") => 0,
            _ => null,
        }), () => CompanionCells.Any(c => c.IsEnabled));
        NeedsPresetCommand = new RelayCommand(() => Fill(s => s.Target == null ? 100 : null), () => CompanionCells.Any(c => c.IsEnabled));
    }

    public IReadOnlyList<CompanionSettingRow> CompanionRows { get; }
    IEnumerable<CompanionCell> CompanionCells => CompanionRows.SelectMany(r => r.Cells);
    public ICommand ApplyCompanionsCommand { get; }
    public ICommand ReloadCompanionsCommand { get; }
    public ICommand LoyalPresetCommand { get; }
    public ICommand NeedsPresetCommand { get; }

    /// <summary>Fills in values in the table (nothing is saved until Apply). The function returns null for settings to leave alone.</summary>
    void Fill(Func<CompanionSetting, int?> valueOf)
    {
        foreach (var row in CompanionRows)
            if (valueOf(row.Setting) is { } value)
                foreach (var cell in row.Cells.Where(c => c.IsEnabled))
                    cell.Text = value.ToString();
    }

    public MainViewModel Host => _host;
    public ObservableCollection<WorldInfo> Worlds { get; } = new();
    public ObservableCollection<GameSaveInfo> GameSaves { get; } = new();
    public IReadOnlyList<string> GameModes => _host.Config.GameModes;

    public ICommand RefreshCommand { get; }
    public ICommand SwitchCommand { get; }
    public ICommand RenameCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand CreateWorldCommand { get; }
    public ICommand RefreshGameSavesCommand { get; }
    public ICommand ImportCommand { get; }
    public ICommand ReviveKelvinCommand { get; }
    public ICommand ReviveVirginiaCommand { get; }
    public ICommand ReviveBothCommand { get; }

    public WorldInfo? ActiveWorld => Worlds.FirstOrDefault(w => w.IsActive);

    public WorldInfo? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            RenameText = value?.Name ?? "";
            LoadCompanions();
        }
    }

    public GameSaveInfo? SelectedGameSave { get => _selectedGameSave; set => Set(ref _selectedGameSave, value); }
    public CompanionStatus? Kelvin { get => _kelvin; private set => Set(ref _kelvin, value); }
    public CompanionStatus? Virginia { get => _virginia; private set => Set(ref _virginia, value); }
    public string CompanionNote { get => _companionNote; private set => Set(ref _companionNote, value); }
    public string RenameText { get => _renameText; set => Set(ref _renameText, value); }
    public string NewWorldName { get => _newWorldName; set => Set(ref _newWorldName, value); }
    public string NewWorldGameMode { get => _newWorldGameMode; set => Set(ref _newWorldGameMode, value); }

    bool CanRevive() => Selected is { HasSave: true } && !_host.IsBusy && _host.State != ServerState.Updating;

    public void Refresh()
    {
        var keep = Selected?.Slot;
        Worlds.Clear();
        try
        {
            var active = _host.ConfigService.ReadSaveSlot(_host.S.ConfigFile);
            foreach (var w in _host.WorldService.List(_host.S, active)) Worlds.Add(w);
        }
        catch (Exception ex)
        {
            _host.Log.Error("Worlds", $"Could not list worlds: {ex.Message}");
        }
        Selected = Worlds.FirstOrDefault(w => w.Slot == keep) ?? ActiveWorld ?? Worlds.FirstOrDefault();
        LoadCompanions();
        OnPropertyChanged(nameof(ActiveWorld));
        _host.RaiseStatus();
        if (GameSaves.Count == 0) RefreshGameSaves();
    }

    void RefreshGameSaves()
    {
        GameSaves.Clear();
        try
        {
            foreach (var g in _host.WorldService.ListGameSaves()) GameSaves.Add(g);
        }
        catch (Exception ex)
        {
            _host.Log.Warn("Worlds", $"Could not list the game's own saves: {ex.Message}");
        }
    }

    void LoadCompanions()
    {
        Kelvin = Virginia = null;
        foreach (var cell in CompanionCells) cell.Load(null);
        if (Selected is not { HasSave: true } w)
        {
            CompanionNote = Selected == null ? "" : "This world has not been saved yet.";
            return;
        }
        try
        {
            var list = _host.CompanionService.ReadStatus(w.FolderPath);
            Kelvin = list.First(c => c.TypeId == Constants.KelvinTypeId);
            Virginia = list.First(c => c.TypeId == Constants.VirginiaTypeId);
            // A dead or missing companion must be revived first.
            var kelvin = Kelvin.LooksDead ? null : CompanionSettings.Read(w.FolderPath, Constants.KelvinTypeId);
            var virginia = Virginia.LooksDead ? null : CompanionSettings.Read(w.FolderPath, Constants.VirginiaTypeId);
            foreach (var row in CompanionRows)
            {
                row.Kelvin.Load(kelvin?[row.Setting]);
                row.Virginia.Load(virginia?[row.Setting]);
            }
            CompanionNote = w.IsActive && _host.IsServerActive
                ? "Shown as of the last save. The server keeps the live state in memory."
                : "";
        }
        catch (Exception ex)
        {
            CompanionNote = $"Could not read the save: {ex.Message}";
        }
    }

    async Task SwitchAsync()
    {
        var target = Selected;
        if (target == null) return;
        var s = _host.S;

        var message = $"Switch to world '{target.Name}' (slot {target.Slot})?" +
                      (target.HasProfile ? "\n\nThe world's own server settings (name, password, game mode …) will be used." : "\n\nThe current server settings will be used for it.") +
                      (_host.IsServerActive ? "\n\nThe server will be stopped and started again with the new world." : "");
        if (!Dialogs.Confirm(message)) return;

        await _host.RunWithServerStoppedAsync("switch world", () =>
        {
            var current = _host.ConfigService.Load(s.ConfigFile);
            // The current cfg is already stored in its world's profile on every save; make sure it is now.
            if (JsonHelpers.GetLong(current["SaveSlot"]) is { } oldSlot)
            {
                var oldProfile = _host.WorldService.LoadProfile(s, oldSlot) ?? new WorldProfile
                {
                    Slot = oldSlot,
                    Name = Worlds.FirstOrDefault(w => w.Slot == oldSlot)?.Name ?? $"Slot {oldSlot}",
                };
                oldProfile.Config = (JsonObject)current.DeepClone();
                _host.WorldService.SaveProfile(s, oldProfile);
            }

            var profile = _host.WorldService.LoadProfile(s, target.Slot);
            var cfg = profile?.Config is { Count: > 0 } pc ? (JsonObject)pc.DeepClone() : (JsonObject)current.DeepClone();
            cfg["SaveSlot"] = target.Slot;
            // Never replace an existing save by switching; a world without a save starts fresh.
            cfg["SaveMode"] = target.HasSave ? "Continue" : "New";
            _host.ConfigService.Save(s.ConfigFile, cfg);
            _host.Log.Success("Worlds", $"Active world is now '{target.Name}' (slot {target.Slot}, SaveMode {cfg["SaveMode"]}).");
            _host.Config.Load();
            Refresh();
            return Task.CompletedTask;
        }, askFirst: false);
    }

    void Rename()
    {
        var w = Selected;
        if (w == null) return;
        var profile = _host.WorldService.LoadProfile(_host.S, w.Slot);
        if (profile == null)
        {
            JsonObject cfg;
            if (w.IsActive) cfg = _host.ConfigService.Load(_host.S.ConfigFile);
            else
            {
                cfg = _host.ConfigService.Load(_host.S.ConfigFile);
                cfg["SaveSlot"] = w.Slot;
                cfg["SaveMode"] = w.HasSave ? "Continue" : "New";
            }
            profile = new WorldProfile { Slot = w.Slot, Config = cfg };
        }
        profile.Name = RenameText.Trim();
        _host.WorldService.SaveProfile(_host.S, profile);
        _host.Log.Info("Worlds", $"Slot {w.Slot} renamed to '{profile.Name}'.");
        Refresh();
    }

    async Task CreateWorldAsync()
    {
        var s = _host.S;
        long slot = _host.WorldService.NextFreeSlot(s);
        var cfg = _host.ConfigService.Load(s.ConfigFile);
        cfg["SaveSlot"] = slot;
        cfg["SaveMode"] = "New";
        cfg["GameMode"] = string.IsNullOrWhiteSpace(NewWorldGameMode) ? "Normal" : NewWorldGameMode.Trim();
        var profile = new WorldProfile { Name = NewWorldName.Trim(), Slot = slot, Config = cfg };
        _host.WorldService.SaveProfile(s, profile);
        _host.Log.Success("Worlds", $"Created world '{profile.Name}' in slot {slot} ({cfg["GameMode"]}). It is generated the first time the server starts with it.");
        NewWorldName = "";
        Refresh();
        Selected = Worlds.FirstOrDefault(w => w.Slot == slot);
        if (Selected != null && Dialogs.Confirm($"World '{profile.Name}' was created.\n\nSwitch to it now?"))
            await SwitchAsync();
    }

    async Task DeleteAsync()
    {
        var w = Selected;
        if (w == null || w.IsActive) return;
        if (!Dialogs.ConfirmWarning($"Delete world '{w.Name}' (slot {w.Slot})?\n\nA backup is made first, and the folder is moved to the Recycle Bin."))
            return;
        if (w.HasSave && await _host.CreateBackupAsync("pre-delete", interactive: true) == null) return;
        if (Directory.Exists(w.FolderPath)) FileOps.MoveToRecycleBin(w.FolderPath);
        _host.WorldService.DeleteProfile(_host.S, w.Slot);
        _host.Log.Info("Worlds", $"World '{w.Name}' (slot {w.Slot}) moved to the Recycle Bin.");
        Selected = null;
        Refresh();
    }

    async Task ImportAsync()
    {
        var g = SelectedGameSave;
        if (g == null) return;
        if (!Dialogs.Confirm($"Import '{g.Name}' ({g.Kind}, id {g.Id}) as a new server world?\n\n" +
                             "The save is copied; the original is not changed. Note: players' own inventories are stored per player " +
                             "and may not carry over to the server."))
            return;
        long slot = await Task.Run(() => _host.WorldService.ImportGameSave(_host.S, g));
        var cfg = _host.ConfigService.Load(_host.S.ConfigFile);
        cfg["SaveSlot"] = slot;
        cfg["SaveMode"] = "Continue";
        _host.WorldService.SaveProfile(_host.S, new WorldProfile { Name = g.Name, Slot = slot, Config = cfg });
        _host.Log.Success("Worlds", $"Imported '{g.Name}' as slot {slot}.");
        Refresh();
        Selected = Worlds.FirstOrDefault(w => w.Slot == slot);
        if (Selected != null && Dialogs.Confirm($"'{g.Name}' was imported as slot {slot}.\n\nSwitch to it now?"))
            await SwitchAsync();
    }

    Task ReviveAsync(params int[] typeIds) => EditCompanionsAsync(
        w => $"Revive {string.Join(" and ", typeIds.Select(CompanionService.NameOf))} in world '{w.Name}' (slot {w.Slot})?",
        "pre-revive", "revive companions", folder => _host.CompanionService.Revive(folder, typeIds));

    Task ApplyCompanionsAsync()
    {
        // Collected now: the table is reloaded from the save while the server stops.
        var changes = CompanionCells.Select(c => c.GetChange()).OfType<CompanionChange>().ToList();
        return EditCompanionsAsync(
            w => $"Change {changes.Count} companion setting(s) in world '{w.Name}' (slot {w.Slot})?",
            "pre-companions", "change companion settings", folder => CompanionSettings.Apply(folder, changes));
    }

    /// <summary>Asks, makes a backup, stops the server if it runs this world, changes the save and starts the server again.</summary>
    async Task EditCompanionsAsync(Func<WorldInfo, string> question, string backupReason, string description, Func<string, List<string>> edit)
    {
        var w = Selected;
        if (w == null) return;
        bool wasRunning = _host.IsServerActive;
        bool affectsRunningWorld = w.IsActive && wasRunning;

        if (!Dialogs.Confirm(question(w) + "\n\n" +
                             "A backup is made first. " +
                             (affectsRunningWorld
                                 ? "The server is stopped while the save is changed and started again afterwards (needed for the change to take effect)."
                                 : "The change takes effect the next time the server loads this world.")))
            return;

        var changes = new List<string>();
        async Task Work()
        {
            if (await _host.CreateBackupAsync(backupReason, interactive: true) == null)
                throw new InvalidOperationException("The backup failed, so the save was not changed.");
            changes = await Task.Run(() => edit(w.FolderPath));
            foreach (var c in changes) _host.Log.Success("Companions", c);
        }

        if (affectsRunningWorld)
            await _host.RunWithServerStoppedAsync(description, Work, askFirst: false);
        else
            await Work();

        LoadCompanions();
        var summary = string.Join("\n", changes.Select(c => "• " + c));
        if (w.IsActive && _host.State == ServerState.Stopped)
        {
            if (Dialogs.Confirm($"{summary}\n\nStart the server now?"))
                await _host.StartServerAsync();
        }
        else
        {
            Dialogs.Info(summary);
        }
    }
}
