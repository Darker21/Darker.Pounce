using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Pounce.Core.Telemetry;

/// <summary>
/// Signs requests with AWS Signature Version 4, which X-Ray needs and OpenTelemetry doesn't do.
/// Only for simple addresses: it doesn't encode paths or sort query strings.
/// </summary>
internal sealed class AwsSigningHandler(string service, string region, TimeProvider? clock = null, Func<string, string?>? readVariable = null)
    : DelegatingHandler
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Func<string, string?> _read = readVariable ?? Environment.GetEnvironmentVariable;

    // OpenTelemetry uses the synchronous Send, so both must sign.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        request.Content?.CopyTo(body, null, cancellationToken);
        Sign(request, body.ToArray());
        return base.Send(request, cancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
        Sign(request, body);
        return await base.SendAsync(request, cancellationToken);
    }

    private void Sign(HttpRequestMessage request, byte[] body)
    {
        var uri = request.RequestUri ?? throw new InvalidOperationException("The request has no address.");
        var now = _clock.GetUtcNow();
        var time = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var date = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        // A retry reuses the request, so replace anything set last time.
        SetHeader(request, "x-amz-date", time);
        if (_read("AWS_SESSION_TOKEN") is { Length: > 0 } token)
            SetHeader(request, "x-amz-security-token", token);

        var headers = request.Headers
            .Where(h => h.Key.StartsWith("x-amz-", StringComparison.OrdinalIgnoreCase) || h.Key.StartsWith("x-aws-", StringComparison.OrdinalIgnoreCase))
            .Select(h => (Name: h.Key.ToLowerInvariant(), Value: string.Join(",", h.Value).Trim()))
            .Append((Name: "host", Value: uri.Authority))
            .OrderBy(h => h.Name, StringComparer.Ordinal)
            .ToList();
        var names = string.Join(";", headers.Select(h => h.Name));

        var canonicalRequest = string.Join("\n",
            request.Method.Method,
            uri.AbsolutePath,
            uri.Query.TrimStart('?'),
            string.Concat(headers.Select(h => $"{h.Name}:{h.Value}\n")),
            names,
            Hash(body));
        var scope = $"{date}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Hash(Encoding.UTF8.GetBytes(canonicalRequest))}";

        var key = Encoding.UTF8.GetBytes("AWS4" + Required("AWS_SECRET_ACCESS_KEY"));
        foreach (var part in new[] { date, region, service, "aws4_request" })
            key = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(part));
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)));

        request.Headers.Authorization = new AuthenticationHeaderValue("AWS4-HMAC-SHA256",
            $"Credential={Required("AWS_ACCESS_KEY_ID")}/{scope}, SignedHeaders={names}, Signature={signature}");
    }

    private static void SetHeader(HttpRequestMessage request, string name, string value)
    {
        request.Headers.Remove(name);
        request.Headers.TryAddWithoutValidation(name, value);
    }

    private string Required(string name) => _read(name) ?? throw new InvalidOperationException($"{name} is not set.");

    private static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
}
