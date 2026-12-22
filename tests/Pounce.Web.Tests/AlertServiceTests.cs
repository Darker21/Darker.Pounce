using System.Net;
using Pounce.Web.Alerts;

namespace Pounce.Web.Tests;

public class AlertServiceTests
{
    private sealed class FakeApi(HttpStatusCode answer) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            return Task.FromResult(new HttpResponseMessage(answer));
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent, true)]
    [InlineData(HttpStatusCode.Conflict, false)]
    [InlineData(HttpStatusCode.NotFound, false)]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    public async Task Telling_people_says_whether_it_worked(HttpStatusCode answer, bool? expected)
    {
        var api = new FakeApi(answer);
        var id = Guid.NewGuid();

        Assert.Equal(expected, await new AlertService(new HttpClient(api) { BaseAddress = new Uri("https://pounce.example/") }).ForwardAsync(id));
        Assert.Equal([$"POST /api/alerts/{id}/forward"], api.Requests);
    }
}
