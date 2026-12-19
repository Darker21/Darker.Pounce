using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pounce.Core.Sources;

public static class PriceSourceSetup
{
    /// <summary>Adds every source that's set up. Without a key, Canopy is left out and nothing asks it for anything.</summary>
    /// <param name="store">Where AWS keeps the key. Only tests need to change it.</param>
    public static async Task<IServiceCollection> AddPriceSourcesAsync(
        this IServiceCollection services, IConfiguration configuration, Func<IAmazonSimpleSystemsManagement>? store = null)
    {
        services.AddSingleton<IPriceSource, ManualEntry>().AddSingleton<IPriceSources, PriceSources>();
        if (await ReadCanopyKeyAsync(configuration, store ?? (() => new AmazonSimpleSystemsManagementClient())) is { } key)
            services.AddSingleton<IPriceSource>(_ => new Canopy(new HttpClient { Timeout = TimeSpan.FromSeconds(20) }, key));
        return services;
    }

    /// <summary>User secrets hold the key locally, and AWS Parameter Store holds it when deployed.</summary>
    private static async Task<string?> ReadCanopyKeyAsync(IConfiguration configuration, Func<IAmazonSimpleSystemsManagement> connect)
    {
        if (configuration["Canopy:ApiKey"] is { Length: > 0 } local) return local;
        if (configuration["Canopy:ApiKeyParameter"] is not { Length: > 0 } name) return null;
        try
        {
            using var store = connect();
            return (await store.GetParameterAsync(new GetParameterRequest { Name = name, WithDecryption = true })).Parameter.Value.Trim();
        }
        catch (ParameterNotFoundException)
        {
            return null;
        }
    }
}
