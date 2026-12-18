using System.ComponentModel.DataAnnotations;

namespace Pounce.Api.Login;

/// <summary>Which login provider to trust. Any OpenID Connect provider works: Cognito on AWS, Authentik at home.</summary>
public sealed class LoginOptions
{
    /// <summary>The provider's address. Its keys are read from here.</summary>
    [Required]
    public string Authority { get; set; } = "";

    /// <summary>The website's ID at the provider. Tokens made for anything else are refused.</summary>
    [Required]
    public string ClientId { get; set; } = "";

    /// <summary>The part of the token that lists someone's groups.</summary>
    [Required]
    public string RolesClaim { get; set; } = "cognito:groups";
}
