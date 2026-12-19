using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;
using Pounce.Core.Telemetry;

namespace Pounce.Tests.Telemetry;

public class PounceTelemetryTests
{
    [Fact]
    public async Task Secrets_in_outgoing_addresses_are_never_recorded()
    {
        using var server = new HttpListener();
        var address = $"http://localhost:{FreePort()}/";
        server.Prefixes.Add(address);
        server.Start();
        var answer = server.GetContextAsync().ContinueWith(t => t.Result.Response.Close(), TestContext.Current.CancellationToken);

        var recorded = new List<Activity>();
        await using var services = new ServiceCollection()
            .AddPounceTelemetry(tracing => tracing.AddInMemoryExporter(recorded))
            .BuildServiceProvider();
        var provider = services.GetRequiredService<TracerProvider>();

        using (var client = new HttpClient())
            await client.GetAsync($"{address}webhooks/PATH-SECRET?api_key=QUERY-SECRET", TestContext.Current.CancellationToken);
        await answer;
        provider.ForceFlush();
        // Other tests' calls are recorded too, so stop before reading the list.
        await services.DisposeAsync();

        var call = Assert.Single(recorded, a => a.TagObjects.Any(t => t.Key == "url.full" && $"{t.Value}/" == address));
        var everything = call.DisplayName + string.Join("|", call.TagObjects.Select(t => $"{t.Key}={t.Value}"));
        Assert.DoesNotContain("SECRET", everything);
    }

    [Fact]
    public void Everything_is_sent_when_the_outermost_step_ends()
    {
        using var source = new ActivitySource("flush-test");
        var sent = new List<Activity>();
        TracerProvider? provider = null;
        var flushes = 0;
        using (provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new BatchActivityExportProcessor(new InMemoryExporter<Activity>(sent), scheduledDelayMilliseconds: 60_000))
            .AddProcessor(new FlushWhenRootEnds(() => { flushes++; provider!.ForceFlush(); }))
            .Build())
        {
            using (source.StartActivity("outer"))
            {
                using (source.StartActivity("inner")) { }
                Assert.Empty(sent);
            }

            Assert.Equal(["inner", "outer"], sent.Select(a => a.DisplayName));
            Assert.Equal(1, flushes);
        }
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
