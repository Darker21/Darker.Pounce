using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Pounce.Api.Login;
using Pounce.Core.Users;

namespace Pounce.Tests.Login;

public class LoginTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private sealed record Me(string Role);

    [Theory]
    [InlineData("Member", "Member")]
    [InlineData("Admin", "Admin")]
    [InlineData("Owner", "Owner")]
    [InlineData("Member,Owner,something-else", "Owner")]
    public async Task Signed_in_person_gets_their_highest_role(string groups, string expected)
    {
        var me = await factory.CreateClient(ApiFactory.Token(groups.Split(','))).GetFromJsonAsync<Me>("/api/me", TestContext.Current.CancellationToken);

        Assert.Equal(expected, me!.Role);
    }

    [Fact]
    public async Task Nobody_gets_in_without_a_token() =>
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusWith(null));

    [Theory]
    [InlineData("")]
    [InlineData("owner")]
    [InlineData("something-else")]
    public async Task Signed_in_person_without_a_role_is_refused(string group) =>
        Assert.Equal(HttpStatusCode.Forbidden, await StatusWith(ApiFactory.Token([group])));

    public static TheoryData<string, string> BadTokens => new()
    {
        { "identity token", ApiFactory.Token(["Owner"], use: "id", clientId: null, audience: ApiFactory.ClientId) },
        { "made for another app", ApiFactory.Token(["Owner"], clientId: "another-app") },
        { "made for another app, with our audience", ApiFactory.Token(["Owner"], clientId: "another-app", audience: ApiFactory.ClientId) },
        { "made for nobody", ApiFactory.Token(["Owner"], clientId: null) },
        { "from another provider", ApiFactory.Token(["Owner"], issuer: "https://login.example/other") },
        { "expired", ApiFactory.Token(["Owner"], expiresIn: TimeSpan.FromMinutes(-5)) },
        { "signed by someone else", ApiFactory.Token(["Owner"], key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = "test" }) },
    };

    [Theory]
    [MemberData(nameof(BadTokens), DisableDiscoveryEnumeration = true)]
    public async Task Bad_tokens_are_refused(string reason, string token) =>
        Assert.True(await StatusWith(token) == HttpStatusCode.Unauthorized, reason);

    [Fact]
    public async Task Standard_audience_is_accepted_for_other_providers() =>
        Assert.Equal(HttpStatusCode.OK, await StatusWith(ApiFactory.Token(["Member"], clientId: null, audience: ApiFactory.ClientId)));

    [Theory]
    [InlineData(Role.Member, "Member", true)]
    [InlineData(Role.Admin, "Member", false)]
    [InlineData(Role.Admin, "Admin", true)]
    [InlineData(Role.Admin, "Owner", true)]
    [InlineData(Role.Owner, "Admin", false)]
    [InlineData(Role.Owner, "Owner", true)]
    public async Task Each_policy_lets_in_that_role_and_above(Role needed, string has, bool allowed)
    {
        var person = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new("cognito:groups", has)], "test"));

        var result = await factory.Services.GetRequiredService<IAuthorizationService>().AuthorizeAsync(person, null, needed.ToString());

        Assert.Equal(allowed, result.Succeeded);
    }

    [Theory]
    [InlineData("Production", "http://localhost:8090/pounce", false)]
    [InlineData("Staging", "http://localhost:8090/pounce", false)]
    [InlineData("Production", "", false)]
    [InlineData("Production", "https://login.example/pool", true)]
    [InlineData("Development", "http://localhost:8090/pounce", true)]
    public void Mock_login_server_only_works_in_development(string environment, string authority, bool starts)
    {
        // Runs the same startup check as the real app, but without a web server. A server that refuses to start can shut down
        // before the test reads why, which failed now and then.
        var builder = WebApplication.CreateEmptyBuilder(new() { EnvironmentName = environment });
        builder.Configuration.AddInMemoryCollection([new("Login:Authority", authority), new("Login:ClientId", ApiFactory.ClientId)]);
        builder.Services.AddPounceLogin();
        using var services = builder.Services.BuildServiceProvider();

        var problem = Record.Exception(() => services.GetRequiredService<IStartupValidator>().Validate());

        if (starts) Assert.Null(problem);
        else Assert.Contains("Authority", Assert.IsType<OptionsValidationException>(problem).Message);
    }

    [Fact]
    public void Only_the_health_check_is_open()
    {
        var open = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .Where(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            .Select(endpoint => ((RouteEndpoint)endpoint).RoutePattern.RawText);

        Assert.Equal(["/api/health"], open);
    }

    [Fact]
    public void Person_is_known_by_the_id_in_their_token()
    {
        Assert.Equal("person-1", CurrentUser(new Claim("sub", "person-1")).LoginId);
        // Anything saved without an ID would belong to nobody.
        Assert.Throws<InvalidOperationException>(() => CurrentUser(new Claim("email", "me@pounce.example")).LoginId);
        Assert.Throws<InvalidOperationException>(() => CurrentUser(new Claim("sub", "person-1")).Role);
    }

    private ICurrentUser CurrentUser(params Claim[] claims)
    {
        var request = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")) };
        factory.Services.GetRequiredService<IHttpContextAccessor>().HttpContext = request;
        return factory.Services.CreateScope().ServiceProvider.GetRequiredService<ICurrentUser>();
    }

    [Theory]
    [InlineData("Development", "http://localhost:5046", true)]
    [InlineData("Development", "https://elsewhere.example", false)]
    [InlineData("Production", "http://localhost:5046", false)]
    public async Task Only_the_local_website_can_call_from_another_address(string environment, string from, bool allowed)
    {
        using var api = new ApiFactory().WithWebHostBuilder(host => host.UseEnvironment(environment));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("Origin", from);

        var response = await api.CreateClient().SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(allowed, response.Headers.Contains("Access-Control-Allow-Origin"));
    }

    private async Task<HttpStatusCode> StatusWith(string? token)
    {
        using var client = token is null ? factory.CreateClient() : factory.CreateClient(token);
        return (await client.GetAsync("/api/me", TestContext.Current.CancellationToken)).StatusCode;
    }
}
