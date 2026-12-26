namespace SotfServerManager.Services;

public static class AppPaths
{
    public static string AppDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SotfServerManager");

    public static string SettingsFile => Path.Combine(AppDataDirectory, "settings.json");
    public static string LogDirectory => Path.Combine(AppDataDirectory, "logs");
    public static string CrashDirectory => Path.Combine(AppDataDirectory, "crashes");

    /// <summary>Where Unity's crash handler puts crash dumps of the server (%TEMP%\&lt;company&gt;\&lt;product&gt;\Crashes).</summary>
    public static string UnityCrashDirectory => Path.Combine(Path.GetTempPath(), "Endnight", "SonsOfTheForestDS", "Crashes");

    public static string DownloadsDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    static string LocalLow =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow");

    /// <summary>Where the dedicated server keeps dedicatedserver.cfg, ownerswhitelist.txt and Saves.</summary>
    public static string DefaultUserDataDirectory => Path.Combine(LocalLow, "Endnight", "SonsOfTheForestDS");

    /// <summary>Saves of the normal game client (for importing worlds).</summary>
    public static string GameSavesDirectory => Path.Combine(LocalLow, "Endnight", "SonsOfTheForest", "Saves");

    /// <summary>
    /// Folder that contains SonsOfTheForestDS.exe: the exe's own folder when published to the server root,
    /// otherwise the nearest parent that has it (handy when running from bin\Debug during development).
    /// </summary>
    public static string FindServerDirectory()
    {
        var dir = new DirectoryInfo(ExeDirectory);
        for (int i = 0; dir != null && i < 8; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, Constants.ServerExeName)))
                return Path.TrimEndingDirectorySeparator(dir.FullName);
        }
        return ExeDirectory;
    }

    /// <summary>
    /// Folder of SotfServerManager.exe itself. Not AppContext.BaseDirectory: a self-extracting single-file
    /// publish sets that to the extraction folder under %TEMP%\.net\.
    /// </summary>
    public static string ExeDirectory { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory));

    /// <summary>True for paths inside the single-file extraction folder (saved there by older versions).</summary>
    public static bool IsInExtractionFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string full = Path.GetFullPath(path) + Path.DirectorySeparatorChar;
        string baseDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory)) + Path.DirectorySeparatorChar;
        return (!baseDir.Equals(ExeDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && full.StartsWith(baseDir, StringComparison.OrdinalIgnoreCase))
               || full.Contains(@"\.net\SotfServerManager\", StringComparison.OrdinalIgnoreCase);
    }
}
