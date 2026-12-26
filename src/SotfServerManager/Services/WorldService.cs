using System.Text;
using System.Text.Json.Nodes;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

/// <summary>One world = one save slot folder + (optionally) its own server settings profile.</summary>
public sealed class WorldInfo
{
    public long Slot { get; init; }
    public string FolderPath { get; init; } = "";
    public bool HasSave { get; init; }
    public bool HasProfile { get; init; }
    public bool IsActive { get; init; }
    public string Name { get; init; } = "";
    public string? GameType { get; init; }
    public int? GameDays { get; init; }
    public DateTime? LastPlayed { get; init; }
    public long SizeBytes { get; init; }
    public string? ThumbnailPath { get; init; }
    public string? ServerName { get; init; }
    public string? GameMode { get; init; }

    public string FolderName => Path.GetFileName(FolderPath);
    public string ActiveMark => IsActive ? "▶" : "";
    public string DaysText => GameDays?.ToString() ?? "";
    public string LastPlayedText => LastPlayed?.ToString("yyyy-MM-dd HH:mm") ?? (HasSave ? "" : "not started yet");
    public string SizeText => HasSave ? FileOps.FormatSize(SizeBytes) : "";
}

/// <summary>A save from the normal game client that can be imported as a server world.</summary>
public sealed class GameSaveInfo
{
    public string FolderPath { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Name { get; init; } = "";
    public int? GameDays { get; init; }
    public DateTime LastPlayed { get; init; }
    public string LastPlayedText => LastPlayed.ToString("yyyy-MM-dd HH:mm");
    public string Id => Path.GetFileName(FolderPath);
}

public sealed class WorldProfile
{
    public string Name { get; set; } = "";
    public long Slot { get; set; }
    public JsonObject Config { get; set; } = new();
}

/// <summary>
/// Manages worlds: save slot folders in Saves\DedicatedServer\Multiplayer and their settings profiles.
/// Profiles are stored in &lt;user data&gt;\ManagerWorlds\&lt;slot&gt;.json so they are part of every backup.
/// </summary>
public sealed class WorldService
{
    public static string SlotFolderName(long slot) => slot.ToString("D10");
    static string ProfilesDir(AppSettings s) => Path.Combine(s.UserDataDirectory, "ManagerWorlds");
    static string ProfilePath(AppSettings s, long slot) => Path.Combine(ProfilesDir(s), $"{slot}.json");

    public string SlotPath(AppSettings s, long slot)
    {
        // Prefer an existing folder whose number matches (e.g. "1234567890" or "0000000001").
        if (Directory.Exists(s.SlotsDirectory))
        {
            foreach (var dir in Directory.EnumerateDirectories(s.SlotsDirectory))
                if (long.TryParse(Path.GetFileName(dir), out var n) && n == slot) return dir;
        }
        return Path.Combine(s.SlotsDirectory, SlotFolderName(slot));
    }

    public List<WorldInfo> List(AppSettings s, long? activeSlot)
    {
        var slots = new SortedSet<long>();
        var folders = new Dictionary<long, string>();
        if (Directory.Exists(s.SlotsDirectory))
        {
            foreach (var dir in Directory.EnumerateDirectories(s.SlotsDirectory))
            {
                if (long.TryParse(Path.GetFileName(dir), out var n) && n > 0)
                {
                    slots.Add(n);
                    folders[n] = dir;
                }
            }
        }
        var profiles = LoadProfiles(s);
        foreach (var p in profiles.Keys) slots.Add(p);

        var result = new List<WorldInfo>();
        foreach (var slot in slots)
        {
            folders.TryGetValue(slot, out var folder);
            folder ??= Path.Combine(s.SlotsDirectory, SlotFolderName(slot));
            profiles.TryGetValue(slot, out var profile);
            bool hasSave = Directory.Exists(folder) && SaveFiles.HasSave(folder);
            var (gameName, gameType, days) = hasSave ? ReadGameState(folder) : (null, null, null);

            string name = profile?.Name is { Length: > 0 } pn ? pn
                : gameName ?? ReadNameFile(folder) ?? $"Slot {slot}";

            result.Add(new WorldInfo
            {
                Slot = slot,
                FolderPath = folder,
                HasSave = hasSave,
                HasProfile = profile != null,
                IsActive = slot == activeSlot,
                Name = name,
                GameType = gameType,
                GameDays = days,
                LastPlayed = hasSave ? LastWrite(folder) : null,
                SizeBytes = hasSave ? FileOps.DirectorySize(folder) : 0,
                ThumbnailPath = File.Exists(Path.Combine(folder, "SaveDataThumbnail.png")) ? Path.Combine(folder, "SaveDataThumbnail.png") : null,
                ServerName = JsonHelpers.GetString(profile?.Config["ServerName"]),
                GameMode = JsonHelpers.GetString(profile?.Config["GameMode"]),
            });
        }
        return result;
    }

