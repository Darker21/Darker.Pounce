using System.Buffers.Text;

namespace Pounce.Core.Alerts;

/// <summary>Where a browser's own push service takes notifications for it, and the keys only that browser can read them with.</summary>
/// <param name="Endpoint">Works like a password, so never log or return it.</param>
/// <param name="P256dh">The browser's public key.</param>
/// <param name="Auth">A secret shared with the browser.</param>
public sealed record PushAddress(string Endpoint, string P256dh, string Auth)
{
    private const int LongestEndpoint = 2000;

    /// <summary>Only the main browsers' own services, so a made-up address can't make Pounce call somewhere else.</summary>
    public bool IsValid =>
        Endpoint is { Length: <= LongestEndpoint }
        && Uri.TryCreate(Endpoint, UriKind.Absolute, out var address)
        && address is { Scheme: "https", IsDefaultPort: true, UserInfo: "" }
        && IsPushService(address.Host)
        && IsKey(P256dh, 65) && IsKey(Auth, 16);

    private static bool IsPushService(string host) =>
        // Chrome and most browsers built on it, then Firefox, Edge and Safari.
        host is "fcm.googleapis.com" or "updates.push.services.mozilla.com"
        || host.EndsWith(".notify.windows.com", StringComparison.Ordinal)
        || host.EndsWith(".push.apple.com", StringComparison.Ordinal);

    private static bool IsKey(string? key, int length) => key is not null && Base64Url.IsValid(key, out var found) && found == length;
}
