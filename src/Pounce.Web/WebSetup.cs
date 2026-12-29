using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using MudBlazor.Services;
using Pounce.Web.Alerts;
using Pounce.Web.Budgets;
using Pounce.Web.Login;
using Pounce.Web.Products;

namespace Pounce.Web;

public static class WebSetup
{
    /// <param name="site">The address this site is served from.</param>
    public static IServiceCollection AddPounceWeb(this IServiceCollection services, SiteSettings settings, Uri site)
    {
        // On AWS the site and API share an address. Locally they don't.
        var api = settings.ApiAddress is null ? site : new Uri(settings.ApiAddress);

        services.AddMudServices();
        services.AddOidcAuthentication(options =>
        {
            options.ProviderOptions.Authority = settings.Login.Authority;
            options.ProviderOptions.ClientId = settings.Login.ClientId;
            options.ProviderOptions.ResponseType = "code";
            options.ProviderOptions.DefaultScopes.Add("email");
            options.UserOptions.NameClaim = "email";
            if (settings.Login.MetadataAddress is { } metadata)
                options.ProviderOptions.MetadataUrl = new Uri(site, metadata).ToString();
        });
        services.AddScoped<DraftStore>();
        services.AddScoped<IThisBrowser, ThisBrowser>();
        foreach (var client in new[]
        {
            services.AddHttpClient<IAccountService, AccountService>(http => http.BaseAddress = api),
            services.AddHttpClient<IProductSearch, ProductSearch>(http => http.BaseAddress = api),
            services.AddHttpClient<IProductWatches, ProductWatches>(http => http.BaseAddress = api),
            services.AddHttpClient<IAlertService, AlertService>(http => http.BaseAddress = api),
            services.AddHttpClient<IBudgetService, BudgetService>(http => http.BaseAddress = api),
            services.AddHttpClient<IAlertDestinations, AlertDestinations>(http => http.BaseAddress = api),
            services.AddHttpClient<INotificationBrowsers, NotificationBrowsers>(http => http.BaseAddress = api),
        })
        {
            // The token only ever goes to our own API.
            client.AddHttpMessageHandler(provider => provider.GetRequiredService<AuthorizationMessageHandler>()
                .ConfigureHandler([new Uri(api, "api/").ToString()]));
        }
        return services;
    }
}
