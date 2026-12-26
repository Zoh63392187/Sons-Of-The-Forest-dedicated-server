using System.Collections.ObjectModel;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

public sealed record PortStatus(string Name, int Port, string Status);

public sealed class NetworkViewModel : ObservableObject
{
    readonly MainViewModel _host;
    string _publicIp = "Not checked (click the button).";
    string _firewallStatus = "Checking...";
    string _lanOnlyText = "";

    public NetworkViewModel(MainViewModel host)
    {
        _host = host;
        RefreshCommand = new RelayCommand(Refresh);
        CheckPublicIpCommand = new AsyncRelayCommand(CheckPublicIpAsync);
        AddFirewallRuleCommand = new AsyncRelayCommand(AddFirewallRuleAsync);
        RemoveFirewallRuleCommand = new AsyncRelayCommand(RemoveFirewallRuleAsync);
    }

    public MainViewModel Host => _host;
    public ObservableCollection<string> LocalAddresses { get; } = new();
    public ObservableCollection<PortStatus> Ports { get; } = new();
    public string PublicIp { get => _publicIp; private set => Set(ref _publicIp, value); }
    public string FirewallStatus { get => _firewallStatus; private set => Set(ref _firewallStatus, value); }
    public string LanOnlyText { get => _lanOnlyText; private set => Set(ref _lanOnlyText, value); }
    public string PortList => string.Join(", ", Ports.Select(p => p.Port));

    public ICommand RefreshCommand { get; }
    public ICommand CheckPublicIpCommand { get; }
    public ICommand AddFirewallRuleCommand { get; }
    public ICommand RemoveFirewallRuleCommand { get; }

    public void Refresh()
    {
        LocalAddresses.Clear();
        try
        {
            foreach (var a in NetworkService.GetLocalIPv4Addresses()) LocalAddresses.Add(a);
        }
        catch (Exception ex)
        {
            LocalAddresses.Add($"Could not read network cards: {ex.Message}");
        }

        Ports.Clear();
        bool running = _host.IsServerActive;
        foreach (var (name, port) in _host.Config.SavedPorts())
        {
            bool inUse = NetworkService.IsUdpPortInUse(port);
            var status = (inUse, running) switch
            {
                (true, true) => "In use (by the running server)",
                (true, false) => "⚠ In use by another program – the server cannot use it",
                (false, true) => "Not in use – the server may still be starting",
                _ => "Free",
            };
            Ports.Add(new PortStatus(name, port, status));
        }
        OnPropertyChanged(nameof(PortList));

        LanOnlyText = _host.Config.LanOnly
            ? "LanOnly is ON: only players on your local network can join. Turn it off in Server config to allow internet players."
            : "LanOnly is OFF: internet players can join if the UDP ports are forwarded in your router to this PC.";

        _ = CheckFirewallAsync();
    }

    async Task CheckFirewallAsync()
    {
        try
        {
            FirewallStatus = await NetworkService.FirewallRuleExistsAsync(Constants.FirewallRuleName)
                ? $"Rule '{Constants.FirewallRuleName}' exists."
                : "No rule from this app. Windows may ask to allow the server the first time it starts; otherwise add the rule below.";
        }
        catch (Exception ex)
        {
            FirewallStatus = $"Could not check the firewall: {ex.Message}";
        }
    }

    async Task CheckPublicIpAsync()
    {
        PublicIp = "Checking...";
        try
        {
            PublicIp = await NetworkService.GetPublicIpAsync();
        }
        catch (Exception ex)
        {
            PublicIp = $"Could not get the public IP: {ex.Message}";
        }
    }

    async Task AddFirewallRuleAsync()
    {
        var ports = Ports.Select(p => p.Port).ToList();
        if (!Dialogs.Confirm($"Add an inbound Windows Firewall rule that allows UDP ports {string.Join(", ", ports)}?\n\n" +
                             "Windows will ask for administrator permission."))
            return;
        if (await NetworkService.FirewallRuleExistsAsync(Constants.FirewallRuleName))
        {
            // Replace the old rule so the ports match the current config (one extra admin prompt).
            if (!await NetworkService.RemoveFirewallRuleAsync(Constants.FirewallRuleName))
            {
                _host.Log.Warn("Network", "The existing firewall rule could not be replaced (cancelled or failed).");
                return;
            }
        }
        if (await NetworkService.AddFirewallRuleAsync(Constants.FirewallRuleName, ports))
            _host.Log.Success("Network", $"Firewall rule added for UDP {string.Join(", ", ports)}.");
        else
            _host.Log.Warn("Network", "The firewall rule was not added (cancelled or failed).");
        await CheckFirewallAsync();
    }

    async Task RemoveFirewallRuleAsync()
    {
        if (!Dialogs.Confirm($"Remove the firewall rule '{Constants.FirewallRuleName}'?\n\nWindows will ask for administrator permission."))
            return;
        if (await NetworkService.RemoveFirewallRuleAsync(Constants.FirewallRuleName))
            _host.Log.Info("Network", "Firewall rule removed.");
        else
            _host.Log.Warn("Network", "The firewall rule was not removed (cancelled, failed or it did not exist).");
        await CheckFirewallAsync();
    }
}