    public long NextFreeSlot(AppSettings s)
    {
        var used = List(s, null).Select(w => w.Slot).ToHashSet();
        long n = 1;
        while (used.Contains(n)) n++;
        return n;
    }

    public Dictionary<long, WorldProfile> LoadProfiles(AppSettings s)
    {
        var result = new Dictionary<long, WorldProfile>();
        var dir = ProfilesDir(s);
        if (!Directory.Exists(dir)) return result;
        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            try
            {
                var p = ReadProfile(file);
                if (p != null && p.Slot > 0) result[p.Slot] = p;
            }
            catch
            {
                // A broken profile file should not break the list.
            }
        }
        return result;
    }

    public WorldProfile? LoadProfile(AppSettings s, long slot)
    {
        var path = ProfilePath(s, slot);
        return File.Exists(path) ? ReadProfile(path) : null;
    }

    static WorldProfile? ReadProfile(string path)
    {
        if (JsonNode.Parse(File.ReadAllText(path), documentOptions: JsonHelpers.Lenient) is not JsonObject o) return null;
        return new WorldProfile
        {
            Name = JsonHelpers.GetString(o["Name"]) ?? "",
            Slot = JsonHelpers.GetLong(o["Slot"]) ?? 0,
            Config = o["Config"] as JsonObject is { } c ? (JsonObject)c.DeepClone() : new JsonObject(),
        };
    }

    public void SaveProfile(AppSettings s, WorldProfile profile)
    {
        Directory.CreateDirectory(ProfilesDir(s));
        var o = new JsonObject
        {
            ["Name"] = profile.Name,
            ["Slot"] = profile.Slot,
            ["Config"] = profile.Config.DeepClone(),
        };
        File.WriteAllText(ProfilePath(s, profile.Slot), o.ToJsonString(JsonHelpers.Indented), new UTF8Encoding(false));
    }

    public void DeleteProfile(AppSettings s, long slot)
    {
        var path = ProfilePath(s, slot);
        if (File.Exists(path)) File.Delete(path);
    }

    /// <summary>Lists the client game's own saves (SinglePlayer and Multiplayer) for import.</summary>
    public List<GameSaveInfo> ListGameSaves()
    {
        var result = new List<GameSaveInfo>();
        var root = AppPaths.GameSavesDirectory;
        if (!Directory.Exists(root)) return result;
        foreach (var userDir in Directory.EnumerateDirectories(root))
        {
            foreach (var kind in new[] { "SinglePlayer", "Multiplayer" })
            {
                var kindDir = Path.Combine(userDir, kind);
                if (!Directory.Exists(kindDir)) continue;
                foreach (var saveDir in Directory.EnumerateDirectories(kindDir))
                {
                    if (!SaveFiles.HasSave(saveDir)) continue;
                    var (gameName, _, days) = ReadGameState(saveDir);
                    result.Add(new GameSaveInfo
                    {
                        FolderPath = saveDir,
                        Kind = kind,
                        Name = gameName ?? ReadNameFile(saveDir) ?? Path.GetFileName(saveDir),
                        GameDays = days,
                        LastPlayed = LastWrite(saveDir),
                    });
                }
            }
        }
        return result.OrderByDescending(g => g.LastPlayed).ToList();
    }

    /// <summary>Copies a client save into a new server slot. Returns the new slot number.</summary>
    public long ImportGameSave(AppSettings s, GameSaveInfo save)
    {
        long slot = NextFreeSlot(s);
        var target = Path.Combine(s.SlotsDirectory, SlotFolderName(slot));
        FileOps.CopyDirectory(save.FolderPath, target);
        SaveFiles.EnsureZip(target); // dedicated-server saves keep the JSON files in SaveData.zip
        return slot;
    }

    static (string? Name, string? Type, int? Days) ReadGameState(string folder)
    {
        try
        {
            var text = SaveFiles.Read(folder, "GameStateSaveData.json");
            if (text == null) return (null, null, null);
            var gs = JsonHelpers.ParseEmbedded(JsonNode.Parse(text)?["Data"]?["GameState"], "GameState");
            return (JsonHelpers.GetString(gs["GameName"]), JsonHelpers.GetString(gs["GameType"]), (int?)JsonHelpers.GetLong(gs["GameDays"]));
        }
        catch
        {
            return (null, null, null);
        }
    }

    static string? ReadNameFile(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var f = Directory.EnumerateFiles(folder, "*.name").FirstOrDefault();
        return f == null ? null : Path.GetFileNameWithoutExtension(f).Replace('_', ' ').Replace("  ", " ");
    }

    static DateTime LastWrite(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Select(File.GetLastWriteTime).DefaultIfEmpty(Directory.GetLastWriteTime(folder)).Max();
}
