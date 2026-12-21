using System.Net;
using System.Net.Http.Json;
using Pounce.Web.Alerts;

namespace Pounce.Web.Tests;

public class AlertDestinationsClientTests
{
    private sealed class FakeApi(HttpStatusCode answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken))}".TrimEnd());
            return new HttpResponseMessage(answer)
            {
                Content = JsonContent.Create(new AlertDestinationList(true, null, new(true, "https://discord.com/x", null))),
            };
        }
    }

    private static (AlertDestinations Client, FakeApi Api) Make(HttpStatusCode answer)
    {
        var api = new FakeApi(answer);
        return (new AlertDestinations(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }), api);
    }

    [Fact]
    public async Task List_comes_from_the_api()
    {
        var (client, api) = Make(HttpStatusCode.OK);

        Assert.Equal(new AlertDestinationList(true, null, new(true, "https://discord.com/x", null)), await client.ListAsync());
        Assert.Equal(["GET /api/alert-destinations"], api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, ConnectResult.Connected)]
    [InlineData(HttpStatusCode.BadRequest, ConnectResult.Refused)]
    [InlineData(HttpStatusCode.NotFound, ConnectResult.Refused)]
    [InlineData(HttpStatusCode.InternalServerError, ConnectResult.NoAnswer)]
    public async Task Connecting_sends_the_code(HttpStatusCode answer, ConnectResult expected)
    {
        var (client, api) = Make(answer);

        Assert.Equal(expected, await client.ConnectDiscordAsync("the code"));
        Assert.Equal(["POST /api/alert-destinations/discord {\"code\":\"the code\"}"], api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted, TestOutcome.Sent)]
    [InlineData(HttpStatusCode.TooManyRequests, TestOutcome.TooSoon)]
    [InlineData(HttpStatusCode.ServiceUnavailable, TestOutcome.Failed)]
    [InlineData(HttpStatusCode.NotFound, TestOutcome.Failed)]
    [InlineData(HttpStatusCode.InternalServerError, TestOutcome.NoAnswer)]
    public async Task Testing_says_what_happened(HttpStatusCode answer, TestOutcome expected)
    {
        var (client, api) = Make(answer);
        var id = Guid.NewGuid();

        Assert.Equal(expected, await client.TestAsync(id));
        Assert.Equal([$"POST /api/alert-destinations/{id}/test"], api.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true, true)]
    [InlineData(HttpStatusCode.NotFound, true, false)]
    [InlineData(HttpStatusCode.Conflict, null, false)]
    [InlineData(HttpStatusCode.InternalServerError, null, null)]
    public async Task Disconnecting_and_undoing_say_whether_it_worked(HttpStatusCode answer, bool? disconnected, bool? undone)
    {
        var (client, api) = Make(answer);
        var id = Guid.NewGuid();

        Assert.Equal(disconnected, await client.DisconnectAsync(id));
        Assert.Equal(undone, await client.UndoDisconnectAsync(id));
        Assert.Equal([$"DELETE /api/alert-destinations/{id}", $"POST /api/alert-destinations/{id}/undo-disconnect"], api.Requests);
    }
}
