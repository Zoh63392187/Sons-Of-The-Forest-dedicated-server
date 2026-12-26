using System.Text.Json.Nodes;

namespace SotfServerManager.Services;

public sealed record CompanionStatus(string Name, int TypeId, bool Present, int? State, double? Health, bool DeadFlag, long PlayerKilled)
{
    /// <summary>State 2 = alive and active (community findings). Other values, health 0/NaN, a dead flag or a missing actor mean trouble.</summary>
    public bool LooksDead => !Present || DeadFlag || State is not 2 || Health is null || double.IsNaN(Health.Value) || Health <= 0;

    public string StatusText
    {
        get
        {
            if (!Present) return "Missing from the save (dead or never spawned)";
            var health = Health is { } h && !double.IsNaN(h) ? $"{h:0}" : "invalid";
            var basic = $"state {State?.ToString() ?? "?"}, health {health}";
            if (DeadFlag) return $"Dead (dead flag set, {basic})";
            return LooksDead ? $"Dead or broken ({basic})" : $"Alive ({basic})";
        }
    }
}

/// <summary>
/// Reads and repairs Kelvin (TypeId 9) and Virginia (TypeId 10) in a save.
/// Method (community guides, verified against the file layout of this server's saves):
///  - SaveData.json → Data.VailWorldSim (embedded JSON) → Actors[TypeId]: State = 2, Stats.Health = 100.
///    If Virginia is missing she is re-created from Kelvin's entry (and vice versa).
///  - SaveData.json → VailWorldSim.KillStatsList[TypeId]: PlayerKilled = 0, KilledOnDay = {}.
///  - GameStateSaveData.json → Data.GameState (embedded JSON): IsRobbyDead / IsVirginiaDead = false (only if present).
/// The server must be stopped while the save is changed, and started again for it to take effect.
/// </summary>
public sealed class CompanionService
{
    public static string NameOf(int typeId) => typeId == Constants.KelvinTypeId ? "Kelvin" : "Virginia";
    static string DeadFlagOf(int typeId) => typeId == Constants.KelvinTypeId ? "IsRobbyDead" : "IsVirginiaDead";

    public List<CompanionStatus> ReadStatus(string slotDir)
    {
        var saveText = SaveFiles.Read(slotDir, "SaveData.json")
                       ?? throw new FileNotFoundException("This slot has no SaveData.json (the world has not been saved yet).");
        var save = JsonNode.Parse(saveText)!.AsObject();
        var world = JsonHelpers.ParseEmbedded(save["Data"]?["VailWorldSim"], "VailWorldSim");
        var gameState = ReadGameState(slotDir);

        var result = new List<CompanionStatus>();
        foreach (var typeId in new[] { Constants.KelvinTypeId, Constants.VirginiaTypeId })
        {
            var actor = FindByType(world["Actors"] as JsonArray, typeId);
            var kills = FindByType(world["KillStatsList"] as JsonArray, typeId);
            bool deadFlag = gameState != null && JsonHelpers.GetBool(gameState[DeadFlagOf(typeId)]) == true;
            result.Add(new CompanionStatus(
                NameOf(typeId),
                typeId,
                actor != null,
                actor == null ? null : (int?)JsonHelpers.GetLong(actor["State"]),
                actor == null ? null : JsonHelpers.GetDouble(actor["Stats"]?["Health"]),
                deadFlag,
                JsonHelpers.GetLong(kills?["PlayerKilled"]) ?? 0));
        }
        return result;
    }

