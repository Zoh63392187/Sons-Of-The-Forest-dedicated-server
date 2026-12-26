using System.Net.Http.Json;

namespace SotfServerManager.Services;

/// <summary>Posts short status messages to a Discord channel through a webhook.</summary>
public sealed class DiscordNotifier
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    readonly SettingsService _settings;
    readonly LogService _log;

    public DiscordNotifier(SettingsService settings, LogService log)
    {
        _settings = settings;
        _log = log;
    }

    public static bool IsValidWebhookUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("discord.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.Equals("discordapp.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".discord.com", StringComparison.OrdinalIgnoreCase)) &&
        uri.AbsolutePath.StartsWith("/api/webhooks/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Sends if Discord is enabled and <paramref name="eventEnabled"/> is true. Never throws.</summary>
    public void Notify(bool eventEnabled, string message)
    {
        var s = _settings.Current;
        if (!eventEnabled || !s.DiscordEnabled || string.IsNullOrWhiteSpace(s.DiscordWebhookUrl)) return;
        _ = SendAsync(s.DiscordWebhookUrl, message);
    }

    public async Task<bool> SendAsync(string webhookUrl, string message)
    {
        if (!IsValidWebhookUrl(webhookUrl))
        {
            _log.Warn("Discord", "The webhook URL is not a valid Discord webhook (https://discord.com/api/webhooks/...).");
            return false;
        }
        try
        {
            using var response = await Http.PostAsJsonAsync(webhookUrl, new { username = "SOTF Server Manager", content = message });
            if (response.IsSuccessStatusCode) return true;
            _log.Warn("Discord", $"Discord answered {(int)response.StatusCode} {response.ReasonPhrase}.");
        }
        catch (Exception ex)
        {
            _log.Warn("Discord", $"Could not send notification: {ex.Message}");
        }
        return false;
    }
}
