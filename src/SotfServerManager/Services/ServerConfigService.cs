using System.Text;
using System.Text.Json.Nodes;

namespace SotfServerManager.Services;

/// <summary>Reads and writes dedicatedserver.cfg. Unknown keys are kept as they are.</summary>
public sealed class ServerConfigService
{
    /// <summary>Raised after dedicatedserver.cfg was written by this app.</summary>
    public event Action? Saved;

    public JsonObject Load(string path)
    {
        if (!File.Exists(path)) return CreateDefault();
        return JsonNode.Parse(File.ReadAllText(path), documentOptions: JsonHelpers.Lenient) as JsonObject
               ?? throw new InvalidDataException("dedicatedserver.cfg does not contain a JSON object.");
    }

    public void Save(string path, JsonObject config)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, config.ToJsonString(JsonHelpers.Indented), new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
        Saved?.Invoke();
    }

    public long? ReadSaveSlot(string path)
    {
        try { return JsonHelpers.GetLong(Load(path)["SaveSlot"]); }
        catch { return null; }
    }

    public static JsonObject CreateDefault() => new()
    {
        ["IpAddress"] = "0.0.0.0",
        ["GamePort"] = 8766,
        ["QueryPort"] = 27016,
        ["BlobSyncPort"] = 9700,
        ["ServerName"] = "Sons Of The Forest Server (dedicated)",
        ["MaxPlayers"] = 8,
        ["Password"] = "",
        ["LanOnly"] = false,
        ["SaveSlot"] = 1,
        ["SaveMode"] = "Continue",
        ["GameMode"] = "Normal",
        ["SaveInterval"] = 600,
        ["IdleDayCycleSpeed"] = 0.0,
        ["IdleTargetFramerate"] = 5,
        ["ActiveTargetFramerate"] = 60,
        ["LogFilesEnabled"] = false,
        ["TimestampLogFilenames"] = true,
        ["TimestampLogEntries"] = true,
        ["SkipNetworkAccessibilityTest"] = false,
        ["GameSettings"] = new JsonObject(),
        ["CustomGameModeSettings"] = new JsonObject(),
    };
}
