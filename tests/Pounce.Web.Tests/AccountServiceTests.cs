using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Pounce.Web.Login;

namespace Pounce.Web.Tests;

public class AccountServiceTests : WebTest
{
    private sealed class FakeApi(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(answer(request));
    }

    private static Task<Account> Ask(Func<HttpRequestMessage, HttpResponseMessage> answer) =>
        new AccountService(new HttpClient(new FakeApi(answer)) { BaseAddress = new Uri("https://pounce.example/") }).GetAsync();

    [Fact]
    public async Task Role_comes_from_the_api()
    {
        var account = await Ask(request =>
        {
            Assert.Equal("https://pounce.example/api/me", request.RequestUri!.ToString());
            return new HttpResponseMessage { Content = JsonContent.Create(new { role = "Owner" }) };
        });

        Assert.Equal(new Account(AccountState.Ready, "Owner"), account);
    }

    [Fact]
    public async Task Refusal_means_no_role_yet() =>
        Assert.Equal(AccountState.NoRole, (await Ask(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))).State);

    [Fact]
    public async Task Server_error_means_unavailable() =>
        Assert.Equal(AccountState.Unavailable, (await Ask(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))).State);

    [Fact]
    public async Task Lost_connection_means_unavailable() =>
        Assert.Equal(AccountState.Unavailable, (await Ask(_ => throw new HttpRequestException("offline"))).State);

    [Fact]
    public async Task Expired_login_goes_back_to_sign_in()
    {
        var expired = new AccessTokenResult(AccessTokenResultStatus.RequiresRedirect, new AccessToken(), "authentication/login",
            new InteractiveRequestOptions { Interaction = InteractionType.GetToken, ReturnUrl = "http://localhost/" });

        await Ask(_ => throw new AccessTokenNotAvailableException(Navigation, expired, []));

        AssertSentTo("authentication/login", InteractionType.GetToken);
    }
}
