using Pounce.Core.Telemetry;

namespace Pounce.Tests.Telemetry;

public class AwsSigningHandlerTests
{
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2015, 8, 30, 12, 36, 0, TimeSpan.Zero);
    }

    private sealed class Capture : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            return new HttpResponseMessage();
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    // The published examples in AWS's Signature Version 4 test suite. The keys are AWS's made-up ones.
    [Theory]
    [InlineData("GET", "5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", false)]
    [InlineData("GET", "5fa00fa31553b73ebf1942676e86291e8372ff2a2260956d9b8aae1d763fbf31", true)]
    [InlineData("POST", "5da7c1a2acd57cee7505fc6676e4e544621c30862966e37dddb68e92efbe5d6b", false)]
    public async Task Signature_matches_the_AWS_examples(string method, string expected, bool synchronous)
    {
        var capture = new Capture();
        var handler = new AwsSigningHandler("service", "us-east-1", new FixedClock(), name => name switch
        {
            "AWS_ACCESS_KEY_ID" => "AKIDEXAMPLE",
            "AWS_SECRET_ACCESS_KEY" => "wJalrXUtnFEMI/K7MDENG+bPxRfiCYEXAMPLEKEY",
            _ => null,
        })
        { InnerHandler = capture };
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(new HttpMethod(method), "https://example.amazonaws.com/");

        if (synchronous) client.Send(request, TestContext.Current.CancellationToken);
        else await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.EndsWith($"Signature={expected}", capture.Request!.Headers.Authorization!.Parameter);
    }
}
