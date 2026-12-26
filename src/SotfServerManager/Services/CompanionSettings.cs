using System.Text.Json.Nodes;

namespace SotfServerManager.Services;

/// <summary>
/// One number the game stores per companion. <see cref="Target"/> null = the companion's own condition
/// (Actors[].Stats.<see cref="Field"/>); otherwise its feelings towards a group
/// (InfluenceMemory[].Influences[TypeId = Target].<see cref="Field"/>).
/// </summary>
public sealed record CompanionSetting(string? Target, string Field, string Group, string Label, double Min, double Max, string Tip)
{
    public string RangeText => $"{Min:0} to {Max:0}";
}

public sealed record CompanionChange(int TypeId, CompanionSetting Setting, double Value);

/// <summary>
/// Reads and changes the companions' condition and feelings in a save. The field names were read from this
/// server's own save files. The game leaves out values that are 0, so a missing field means 0. The game keeps
/// changing these values while playing: this sets where they are now, it does not lock them.
/// The server must be stopped while the save is changed.
/// </summary>
public static class CompanionSettings
{
    public static IReadOnlyList<CompanionSetting> All { get; } = Build();

    static List<CompanionSetting> Build()
    {
        var list = new List<CompanionSetting>
        {
            new(null, "Health", "Condition", "Health", 1, 100, "Current health."),
            new(null, "Energy", "Condition", "Energy", 0, 100, "100 = fully rested."),
            new(null, "Fullness", "Condition", "Fullness (food)", 0, 100, "100 = not hungry."),
            new(null, "Hydration", "Condition", "Hydration (water)", 0, 100, "100 = not thirsty."),
        };
        foreach (var (target, group) in new[] { ("Player", "Towards players"), ("Cannibal", "Towards cannibals"), ("Creepy", "Towards creepies (mutants)") })
        {
            list.Add(new(target, "Sentiment", group, "Trust", -100, 100, "-100 = hates them, 0 = neutral, 100 = full trust."));
            list.Add(new(target, "Fear", group, "Fear", 0, 100, "0 = not afraid, 100 = terrified."));
            list.Add(new(target, "Anger", group, "Anger", 0, 100, "0 = calm, 100 = furious."));
        }
        return list;
    }

    /// <summary>Values of a companion, or null if it is not in the save. NaN = the save holds an invalid number.</summary>
    public static Dictionary<CompanionSetting, double>? Read(string slotDir, int typeId)
    {
        var (_, _, world) = Load(slotDir);
        if (FindActor(world, typeId) is not { } actor) return null;
        return All.ToDictionary(s => s, s =>
        {
            var node = Container(world, actor, s, create: false)?[s.Field];
            return node == null ? 0 : JsonHelpers.GetDouble(node) ?? double.NaN;
        });
    }

    /// <summary>Writes only the given values and leaves everything else in the save as it is. Returns a description of every change.</summary>
    public static List<string> Apply(string slotDir, IReadOnlyCollection<CompanionChange> changes)
    {
        foreach (var c in changes)
            if (!double.IsFinite(c.Value) || c.Value < c.Setting.Min || c.Value > c.Setting.Max)
                throw new ArgumentException($"{c.Setting.Group} – {c.Setting.Label} must be {c.Setting.RangeText}.");

        var (save, data, world) = Load(slotDir);
        var log = new List<string>();
        foreach (var c in changes)
        {
            var name = CompanionService.NameOf(c.TypeId);
            var actor = FindActor(world, c.TypeId)
                        ?? throw new InvalidDataException($"{name} is not in this save. Revive {name} first.");
            var container = Container(world, actor, c.Setting, create: true)!;
            var old = container[c.Setting.Field] is { } node ? JsonHelpers.GetDouble(node) ?? double.NaN : 0;
            if (old == c.Value) continue;
            container[c.Setting.Field] = c.Value;
            log.Add($"{name}: {c.Setting.Group} – {c.Setting.Label} {(double.IsNaN(old) ? "invalid" : old.ToString("0.#"))} → {c.Value:0.#}.");
        }
        if (log.Count == 0) return ["Nothing to change – the save already has these values."];

        data["VailWorldSim"] = world.ToJsonString(JsonHelpers.Compact);
        SaveFiles.Write(slotDir, "SaveData.json", save.ToJsonString(JsonHelpers.Compact));
        return log;
    }

    static (JsonObject Save, JsonObject Data, JsonObject World) Load(string slotDir)
    {
        var text = SaveFiles.Read(slotDir, "SaveData.json")
                   ?? throw new FileNotFoundException("This slot has no SaveData.json (the world has not been saved yet).");
        var save = JsonNode.Parse(text)!.AsObject();
        var data = save["Data"] as JsonObject ?? throw new InvalidDataException("SaveData.json has no 'Data' object.");
        return (save, data, JsonHelpers.ParseEmbedded(data["VailWorldSim"], "VailWorldSim"));
    }

    static JsonObject? FindActor(JsonObject world, int typeId) =>
        (world["Actors"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => JsonHelpers.GetLong(a["TypeId"]) == typeId);

    /// <summary>The object that holds the setting. With <paramref name="create"/>, missing parts are added.</summary>
    static JsonObject? Container(JsonObject world, JsonObject actor, CompanionSetting s, bool create)
    {
        if (s.Target == null)
        {
            if (actor["Stats"] is JsonObject stats || !create) return actor["Stats"] as JsonObject;
            actor["Stats"] = stats = new JsonObject();
            return stats;
        }

        // Feelings are linked to the companion by its UniqueId.
        var id = JsonHelpers.GetLong(actor["UniqueId"]) ?? throw new InvalidDataException("The companion has no UniqueId in the save.");
        var memories = GetArray(world, "InfluenceMemory", create);
        var memory = memories?.OfType<JsonObject>().FirstOrDefault(m => JsonHelpers.GetLong(m["UniqueId"]) == id);
        if (memory == null)
        {
            if (!create) return null;
            memory = new JsonObject { ["UniqueId"] = id };
            memories!.Add(memory);
        }
        var influences = GetArray(memory, "Influences", create);
        var influence = influences?.OfType<JsonObject>().FirstOrDefault(i => JsonHelpers.GetString(i["TypeId"]) == s.Target);
        if (influence == null && create)
        {
            influence = new JsonObject { ["TypeId"] = s.Target };
            influences!.Add(influence);
        }
        return influence;
    }

    static JsonArray? GetArray(JsonObject parent, string name, bool create)
    {
        if (parent[name] is JsonArray array) return array;
        if (!create) return null;
        array = new JsonArray();
        parent[name] = array;
        return array;
    }
}
