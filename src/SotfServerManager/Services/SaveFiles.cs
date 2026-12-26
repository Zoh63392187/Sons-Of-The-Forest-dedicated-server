using System.IO.Compression;
using System.Text;

namespace SotfServerManager.Services;

/// <summary>
/// Access to the JSON files of one save folder. Dedicated-server saves keep them inside SaveData.zip;
/// client saves (and some imported ones) keep them as loose files. Both are supported, and when both
/// exist both are written so they stay in sync.
/// </summary>
public static class SaveFiles
{
    static readonly UTF8Encoding Utf8NoBom = new(false);

    public static string ZipPath(string slotDir) => Path.Combine(slotDir, "SaveData.zip");

    public static bool HasSave(string slotDir) =>
        File.Exists(ZipPath(slotDir)) || File.Exists(Path.Combine(slotDir, "SaveData.json"));

    public static string? Read(string slotDir, string fileName)
    {
        var zipPath = ZipPath(slotDir);
        if (File.Exists(zipPath))
        {
            using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
            var entry = zip.GetEntry(fileName);
            if (entry != null)
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                return reader.ReadToEnd();
            }
        }
        var loose = Path.Combine(slotDir, fileName);
        return File.Exists(loose) ? File.ReadAllText(loose, Encoding.UTF8) : null;
    }

    public static void Write(string slotDir, string fileName, string content)
    {
        bool written = false;
        var zipPath = ZipPath(slotDir);
        if (File.Exists(zipPath))
        {
            using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Update);
            zip.GetEntry(fileName)?.Delete();
            var entry = zip.CreateEntry(fileName, CompressionLevel.Optimal);
            using var writer = new StreamWriter(entry.Open(), Utf8NoBom);
            writer.Write(content);
            written = true;
        }
        var loose = Path.Combine(slotDir, fileName);
        if (File.Exists(loose) || !written)
            File.WriteAllText(loose, content, Utf8NoBom);
    }

    /// <summary>Creates SaveData.zip from the loose *.json files of a save folder if it does not have one.</summary>
    public static void EnsureZip(string slotDir)
    {
        var zipPath = ZipPath(slotDir);
        if (File.Exists(zipPath)) return;
        var files = Directory.GetFiles(slotDir, "*.json");
        if (files.Length == 0) return;
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var f in files)
            zip.CreateEntryFromFile(f, Path.GetFileName(f), CompressionLevel.Optimal);
    }
}
