namespace Pounce.Web.Login;

/// <summary>
/// Read from settings.json when the site starts. The copy in this project is for your own computer and is never
/// published: each deployment writes its own. Anyone can read it, so it must never hold a secret.
/// </summary>
public sealed record SiteSettings(LoginSettings Login, string? ApiAddress = null);

/// <param name="Authority">The login provider's address.</param>
/// <param name="ClientId">This site's ID at the provider.</param>
/// <param name="MetadataAddress">
/// Where to read the provider's addresses, if not from the provider itself. Cognito needs this,
/// because its sign-out address isn't a standard one.
/// </param>
public sealed record LoginSettings(string Authority, string ClientId, string? MetadataAddress = null);