    /// <summary>Revives the given companions. Returns a description of every change.</summary>
    public List<string> Revive(string slotDir, IReadOnlyCollection<int> typeIds)
    {
        var changes = new List<string>();

        // --- SaveData.json ---
        var saveText = SaveFiles.Read(slotDir, "SaveData.json")
                       ?? throw new FileNotFoundException("This slot has no SaveData.json (the world has not been saved yet).");
        var save = JsonNode.Parse(saveText)!.AsObject();
        var data = save["Data"]?.AsObject() ?? throw new InvalidDataException("SaveData.json has no 'Data' object.");
        var world = JsonHelpers.ParseEmbedded(data["VailWorldSim"], "VailWorldSim");
        var actors = world["Actors"] as JsonArray ?? throw new InvalidDataException("VailWorldSim has no 'Actors' list.");

        foreach (var typeId in typeIds)
        {
            var name = NameOf(typeId);
            var actor = FindByType(actors, typeId);
            if (actor == null)
            {
                int otherType = typeId == Constants.KelvinTypeId ? Constants.VirginiaTypeId : Constants.KelvinTypeId;
                var template = FindByType(actors, otherType)
                               ?? throw new InvalidDataException($"{name} is missing from the save and there is no {NameOf(otherType)} entry to copy from.");
                actor = template.DeepClone().AsObject();
                actor["TypeId"] = typeId;
                actor["UniqueId"] = NextUniqueId(actors);
                actor.Remove("EquippedItems");
                actor.Remove("SpawnerId");
                if (actor["Position"] is JsonObject pos && JsonHelpers.GetDouble(pos["x"]) is { } x)
                    pos["x"] = x + 2.0; // don't spawn exactly on top of the other companion
                actors.Add(actor);
                changes.Add($"{name}: re-created from {NameOf(otherType)}'s entry.");
            }

            if (JsonHelpers.GetLong(actor["State"]) != 2)
            {
                changes.Add($"{name}: State {actor["State"]?.ToJsonString() ?? "missing"} → 2.");
                actor["State"] = 2;
            }
            if (actor["Stats"] is not JsonObject stats)
            {
                stats = new JsonObject();
                actor["Stats"] = stats;
            }
            var health = JsonHelpers.GetDouble(stats["Health"]);
            if (health is null || double.IsNaN(health.Value) || health < 100)
            {
                changes.Add($"{name}: Health {stats["Health"]?.ToJsonString() ?? "missing"} → 100.");
                stats["Health"] = 100.0;
            }

            if (FindByType(world["KillStatsList"] as JsonArray, typeId) is { } kills &&
                (JsonHelpers.GetLong(kills["PlayerKilled"]) ?? 0) != 0)
            {
                changes.Add($"{name}: kill counter {kills["PlayerKilled"]!.ToJsonString()} → 0.");
                kills["PlayerKilled"] = 0;
                kills["KilledOnDay"] = new JsonObject();
            }
        }

        data["VailWorldSim"] = world.ToJsonString(JsonHelpers.Compact);
        SaveFiles.Write(slotDir, "SaveData.json", save.ToJsonString(JsonHelpers.Compact));

        // --- GameStateSaveData.json ---
        var gsText = SaveFiles.Read(slotDir, "GameStateSaveData.json");
        if (gsText != null)
        {
            var gsDoc = JsonNode.Parse(gsText)!.AsObject();
            var gsData = gsDoc["Data"]?.AsObject();
            if (gsData?["GameState"] != null)
            {
                var gameState = JsonHelpers.ParseEmbedded(gsData["GameState"], "GameState");
                bool changed = false;
                foreach (var typeId in typeIds)
                {
                    var flag = DeadFlagOf(typeId);
                    if (JsonHelpers.GetBool(gameState[flag]) == true)
                    {
                        gameState[flag] = false;
                        changes.Add($"{NameOf(typeId)}: {flag} true → false.");
                        changed = true;
                    }
                }
                if (changed)
                {
                    gsData["GameState"] = gameState.ToJsonString(JsonHelpers.Compact);
                    SaveFiles.Write(slotDir, "GameStateSaveData.json", gsDoc.ToJsonString(JsonHelpers.Compact));
                }
            }
        }

        if (changes.Count == 0) changes.Add("Nothing to change – the companions already look alive in this save.");
        return changes;
    }

    static JsonObject? ReadGameState(string slotDir)
    {
        var text = SaveFiles.Read(slotDir, "GameStateSaveData.json");
        if (text == null) return null;
        try { return JsonHelpers.ParseEmbedded(JsonNode.Parse(text)?["Data"]?["GameState"], "GameState"); }
        catch { return null; }
    }

    static JsonObject? FindByType(JsonArray? array, int typeId) =>
        array?.OfType<JsonObject>().FirstOrDefault(o => JsonHelpers.GetLong(o["TypeId"]) == typeId);

    static long NextUniqueId(JsonArray actors) =>
        actors.OfType<JsonObject>().Select(a => JsonHelpers.GetLong(a["UniqueId"]) ?? 0).DefaultIfEmpty(0).Max() + 1;
}
