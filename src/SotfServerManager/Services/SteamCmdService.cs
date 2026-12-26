using System.Diagnostics;
using SotfServerManager.Models;

namespace SotfServerManager.Services;

/// <summary>Installs/updates/validates the server with SteamCMD (replaces VerifyUpdateSOTFDedicated.bat).</summary>
public sealed class SteamCmdService
{
    readonly LogService _log;

    public SteamCmdService(LogService log) => _log = log;

    public async Task<bool> UpdateServerAsync(AppSettings s, CancellationToken ct)
    {
        var dir = s.SteamCmdDirectory;
        var exe = Path.Combine(dir, "steamcmd.exe");
        var installer = Path.Combine(dir, "installer", "steamcmd.exe");

        if (!File.Exists(exe))
        {
            if (!File.Exists(installer))
                throw new FileNotFoundException($"steamcmd.exe was not found in '{dir}' or in its 'installer' folder.");
            File.Copy(installer, exe);
            _log.Info("SteamCMD", "Copied steamcmd.exe from the installer folder.");
        }

        // On its very first run SteamCMD updates itself and the app_update in the same run often fails with
        // "Missing configuration". Running it again after the self-update works, so retry once in that case.
        for (int attempt = 1; ; attempt++)
        {
            var (success, missingConfig) = await RunOnceAsync(exe, dir, s, ct);
            if (ct.IsCancellationRequested)
            {
                _log.Warn("SteamCMD", "Update cancelled.");
                return false;
            }
            if (success)
            {
                _log.Success("SteamCMD", "Server is installed and up to date.");
                return true;
            }
            // SteamCMD often exits with code 7 right after updating itself; any first-attempt failure gets one retry.
            if (attempt == 1)
            {
                _log.Warn("SteamCMD", missingConfig
                    ? "SteamCMD reported 'Missing configuration' (normal on its first run while it updates itself). Retrying..."
                    : "SteamCMD did not report success (it may have just updated itself). Retrying once...");
                continue;
            }
            _log.Error("SteamCMD", "SteamCMD finished without a success message. See the lines above.");
            return false;
        }
    }

    async Task<(bool Success, bool MissingConfig)> RunOnceAsync(string exe, string dir, AppSettings s, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
        };
        foreach (var arg in new[]
                 {
                     "+force_install_dir", s.ServerDirectory,
                     "+login", "anonymous",
                     "+app_update", Constants.ServerAppId.ToString(), "validate",
                     "+quit",
                 })
            psi.ArgumentList.Add(arg);

        bool success = false, missingConfig = false;
        using var p = new Process { StartInfo = psi };
        DataReceivedEventHandler handler = (_, e) =>
        {
            if (string.IsNullOrWhiteSpace(e.Data)) return;
            var line = e.Data.TrimEnd();
            if (line.Contains($"Success! App '{Constants.ServerAppId}'", StringComparison.OrdinalIgnoreCase))
                success = true;
            if (line.Contains("Missing configuration", StringComparison.OrdinalIgnoreCase))
                missingConfig = true;
            _log.Write("SteamCMD", line);
        };
        p.OutputDataReceived += handler;
        p.ErrorDataReceived += handler;

        _log.Info("SteamCMD", $"Running app_update {Constants.ServerAppId} validate into '{s.ServerDirectory}'...");
        p.Start();
        p.StandardInput.Close();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();

        using (ct.Register(() =>
               {
                   try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { }
               }))
        {
            await p.WaitForExitAsync();
        }
        // WaitForExitAsync also waits for the redirected streams to reach EOF, so the flags are final here.
        if (!success && !ct.IsCancellationRequested)
            _log.Info("SteamCMD", $"SteamCMD exited with code {p.ExitCode}.");
        return (success, missingConfig);
    }
}
