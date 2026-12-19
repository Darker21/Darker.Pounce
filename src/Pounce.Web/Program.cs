using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Pounce.Web;
using Pounce.Web.Login;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

var site = new Uri(builder.HostEnvironment.BaseAddress);
using var files = new HttpClient { BaseAddress = site };
var settings = await files.GetFromJsonAsync<SiteSettings>("settings.json")
    ?? throw new InvalidOperationException("settings.json is empty.");

builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.AddPounceWeb(settings, site);

await builder.Build().RunAsync();
