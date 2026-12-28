using Amazon.CognitoIdentityProvider;
using Amazon.KeyManagementService;
using Amazon.SimpleEmailV2;
using Amazon.SimpleSystemsManagement;
using Amazon.SimpleSystemsManagement.Model;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pounce.Core.Alerts;

public static class AlertChannelSetup
{
    /// <summary>For one channel's Lambda, which is the only place with that channel's settings.</summary>
    public static IServiceCollection AddAlertChannel(this IServiceCollection services, string channel, IConfiguration configuration)
    {
        services.AddScoped<AlertSender>();
        return channel switch
        {
            "Email" => services
                .AddSingleton<IUserDirectory>(_ => new CognitoUserDirectory(new AmazonCognitoIdentityProviderClient(), Required(configuration, "Login:UserPoolId")))
                .AddSingleton<IEmailSender>(_ => new SesEmailSender(new AmazonSimpleEmailServiceV2Client(), Required(configuration, "Email:From")))
                .AddSingleton<IAlertChannel, EmailChannel>(),
            "Discord" => services.AddDiscordWebhooks(configuration).AddSingleton<IAlertChannel, DiscordChannel>(),
            _ => throw new InvalidOperationException($"There's no {channel} channel."),
        };
    }

    /// <summary>Reading or saving webhooks needs Discord:KeyId, the key that encrypts them.</summary>
    public static IServiceCollection AddDiscordWebhooks(this IServiceCollection services, IConfiguration configuration) => services
        .AddSingleton<ISecretBox>(_ => new KmsSecretBox(new AmazonKeyManagementServiceClient(), Required(configuration, "Discord:KeyId")))
        .AddSingleton(_ => new Discord(new HttpClient { Timeout = TimeSpan.FromSeconds(10) }));

    /// <summary>
    /// Pasting a webhook only needs the key that encrypts it. "Connect Discord" is added once the Owner has made Discord's
    /// app and saved its secret. User secrets hold it locally, and AWS Parameter Store holds it when deployed.
    /// </summary>
    /// <param name="store">Where AWS keeps the secret. Only tests need to change it.</param>
    public static async Task<IServiceCollection> AddDiscordConnectAsync(
        this IServiceCollection services, IConfiguration configuration, Func<IAmazonSimpleSystemsManagement>? store = null)
    {
        if (configuration["Discord:KeyId"] is not { Length: > 0 }) return services;
        services.AddDiscordWebhooks(configuration);
        if (configuration["Discord:ClientId"] is not { Length: > 0 } id
            || configuration["Discord:RedirectAddress"] is not { Length: > 0 } redirect
            || await ReadSecretAsync(configuration, store ?? (() => new AmazonSimpleSystemsManagementClient())) is not { } secret)
            return services;
        return services.AddSingleton(new DiscordApp(id, secret, redirect));
    }

    private static async Task<string?> ReadSecretAsync(IConfiguration configuration, Func<IAmazonSimpleSystemsManagement> connect)
    {
        if (configuration["Discord:ClientSecret"] is { Length: > 0 } local) return local;
        if (configuration["Discord:ClientSecretParameter"] is not { Length: > 0 } name) return null;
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

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set {key}");
}
