using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amazon.KeyManagementService;
using Amazon.KeyManagementService.Model;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Pounce.Core.Data;

namespace Pounce.Core.Alerts;

/// <summary>Keeps webhook addresses encrypted, each tied to its owner so it can't be moved to someone else.</summary>
public interface ISecretBox
{
    Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken);
    Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken);
}

public sealed class KmsSecretBox(IAmazonKeyManagementService kms, string keyId) : ISecretBox
{
    public async Task<string> LockAsync(string secret, Guid ownerId, CancellationToken cancellationToken)
    {
        using var plain = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(secret));
        var locked = await kms.EncryptAsync(new EncryptRequest { KeyId = keyId, Plaintext = plain, EncryptionContext = Context(ownerId) }, cancellationToken);
        return Convert.ToBase64String(locked.CiphertextBlob.ToArray());
    }

    public async Task<string> OpenAsync(string locked, Guid ownerId, CancellationToken cancellationToken)
    {
        using var cipher = new MemoryStream(Convert.FromBase64String(locked));
        var opened = await kms.DecryptAsync(new DecryptRequest { KeyId = keyId, CiphertextBlob = cipher, EncryptionContext = Context(ownerId) }, cancellationToken);
        return System.Text.Encoding.UTF8.GetString(opened.Plaintext.ToArray());
    }

    private static Dictionary<string, string> Context(Guid ownerId) => new() { ["owner"] = ownerId.ToString() };
}

/// <summary>The settings for "Connect Discord". Only the client secret is secret.</summary>
public sealed record DiscordApp(string ClientId, string ClientSecret, string RedirectAddress)
{
    public string ConnectAddress =>
        $"https://discord.com/oauth2/authorize?client_id={Uri.EscapeDataString(ClientId)}&response_type=code&scope=webhook.incoming&redirect_uri={Uri.EscapeDataString(RedirectAddress)}";
}

/// <summary>Talks to Discord. Never log or trace a webhook address: its path holds the token.</summary>
public sealed partial class Discord(HttpClient http)
{
    /// <summary>Swaps the code Discord gave the browser for the webhook in the channel the person picked.</summary>
    /// <returns>Null if Discord refused the code.</returns>
    public async Task<string?> ConnectAsync(DiscordApp app, string code, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://discord.com/api/v10/oauth2/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = app.RedirectAddress,
            }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{Uri.EscapeDataString(app.ClientId)}:{Uri.EscapeDataString(app.ClientSecret)}")));
        using var response = await http.SendAsync(request, cancellationToken);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized) return null;
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<TokenAnswer>(cancellationToken);
        return token?.Webhook?.Url is { } url && IsWebhook(url) ? url : throw new HttpRequestException("Discord didn't give a webhook.");
    }

    /// <summary>Discord also gives out addresses at its older name, which go to the same place.</summary>
    /// <returns>The address to post to, or null if it isn't a Discord webhook.</returns>
    public static string? ReadPasted(string? address)
    {
        var webhook = address?.Trim().Replace("https://discordapp.com/", "https://discord.com/", StringComparison.OrdinalIgnoreCase);
        return webhook is not null && IsWebhook(webhook) ? webhook : null;
    }

    /// <returns>False if the webhook has gone, so it never will work.</returns>
    public async Task<bool> PostAsync(string webhook, string content, CancellationToken cancellationToken)
    {
        if (!IsWebhook(webhook)) return false;
        // Names are typed by people, so nothing in them may ping anyone.
        using var response = await http.PostAsJsonAsync(webhook, new { content, allowed_mentions = new { parse = Array.Empty<string>() } }, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return false;
        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>The webhook's own address deletes it. One that has gone already is fine.</summary>
    public async Task DeleteAsync(string webhook, CancellationToken cancellationToken)
    {
        if (!IsWebhook(webhook)) return;
        using var response = await http.DeleteAsync(webhook, cancellationToken);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) return;
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Only ever post to a webhook on Discord itself, whatever is pasted or stored. It matches the whole address, because
    /// one with ".." in it could reach other parts of Discord.
    /// </summary>
    private static bool IsWebhook(string address) => WebhookAddress().IsMatch(address);

    [GeneratedRegex(@"\Ahttps://discord\.com/api/webhooks/[0-9]+/[A-Za-z0-9_-]+\z")]
    private static partial Regex WebhookAddress();

    private sealed record TokenAnswer([property: JsonPropertyName("webhook")] WebhookAnswer? Webhook);

    private sealed record WebhookAnswer([property: JsonPropertyName("url")] string? Url);
}

/// <summary>Posts to the channel they connected.</summary>
public sealed class DiscordChannel(Discord discord, ISecretBox secrets) : IAlertChannel
{
    public ChannelType Type => ChannelType.Discord;

    public async Task<bool> SendAsync(Recipient to, AlertMessage message, CancellationToken cancellationToken)
    {
        if (to.Destination.Settings is not { } locked) return false;
        var webhook = await secrets.OpenAsync(locked, to.Destination.OwnerId, cancellationToken);
        return await discord.PostAsync(webhook, $"**{message.Title}**\n{message.Text}\n{message.Link}", cancellationToken);
    }
}

/// <summary>
/// Forgets the webhooks of Discord connections that can no longer be undone, and deletes the ones Pounce made. Runs after
/// each round of checks.
/// </summary>
public sealed class DiscordCleanup(IPounceDatabase databases, Discord discord, ISecretBox secrets, TimeProvider clock, ILogger<DiscordCleanup> logger)
{
    public static readonly TimeSpan UndoTime = TimeSpan.FromSeconds(60);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await using var database = await databases.ConnectAsync(cancellationToken);
        var before = clock.GetUtcNow() - UndoTime;
        var gone = await database.NotificationDestinations
            .Where(d => d.Type == ChannelType.Discord && d.DisconnectedAt < before && d.Settings != null)
            .OrderBy(d => d.DisconnectedAt).Take(100).ToListAsync(cancellationToken);
        foreach (var destination in gone)
        {
            try
            {
                if (destination.Pasted != true)
                    await discord.DeleteAsync(await secrets.OpenAsync(destination.Settings!, destination.OwnerId, cancellationToken), cancellationToken);
                destination.Settings = null;
                await database.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception problem) when (problem is HttpRequestException or AmazonKeyManagementServiceException)
            {
                // Left as it is, so it's tried again next round.
                logger.LogWarning("Discord webhook for {Destination} wasn't deleted: {Problem}", destination.Id, problem.GetType().Name);
            }
        }
    }
}
