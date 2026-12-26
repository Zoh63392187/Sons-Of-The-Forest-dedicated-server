using System.ComponentModel;
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace SotfServerManager.Services;

public static class NetworkService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public static List<string> GetLocalIPv4Addresses() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => $"{a.Address}  ({n.Name})"))
            .ToList();

    /// <summary>Asks api.ipify.org for this network's public IPv4 address (only when the user clicks the button).</summary>
    public static async Task<string> GetPublicIpAsync() =>
        (await Http.GetStringAsync("https://api.ipify.org")).Trim();

    public static bool IsUdpPortInUse(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveUdpListeners().Any(e => e.Port == port);

    public static async Task<bool> FirewallRuleExistsAsync(string ruleName)
    {
        var psi = new ProcessStartInfo("netsh")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "advfirewall", "firewall", "show", "rule", $"name={ruleName}" }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return p.ExitCode == 0;
    }

    /// <summary>Runs netsh elevated (Windows shows a UAC prompt). Returns false if the user declined or netsh failed.</summary>
    public static async Task<bool> RunElevatedNetshAsync(string arguments)
    {
        var psi = new ProcessStartInfo("netsh", arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        try
        {
            using var p = Process.Start(psi)!;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Win32Exception)
        {
            return false; // UAC prompt was cancelled
        }
    }

    public static Task<bool> AddFirewallRuleAsync(string ruleName, IEnumerable<int> udpPorts) =>
        RunElevatedNetshAsync(
            $"advfirewall firewall add rule name=\"{ruleName}\" dir=in action=allow protocol=UDP localport={string.Join(',', udpPorts)} enable=yes");

    public static Task<bool> RemoveFirewallRuleAsync(string ruleName) =>
        RunElevatedNetshAsync($"advfirewall firewall delete rule name=\"{ruleName}\"");
}
