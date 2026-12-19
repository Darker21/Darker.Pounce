using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using MudBlazor.Services;
using Pounce.Web;
using Pounce.Web.Login;
using Pounce.Web.Products;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var site = new Uri(builder.HostEnvironment.BaseAddress);
using var files = new HttpClient { BaseAddress = site };
var settings = await files.GetFromJsonAsync<SiteSettings>("settings.json")
    ?? throw new InvalidOperationException("settings.json is empty.");
// On AWS the site and API share an address. Locally they don't.
var api = settings.ApiAddress is null ? site : new Uri(settings.ApiAddress);

builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddMudServices();
builder.Services.AddOidcAuthentication(options =>
{
    options.ProviderOptions.Authority = settings.Login.Authority;
    options.ProviderOptions.ClientId = settings.Login.ClientId;
    options.ProviderOptions.ResponseType = "code";
    options.ProviderOptions.DefaultScopes.Add("email");
    options.UserOptions.NameClaim = "email";
    if (settings.Login.MetadataAddress is { } metadata)
        options.ProviderOptions.MetadataUrl = new Uri(site, metadata).ToString();
});
builder.Services.AddScoped<DraftStore>();
foreach (var client in new[]
{
    builder.Services.AddHttpClient<IAccountService, AccountService>(http => http.BaseAddress = api),
    builder.Services.AddHttpClient<IProductSearch, ProductSearch>(http => http.BaseAddress = api),
})
{
    // The token only ever goes to our own API.
    client.AddHttpMessageHandler(services => services.GetRequiredService<AuthorizationMessageHandler>()
        .ConfigureHandler([new Uri(api, "api/").ToString()]));
}

await builder.Build().RunAsync();
