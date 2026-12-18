using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

/// <summary>One setup for both places. Only environment variables differ.</summary>
static class Telemetry
{
    public static readonly ActivitySource Source = new("Pounce");

    public static void AddTelemetry(this WebApplicationBuilder builder)
    {
        // Set on AWS only: signs requests to X-Ray's OpenTelemetry endpoint.
        var signFor = Environment.GetEnvironmentVariable("SIGN_OTLP_FOR_REGION");
        var runtimeApi = Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API");
        var inLambda = Environment.GetEnvironmentVariable("AWS_LAMBDA_FUNCTION_NAME") is not null;

        var telemetry = builder.Services.AddOpenTelemetry().WithTracing(tracing =>
        {
            tracing.AddSource(Source.Name)
                .AddAspNetCoreInstrumentation()
                // Lambda's library fetches each request over HTTP. Those calls aren't ours, so leave them out.
                .AddHttpClientInstrumentation(options => options.FilterHttpRequestMessage =
                    request => runtimeApi is null || request.RequestUri?.Authority != runtimeApi)
                .AddNpgsql()
                .AddOtlpExporter(options =>
                {
                    if (signFor is null) return;
                    options.Protocol = OtlpExportProtocol.HttpProtobuf;
                    options.HttpClientFactory = () => new HttpClient(new SigV4Handler(signFor, "xray"));
                });
            // Lambda freezes the app as soon as it answers, so send before that. Must come after the exporter.
            if (inLambda && Environment.GetEnvironmentVariable("NO_FLUSH") is null)
                tracing.AddProcessor(services => new FlushWhenRequestEnds(services));
        });

        // On AWS, logs go to the console and CloudWatch collects them. At home, send them with the traces.
        if (signFor is null)
        {
            telemetry.WithMetrics(metrics => metrics.AddAspNetCoreInstrumentation().AddHttpClientInstrumentation().AddOtlpExporter());
            builder.Logging.AddOpenTelemetry(logging => logging.AddOtlpExporter());
        }
        else
        {
            builder.Logging.AddJsonConsole(options => options.IncludeScopes = true);
        }
    }
}

sealed class FlushWhenRequestEnds(IServiceProvider services) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        if (activity.Kind == ActivityKind.Server)
            services.GetRequiredService<TracerProvider>().ForceFlush(2_000);
    }
}

/// <summary>AWS Signature Version 4, using the credentials Lambda puts in the environment.</summary>
sealed class SigV4Handler(string region, string service) : DelegatingHandler(new SocketsHttpHandler())
{
    // The exporter uses the synchronous Send, so overriding only SendAsync would send unsigned requests.
    protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var body = new MemoryStream();
        request.Content?.CopyTo(body, null, cancellationToken);
        Sign(request, body.ToArray());
        return base.Send(request, cancellationToken);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Sign(request, request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken));
        return await base.SendAsync(request, cancellationToken);
    }

    private void Sign(HttpRequestMessage request, byte[] body)
    {
        string Env(string name) => Environment.GetEnvironmentVariable(name) ?? throw new InvalidOperationException($"{name} is not set");
        var now = DateTime.UtcNow;
        var (time, date) = (now.ToString("yyyyMMdd'T'HHmmss'Z'"), now.ToString("yyyyMMdd"));
        request.Headers.TryAddWithoutValidation("x-amz-date", time);
        if (Environment.GetEnvironmentVariable("AWS_SESSION_TOKEN") is { Length: > 0 } token)
            request.Headers.TryAddWithoutValidation("x-amz-security-token", token);

        var headers = request.Headers.Where(h => h.Key.StartsWith("x-am", StringComparison.OrdinalIgnoreCase) || h.Key.StartsWith("x-aws", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(h => h.Key.ToLowerInvariant(), h => string.Join(",", h.Value).Trim());
        headers["host"] = request.RequestUri!.Authority;
        var ordered = headers.OrderBy(h => h.Key, StringComparer.Ordinal).ToList();
        var names = string.Join(";", ordered.Select(h => h.Key));
        var canonical = string.Join("\n", request.Method.Method, request.RequestUri.AbsolutePath, request.RequestUri.Query.TrimStart('?'),
            string.Concat(ordered.Select(h => $"{h.Key}:{h.Value}\n")), names, Hex(SHA256.HashData(body)));
        var scope = $"{date}/{region}/{service}/aws4_request";
        var toSign = $"AWS4-HMAC-SHA256\n{time}\n{scope}\n{Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
        var key = new[] { date, region, service, "aws4_request" }.Aggregate(
            Encoding.UTF8.GetBytes("AWS4" + Env("AWS_SECRET_ACCESS_KEY")), (k, part) => HMACSHA256.HashData(k, Encoding.UTF8.GetBytes(part)));
        request.Headers.Authorization = new AuthenticationHeaderValue("AWS4-HMAC-SHA256",
            $"Credential={Env("AWS_ACCESS_KEY_ID")}/{scope}, SignedHeaders={names}, Signature={Hex(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(toSign)))}");
    }

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);
}
