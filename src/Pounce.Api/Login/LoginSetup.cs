using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Pounce.Core.Users;

namespace Pounce.Api.Login;

public static class LoginSetup
{
    /// <summary>
    /// Every endpoint needs at least a Member unless it says otherwise, so one can't be left open by accident.
    /// For more, use <c>RequireAuthorization(nameof(Role.Owner))</c>.
    /// </summary>
    public static IServiceCollection AddPounceLogin(this IServiceCollection services)
    {
        services.AddOptions<LoginOptions>().BindConfiguration("Login").ValidateDataAnnotations()
            // The mock login server uses plain HTTP, so this also stops a deployed API from ever trusting it.
            .Validate<IHostEnvironment>(
                (login, environment) => environment.IsDevelopment() || login.Authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase),
                "Login:Authority must start with https:// outside development.")
            .ValidateOnStart();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, CurrentUser>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<LoginOptions>, IHostEnvironment>((jwt, login, environment) =>
            {
                var clientId = login.Value.ClientId;
                jwt.Authority = login.Value.Authority;
                jwt.RequireHttpsMetadata = !environment.IsDevelopment();
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters.ValidateIssuer = true;
                jwt.TokenValidationParameters.ClockSkew = TimeSpan.FromMinutes(1);
                jwt.TokenValidationParameters.AudienceValidator = (audiences, token, _) =>
                    token is JsonWebToken read && IsForUs(read, audiences, clientId);
            });

        services.AddOptions<AuthorizationOptions>().Configure<IOptions<LoginOptions>>((authorization, login) =>
        {
            foreach (var role in Enum.GetValues<Role>())
                authorization.AddPolicy(role.ToString(), AtLeast(role, login.Value.RolesClaim));
            authorization.FallbackPolicy = authorization.DefaultPolicy = AtLeast(Role.Member, login.Value.RolesClaim);
        });
        services.AddAuthorization();
        return services;
    }

    private static AuthorizationPolicy AtLeast(Role role, string rolesClaim) => new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .RequireAssertion(context => CurrentUser.FindRole(context.User, rolesClaim) >= role)
        .Build();

    /// <summary>
    /// Cognito's access tokens name the website in "client_id". Other providers use the standard "aud".
    /// Cognito's identity tokens are only for the website to read, so they're refused here.
    /// </summary>
    private static bool IsForUs(JsonWebToken token, IEnumerable<string>? audiences, string clientId)
    {
        if (token.TryGetPayloadValue<string>("token_use", out var use) && use != "access") return false;
        if (token.TryGetPayloadValue<string>("client_id", out var client)) return client == clientId;
        return audiences?.Contains(clientId) ?? false;
    }
}
