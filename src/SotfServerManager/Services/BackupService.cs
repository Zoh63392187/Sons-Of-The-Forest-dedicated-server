using System.Globalization;
using System.IO.Compression;

namespace SotfServerManager.Services;

public sealed record BackupInfo(string FilePath, DateTime Created, long SizeBytes, string Reason)
{
    public string FileName => Path.GetFileName(FilePath);
    public string SizeText => FileOps.FormatSize(SizeBytes);
    public string CreatedText => Created.ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>
/// Backs up the whole server user-data folder (dedicatedserver.cfg, ownerswhitelist.txt, world profiles and all saves)
/// into one zip per backup.
/// </summary>
public sealed class BackupService
{
    const string Prefix = "sotf-backup_";

    /// <summary>Reasons that are never deleted automatically by the retention rule.</summary>
    static readonly string[] KeepReasons = ["manual", "pre-restore"];

    public Task<BackupInfo> CreateAsync(string userDataDir, string backupDir, string reason, Action<string>? warn = null) =>
        Task.Run(() => Create(userDataDir, backupDir, reason, warn));

    static BackupInfo Create(string userDataDir, string backupDir, string reason, Action<string>? warn)
    {
        if (!Directory.Exists(userDataDir))
            throw new DirectoryNotFoundException($"The server data folder '{userDataDir}' does not exist.");

        Directory.CreateDirectory(backupDir);
        reason = new string(reason.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray());
        var now = DateTime.Now;
        var path = Path.Combine(backupDir, $"{Prefix}{now:yyyyMMdd_HHmmss}_{reason}.zip");
        for (int i = 2; File.Exists(path); i++)
            path = Path.Combine(backupDir, $"{Prefix}{now:yyyyMMdd_HHmmss}_{reason}-{i}.zip");

        var tmp = path + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(userDataDir, "*", SearchOption.AllDirectories))
                {
                    var rel = Path.GetRelativePath(userDataDir, file);
                    if (rel.StartsWith(Path.Combine("Saves", "Temp"), StringComparison.OrdinalIgnoreCase) ||
                        rel.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        // The server may be writing while we read; allow shared access.
                        using var src = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var entry = zip.CreateEntry(rel.Replace('\\', '/'), CompressionLevel.Optimal);
                        entry.LastWriteTime = File.GetLastWriteTime(file);
                        using var dst = entry.Open();
                        src.CopyTo(dst);
                    }
                    catch (IOException ex)
                    {
                        warn?.Invoke($"Skipped '{rel}': {ex.Message}");
                    }
                }
            }
            File.Move(tmp, path);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
            throw;
        }

        return new BackupInfo(path, now, new FileInfo(path).Length, reason);
    }

    public List<BackupInfo> List(string backupDir)
    {
        if (!Directory.Exists(backupDir)) return [];
        var list = new List<BackupInfo>();
        foreach (var file in Directory.EnumerateFiles(backupDir, Prefix + "*.zip"))
        {
            var name = Path.GetFileNameWithoutExtension(file)[Prefix.Length..]; // yyyyMMdd_HHmmss_reason
            DateTime created = File.GetLastWriteTime(file);
            string reason = "";
            if (name.Length >= 15 &&
                DateTime.TryParseExact(name[..15], "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                created = parsed;
                reason = name.Length > 16 ? name[16..] : "";
            }
            list.Add(new BackupInfo(file, created, new FileInfo(file).Length, reason));
        }
        return list.OrderByDescending(b => b.Created).ToList();
    }

    /// <summary>Deletes the oldest automatic backups so at most <paramref name="keep"/> remain. Manual backups are kept.</summary>
    public int Prune(string backupDir, int keep)
    {
        int deleted = 0;
        foreach (var b in List(backupDir)
                     .Where(b => !KeepReasons.Any(k => b.Reason.StartsWith(k, StringComparison.OrdinalIgnoreCase)))
                     .Skip(keep))
        {
            try
            {
                File.Delete(b.FilePath);
                deleted++;
            }
            catch
            {
                // Try again next time.
            }
        }
        return deleted;
    }

    /// <summary>Replaces the saves and config files in <paramref name="userDataDir"/> with the content of the backup.</summary>
    public Task RestoreAsync(string zipPath, string userDataDir) => Task.Run(() =>
    {
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            if (!zip.Entries.Any(e => e.FullName.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("The backup does not contain a Saves folder; nothing was restored.");
        }
        var saves = Path.Combine(userDataDir, "Saves");
        if (Directory.Exists(saves)) Directory.Delete(saves, recursive: true);
        ZipFile.ExtractToDirectory(zipPath, userDataDir, overwriteFiles: true);
    });
}
