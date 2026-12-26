namespace SotfServerManager;

public static class Constants
{
    /// <summary>Steam app ID of the game itself. The server runs under this ID (steam_appid.txt).</summary>
    public const int GameAppId = 1326470;

    /// <summary>Steam app ID of the dedicated server package (what SteamCMD downloads).</summary>
    public const int ServerAppId = 2465200;

    public const string ServerExeName = "SonsOfTheForestDS.exe";
    public const string ServerProcessName = "SonsOfTheForestDS";

    /// <summary>Actor type IDs of the companions in SaveData.json (VailWorldSim.Actors).</summary>
    public const int KelvinTypeId = 9;
    public const int VirginiaTypeId = 10;

    public const string FirewallRuleName = "Sons Of The Forest Dedicated Server (UDP)";
}
