using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace Pounce.Core.Telemetry;

/// <summary>
/// Tracing for every part of the app. It's the same on AWS and at home: only environment variables differ.
/// <list type="bullet">
/// <item><c>OTEL_EXPORTER_OTLP_ENDPOINT</c>: where to send it. Without this, nothing is sent.</item>
/// <item><c>OTEL_EXPORTER_OTLP_HEADERS</c>: extra headers. Don't use the trace-specific names, which are ignored.</item>
/// <item><c>OTEL_SERVICE_NAME</c>: which part of Pounce this is.</item>
/// <item><c>TELEMETRY_SIGNING_REGION</c>: set on AWS only, where requests must be signed for X-Ray.</item>
/// </list>
/// </summary>
public static class PounceTelemetry
{
    /// <summary>Starts our own steps. Never tag them with keys, webhook addresses, emails or who is watching.</summary>
    public static readonly ActivitySource Source = new("Pounce");

    public static IServiceCollection AddPounceTelemetry(
        this IServiceCollection services,
        Action<TracerProviderBuilder>? configureTracing = null,
        Action<MeterProviderBuilder>? configureMetrics = null)
    {
        var signingRegion = Environment.GetEnvironmentVariable("TELEMETRY_SIGNING_REGION");
        var lambdaRuntime = Environment.GetEnvironmentVariable("AWS_LAMBDA_RUNTIME_API");
        var send = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));

        var telemetry = services.AddOpenTelemetry().WithTracing(tracing =>
        {
            tracing
                .AddSource(Source.Name)
                .AddSource("Npgsql")
                .AddHttpClientInstrumentation(options =>
                {
                    // Lambda's library fetches each request over HTTP. Those calls aren't ours.
                    options.FilterHttpRequestMessage = request => lambdaRuntime is null || request.RequestUri?.Authority != lambdaRuntime;
                    // Addresses can hold secrets: Discord's webhook token is in the path. Keep the host only.
                    options.EnrichWithHttpRequestMessage = (activity, request) =>
                        activity.SetTag("url.full", request.RequestUri?.GetLeftPart(UriPartial.Authority));
                });
            configureTracing?.Invoke(tracing);

            if (send)
                tracing.AddOtlpExporter(options => SignForAws(options, signingRegion));
            // This must come after the exporter, so the last step is already waiting to be sent.
            if (lambdaRuntime is not null)
                tracing.AddProcessor(provider => new FlushWhenRootEnds(() => provider.GetRequiredService<TracerProvider>().ForceFlush(2_000)));
        });

        if (signingRegion is not null)
        {
            // CloudWatch collects the console. Put the trace ID on every line, which only web apps do by default.
            services.AddLogging(logging => logging
                .Configure(options => options.ActivityTrackingOptions = ActivityTrackingOptions.TraceId | ActivityTrackingOptions.SpanId)
                .AddJsonConsole(options => options.IncludeScopes = true));
        }
        else if (send)
        {
            services.AddLogging(logging => logging.AddOpenTelemetry(options => options.AddOtlpExporter()));
            telemetry.WithMetrics(metrics =>
            {
                metrics.AddHttpClientInstrumentation();
                configureMetrics?.Invoke(metrics);
                metrics.AddOtlpExporter();
            });
        }
        return services;
    }

    private static void SignForAws(OtlpExporterOptions options, string? region)
    {
        if (region is null) return;
        options.Protocol = OtlpExportProtocol.HttpProtobuf;
        options.HttpClientFactory = () => new HttpClient(new AwsSigningHandler("xray", region) { InnerHandler = new SocketsHttpHandler() })
        {
            Timeout = TimeSpan.FromSeconds(2),
        };
    }
}
