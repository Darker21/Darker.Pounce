using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Pounce.Core.Telemetry;

namespace Pounce.Tests.Telemetry;

/// <summary>These change environment variables, which every test shares, so nothing else may run at the same time.</summary>
[CollectionDefinition(nameof(ChangesEnvironment), DisableParallelization = true)]
public class ChangesEnvironment;

[Collection(nameof(ChangesEnvironment))]
public sealed class TelemetryDestinationTests : IDisposable
{
    private readonly Dictionary<string, string?> _before = [];
    private readonly HttpListener _server = new();
    private readonly string _address;

    public TelemetryDestinationTests()
    {
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            _address = $"localhost:{((IPEndPoint)listener.LocalEndpoint).Port}";
        }
        _server.Prefixes.Add($"http://{_address}/");
        _server.Start();
    }

    public void Dispose()
    {
        _server.Close();
        foreach (var (name, value) in _before) Environment.SetEnvironmentVariable(name, value);
    }

    private void Set(string name, string? value)
    {
        _before.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    private void SetUpLikeLambda()
    {
        Set("AWS_LAMBDA_RUNTIME_API", "127.0.0.1:9");
        Set("TELEMETRY_SIGNING_REGION", "eu-west-2");
        Set("OTEL_EXPORTER_OTLP_ENDPOINT", $"http://{_address}");
        Set("OTEL_EXPORTER_OTLP_HEADERS", "x-aws-log-group=traces,x-aws-log-stream=api");
        Set("AWS_ACCESS_KEY_ID", "AKIDEXAMPLE");
        Set("AWS_SECRET_ACCESS_KEY", "made-up");
        Set("AWS_SESSION_TOKEN", "made-up-session");
    }

    [Fact]
    public async Task On_aws_a_signed_trace_is_sent_before_the_work_ends()
    {
        SetUpLikeLambda();
        await using var services = new ServiceCollection().AddPounceTelemetry().BuildServiceProvider();
        services.GetRequiredService<TracerProvider>();
        string? path = null;
        WebHeaderCollection headers = [];
        var answer = _server.GetContextAsync().ContinueWith(
            received =>
            {
                path = received.Result.Request.Url!.AbsolutePath;
                headers.Add(received.Result.Request.Headers);
                received.Result.Response.Close();
            },
            TestContext.Current.CancellationToken);

        using (PounceTelemetry.Source.StartActivity("work")) { }

        // Lambda pauses the app at this point, so it must already have arrived.
        Assert.Equal("/v1/traces", path);
        await answer;
        Assert.Equal("traces", headers["x-aws-log-group"]);
        Assert.Equal("made-up-session", headers["x-amz-security-token"]);
        Assert.StartsWith("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/", headers["Authorization"]);
        Assert.Contains("/eu-west-2/xray/aws4_request", headers["Authorization"]);
    }

    [Fact]
    public async Task Lambdas_own_calls_are_left_out()
    {
        Set("AWS_LAMBDA_RUNTIME_API", _address);
        Set("OTEL_EXPORTER_OTLP_ENDPOINT", null);
        var recorded = new List<System.Diagnostics.Activity>();
        await using var services = new ServiceCollection()
            .AddPounceTelemetry(tracing => tracing.AddInMemoryExporter(recorded)).BuildServiceProvider();
        services.GetRequiredService<TracerProvider>();
        var answer = _server.GetContextAsync().ContinueWith(t => t.Result.Response.Close(), TestContext.Current.CancellationToken);

        using (var client = new HttpClient())
            await client.GetAsync($"http://{_address}/2018-06-01/runtime/invocation/next", TestContext.Current.CancellationToken);
        await answer;

        Assert.DoesNotContain(recorded, a => a.TagObjects.Any(t => $"{t.Value}".Contains(_address)));
    }

    [Theory]
    [InlineData("home", true)]
    [InlineData("aws", false)]
    [InlineData("nowhere", false)]
    public async Task Metrics_are_only_sent_at_home(string place, bool sent)
    {
        if (place == "aws") SetUpLikeLambda();
        else
        {
            Set("TELEMETRY_SIGNING_REGION", null);
            Set("OTEL_EXPORTER_OTLP_ENDPOINT", place == "home" ? $"http://{_address}" : null);
            Set("OTEL_EXPORTER_OTLP_PROTOCOL", "http/protobuf");
            Set("OTEL_EXPORTER_OTLP_TIMEOUT", "200");
        }

        await using var services = new ServiceCollection().AddPounceTelemetry().BuildServiceProvider();
        services.GetService<ILoggerFactory>()?.CreateLogger("test").LogInformation("Hello");

        Assert.Equal(sent, services.GetService<MeterProvider>() is not null);
    }
}
