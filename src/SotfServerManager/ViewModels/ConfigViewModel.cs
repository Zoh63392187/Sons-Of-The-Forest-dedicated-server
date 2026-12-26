using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

/// <summary>Form for dedicatedserver.cfg (the active world's server settings).</summary>
public sealed class ConfigViewModel : ObservableObject
{
    readonly MainViewModel _host;
    JsonObject _doc = new();

    string _ipAddress = "", _gamePort = "", _queryPort = "", _blobSyncPort = "", _serverName = "", _maxPlayers = "",
        _password = "", _saveSlot = "", _saveMode = "", _gameMode = "", _saveInterval = "", _idleDayCycleSpeed = "",
        _idleTargetFramerate = "", _activeTargetFramerate = "", _gameSettingsJson = "{}", _customGameModeSettingsJson = "{}",
        _status = "";
    bool _lanOnly, _logFilesEnabled, _timestampLogFilenames, _timestampLogEntries, _skipNetworkAccessibilityTest;

    public ConfigViewModel(MainViewModel host)
    {
        _host = host;
        ReloadCommand = new RelayCommand(Load);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        OpenFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(_host.S.ConfigFile));
    }

    public MainViewModel Host => _host;
    public ICommand ReloadCommand { get; }
    public ICommand SaveCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public IReadOnlyList<string> GameModes { get; } = ["Normal", "Hard", "HardSurvival", "Peaceful", "Creative", "Custom"];
    public IReadOnlyList<string> SaveModes { get; } = ["Continue", "New"];
    public string ConfigPath => _host.S.ConfigFile;

    public string IpAddress { get => _ipAddress; set => Set(ref _ipAddress, value); }
    public string GamePort { get => _gamePort; set => Set(ref _gamePort, value); }
    public string QueryPort { get => _queryPort; set => Set(ref _queryPort, value); }
    public string BlobSyncPort { get => _blobSyncPort; set => Set(ref _blobSyncPort, value); }
    public string ServerName { get => _serverName; set => Set(ref _serverName, value); }
    public string MaxPlayers { get => _maxPlayers; set => Set(ref _maxPlayers, value); }
    public string Password { get => _password; set => Set(ref _password, value); }
    public bool LanOnly { get => _lanOnly; set => Set(ref _lanOnly, value); }
    public string SaveSlot { get => _saveSlot; set => Set(ref _saveSlot, value); }
    public string SaveMode { get => _saveMode; set => Set(ref _saveMode, value); }
    public string GameMode { get => _gameMode; set => Set(ref _gameMode, value); }
    public string SaveInterval { get => _saveInterval; set => Set(ref _saveInterval, value); }
    public string IdleDayCycleSpeed { get => _idleDayCycleSpeed; set => Set(ref _idleDayCycleSpeed, value); }
    public string IdleTargetFramerate { get => _idleTargetFramerate; set => Set(ref _idleTargetFramerate, value); }
    public string ActiveTargetFramerate { get => _activeTargetFramerate; set => Set(ref _activeTargetFramerate, value); }
    public bool LogFilesEnabled { get => _logFilesEnabled; set => Set(ref _logFilesEnabled, value); }
    public bool TimestampLogFilenames { get => _timestampLogFilenames; set => Set(ref _timestampLogFilenames, value); }
    public bool TimestampLogEntries { get => _timestampLogEntries; set => Set(ref _timestampLogEntries, value); }
    public bool SkipNetworkAccessibilityTest { get => _skipNetworkAccessibilityTest; set => Set(ref _skipNetworkAccessibilityTest, value); }
    public string GameSettingsJson { get => _gameSettingsJson; set => Set(ref _gameSettingsJson, value); }
    public string CustomGameModeSettingsJson { get => _customGameModeSettingsJson; set => Set(ref _customGameModeSettingsJson, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>Ports as currently saved (for the network tab).</summary>
    public IEnumerable<(string Name, int Port)> SavedPorts()
    {
        foreach (var (name, key, def) in new[] { ("Game port", "GamePort", 8766), ("Query port", "QueryPort", 27016), ("Blob sync port", "BlobSyncPort", 9700) })
            yield return (name, (int)(JsonHelpers.GetLong(_doc[key]) ?? def));
    }

    public void Load()
    {
        var path = _host.S.ConfigFile;
        try
        {
            _doc = _host.ConfigService.Load(path);
            Status = File.Exists(path)
                ? $"Loaded {File.GetLastWriteTime(path):yyyy-MM-dd HH:mm:ss}"
                : "The file does not exist yet – showing default values. Saving creates it.";
        }
        catch (Exception ex)
        {
            _doc = ServerConfigService.CreateDefault();
            Status = $"Could not read the file: {ex.Message}";
            _host.Log.Error("Config", Status);
        }

        IpAddress = Str("IpAddress");
        GamePort = Str("GamePort");
        QueryPort = Str("QueryPort");
        BlobSyncPort = Str("BlobSyncPort");
        ServerName = Str("ServerName");
        MaxPlayers = Str("MaxPlayers");
        Password = Str("Password");
        LanOnly = JsonHelpers.GetBool(_doc["LanOnly"]) ?? false;
        SaveSlot = Str("SaveSlot");
        SaveMode = Str("SaveMode");
        GameMode = Str("GameMode");
        SaveInterval = Str("SaveInterval");
        IdleDayCycleSpeed = Str("IdleDayCycleSpeed");
        IdleTargetFramerate = Str("IdleTargetFramerate");
        ActiveTargetFramerate = Str("ActiveTargetFramerate");
        LogFilesEnabled = JsonHelpers.GetBool(_doc["LogFilesEnabled"]) ?? false;
        TimestampLogFilenames = JsonHelpers.GetBool(_doc["TimestampLogFilenames"]) ?? true;
        TimestampLogEntries = JsonHelpers.GetBool(_doc["TimestampLogEntries"]) ?? true;
        SkipNetworkAccessibilityTest = JsonHelpers.GetBool(_doc["SkipNetworkAccessibilityTest"]) ?? false;
        GameSettingsJson = Pretty(_doc["GameSettings"]);
        CustomGameModeSettingsJson = Pretty(_doc["CustomGameModeSettings"]);
        OnPropertyChanged(nameof(ConfigPath));
        _host.RaiseStatus();
    }

    string Str(string key) => JsonHelpers.GetString(_doc[key]) ?? "";

    static string Pretty(JsonNode? node) => node is JsonObject o && o.Count > 0 ? o.ToJsonString(JsonHelpers.Indented) : "{}";

    async Task SaveAsync()
    {
        var errors = new List<string>();
        var inv = CultureInfo.InvariantCulture;

        int Int(string label, string text, int min, int max)
        {
            if (int.TryParse(text.Trim(), NumberStyles.Integer, inv, out var v) && v >= min && v <= max) return v;
            errors.Add($"{label} must be a whole number from {min} to {max}.");
            return min;
        }

        JsonObject Obj(string label, string text)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
                return JsonNode.Parse(text, documentOptions: JsonHelpers.Lenient) as JsonObject ?? throw new FormatException();
            }
            catch
            {
                errors.Add($"{label} must be a JSON object, e.g. {{ }} or {{ \"Key\": value }}.");
                return new JsonObject();
            }
        }

        if (!IPAddress.TryParse(IpAddress.Trim(), out _)) errors.Add("IP address must be a valid IP (use 0.0.0.0 for all network cards).");
        int gamePort = Int("Game port", GamePort, 1, 65535);
        int queryPort = Int("Query port", QueryPort, 1, 65535);
        int blobPort = Int("Blob sync port", BlobSyncPort, 1, 65535);
        if (new[] { gamePort, queryPort, blobPort }.Distinct().Count() < 3) errors.Add("The three ports must be different.");
        if (string.IsNullOrWhiteSpace(ServerName)) errors.Add("Server name must not be empty.");
        int maxPlayers = Int("Max players", MaxPlayers, 1, 8);
        long saveSlot = 0;
        if (!long.TryParse(SaveSlot.Trim(), NumberStyles.Integer, inv, out saveSlot) || saveSlot < 1 || saveSlot > int.MaxValue)
            errors.Add("Save slot must be a positive whole number.");
        if (string.IsNullOrWhiteSpace(SaveMode)) errors.Add("Save mode must be set.");
        if (string.IsNullOrWhiteSpace(GameMode)) errors.Add("Game mode must be set.");
        int saveInterval = Int("Save interval", SaveInterval, 30, 86400);
        if (!double.TryParse(IdleDayCycleSpeed.Trim().Replace(',', '.'), NumberStyles.Float, inv, out var idleSpeed) || idleSpeed < 0)
            errors.Add("Idle day cycle speed must be a number of 0 or more.");
        int idleFps = Int("Idle target framerate", IdleTargetFramerate, 1, 240);
        int activeFps = Int("Active target framerate", ActiveTargetFramerate, 1, 240);
        var gameSettings = Obj("Game settings", GameSettingsJson);
        var customSettings = Obj("Custom game mode settings", CustomGameModeSettingsJson);

        if (errors.Count > 0)
        {
            Dialogs.Warn("Please fix the following:\n\n• " + string.Join("\n• ", errors));
            return;
        }

        if (SaveMode.Trim().Equals("New", StringComparison.OrdinalIgnoreCase) &&
            SaveFiles.HasSave(_host.WorldService.SlotPath(_host.S, saveSlot)) &&
            !Dialogs.ConfirmWarning($"Save mode 'New' starts a brand new world in slot {saveSlot}, which already contains a saved world.\n\n" +
                                    "That world will be replaced when the server starts. Make a backup first if you want to keep it.\n\nSave anyway?"))
            return;

        _doc["IpAddress"] = IpAddress.Trim();
        _doc["GamePort"] = gamePort;
        _doc["QueryPort"] = queryPort;
        _doc["BlobSyncPort"] = blobPort;
        _doc["ServerName"] = ServerName.Trim();
        _doc["MaxPlayers"] = maxPlayers;
        _doc["Password"] = Password;
        _doc["LanOnly"] = LanOnly;
        _doc["SaveSlot"] = saveSlot;
        _doc["SaveMode"] = SaveMode.Trim();
        _doc["GameMode"] = GameMode.Trim();
        _doc["SaveInterval"] = saveInterval;
        _doc["IdleDayCycleSpeed"] = idleSpeed;
        _doc["IdleTargetFramerate"] = idleFps;
        _doc["ActiveTargetFramerate"] = activeFps;
        _doc["LogFilesEnabled"] = LogFilesEnabled;
        _doc["TimestampLogFilenames"] = TimestampLogFilenames;
        _doc["TimestampLogEntries"] = TimestampLogEntries;
        _doc["SkipNetworkAccessibilityTest"] = SkipNetworkAccessibilityTest;
        _doc["GameSettings"] = gameSettings;
        _doc["CustomGameModeSettings"] = customSettings;

        _host.ConfigService.Save(_host.S.ConfigFile, _doc);
        _host.Log.Success("Config", "dedicatedserver.cfg saved (previous version kept as dedicatedserver.cfg.bak).");
        Load();
        _host.Worlds.Refresh();
        _host.Network.Refresh();

        if (_host.State == ServerState.Running &&
            Dialogs.Confirm("Saved. The server reads its settings at startup.\n\nRestart the server now to apply the changes?"))
        {
            await _host.RunWithServerStoppedAsync("apply the new settings", () => Task.CompletedTask, askFirst: false);
        }
    }
}
