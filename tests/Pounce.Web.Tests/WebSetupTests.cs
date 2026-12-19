using System.Net;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pounce.Web.Alerts;
using Pounce.Web.Login;
using Pounce.Web.Products;

namespace Pounce.Web.Tests;

/// <summary>How the real site is put together, without a browser, API or login provider.</summary>
public class WebSetupTests : WebTest
{
    private static readonly LoginSettings Login = new("https://login.example/pool", "pounce-web");

    private sealed class SignedIn : IAccessTokenProvider
    {
        public ValueTask<AccessTokenResult> RequestAccessToken() => new(new AccessTokenResult(
            AccessTokenResultStatus.Success, new AccessToken { Value = "made-up-token", Expires = DateTimeOffset.MaxValue }, null, null));

        public ValueTask<AccessTokenResult> RequestAccessToken(AccessTokenRequestOptions options) => RequestAccessToken();
    }

    private sealed class Sent : HttpMessageHandler
    {
        public List<(string Address, string? Token)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private readonly Sent _sent = new();

    private void SetUp(SiteSettings settings)
    {
        Services.AddPounceWeb(settings, new Uri("https://pounce.example/"));
        Services.AddScoped<IAccessTokenProvider, SignedIn>();
        Services.ConfigureHttpClientDefaults(client => client.ConfigurePrimaryHttpMessageHandler(() => _sent));
    }

    [Theory]
    [InlineData(null, "https://pounce.example/api/")]
    [InlineData("http://localhost:5100/", "http://localhost:5100/api/")]
    public async Task Every_call_to_the_api_is_signed_in(string? apiAddress, string api)
    {
        SetUp(new SiteSettings(Login, apiAddress));

        await Services.GetRequiredService<IAccountService>().GetAsync();
        await Services.GetRequiredService<IProductSearch>().SearchAsync("kettle");
        await Services.GetRequiredService<IProductWatches>().AddAsync(Guid.NewGuid(), []);
        await Services.GetRequiredService<IProductWatches>().ListAsync();
        await Services.GetRequiredService<IProductWatches>().StopAsync(Guid.Empty);
        await Services.GetRequiredService<IAlertService>().ListAsync();
        await Services.GetRequiredService<IAlertService>().ReadAllAsync(DateTimeOffset.UnixEpoch);

        Assert.Equal([api + "me", api + "products/search", api + "product-watches", api + "product-watches", api + $"product-watches/{Guid.Empty}", api + "alerts", api + "alerts/read-all"], _sent.Requests.Select(request => request.Address));
        Assert.All(_sent.Requests, request => Assert.Equal("Bearer made-up-token", request.Token));
    }

    [Theory]
    [InlineData(nameof(IAccountService))]
    [InlineData(nameof(IProductSearch))]
    [InlineData(nameof(IProductWatches))]
    [InlineData(nameof(IAlertService))]
    public async Task Token_never_goes_anywhere_else(string client)
    {
        SetUp(new SiteSettings(Login));
        using var http = Services.GetRequiredService<IHttpClientFactory>().CreateClient(client);

        await http.GetAsync("https://pounce.example/settings.json", Xunit.TestContext.Current.CancellationToken);
        await http.GetAsync("https://elsewhere.example/api/me", Xunit.TestContext.Current.CancellationToken);

        Assert.Equal([("https://pounce.example/settings.json", null), ("https://elsewhere.example/api/me", null)], _sent.Requests);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("login-provider.json", "https://pounce.example/login-provider.json")]
    public void Login_uses_the_sites_settings(string? metadata, string? expected)
    {
        SetUp(new SiteSettings(Login with { MetadataAddress = metadata }));

        var options = Services.GetRequiredService<IOptionsSnapshot<RemoteAuthenticationOptions<OidcProviderOptions>>>().Value;

        Assert.Equal(("https://login.example/pool", "pounce-web"), (options.ProviderOptions.Authority, options.ProviderOptions.ClientId));
        // "code" is the safe way to sign in from a browser. Others put the token in the address.
        Assert.Equal("code", options.ProviderOptions.ResponseType);
        Assert.Equal(expected, options.ProviderOptions.MetadataUrl);
    }
}
