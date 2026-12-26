using System.Text;
using SotfServerManager.Infrastructure;

namespace SotfServerManager.Services;

public sealed class WhitelistEntry : ObservableObject
{
    string _steamId = "";
    string _name = "";
    bool _enabled = true;

    public string SteamId { get => _steamId; set => Set(ref _steamId, value.Trim()); }
    public string Name { get => _name; set => Set(ref _name, value.Trim()); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
}

/// <summary>
/// Reads and writes ownerswhitelist.txt: one Steam64 ID per line, '#' for comments.
/// A comment line directly above an ID is treated as that owner's name; a commented-out ID is a disabled owner.
/// </summary>
public sealed class WhitelistService
{
    static readonly string[] Header =
    [
        "# In order to be able to administrate your server from in game directly, you will need to setup server ownership.",
        "# Add below the steam ids of every server owner, one steam id per line.",
        "# To find your SteamID, open Steam and click on your name on the top right, then go to Account Details.",
        "# You can use # to comment out a line. That can be helpful to keep track of SteamIDs, you can include their name in the line above or below, starting with a #.",
    ];

    public static bool IsValidSteamId(string id) =>
        id.Length == 17 && id.All(char.IsAsciiDigit) && id.StartsWith("7656119", StringComparison.Ordinal);

    public List<WhitelistEntry> Load(string path)
    {
        var result = new List<WhitelistEntry>();
        if (!File.Exists(path)) return result;

        string? pendingName = null;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                pendingName = null;
                continue;
            }
            if (line.StartsWith('#'))
            {
                if (Header.Contains(line)) continue;
                var body = line.TrimStart('#').Trim();
                var firstWord = body.Split([' ', '\t'], 2)[0];
                if (IsValidSteamId(firstWord))
                {
                    result.Add(new WhitelistEntry { SteamId = firstWord, Name = pendingName ?? "", Enabled = false });
                    pendingName = null;
                }
                else
                {
                    pendingName = body;
                }
                continue;
            }
            var id = line.Split([' ', '\t', '#'], 2)[0];
            result.Add(new WhitelistEntry { SteamId = id, Name = pendingName ?? "", Enabled = true });
            pendingName = null;
        }
        return result;
    }

    public void Save(string path, IEnumerable<WhitelistEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var h in Header) sb.AppendLine(h);
        sb.AppendLine();
        foreach (var e in entries)
        {
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(e.Name)) sb.AppendLine("# " + e.Name.Trim());
            sb.AppendLine(e.Enabled ? e.SteamId : "# " + e.SteamId);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path)) File.Copy(path, path + ".bak", overwrite: true);
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }
}
