using System.Security.Claims;
using Microsoft.Extensions.Options;
using Pounce.Core.Users;

namespace Pounce.Api.Login;

internal sealed class CurrentUser(IHttpContextAccessor http, IOptions<LoginOptions> login) : ICurrentUser
{
    private ClaimsPrincipal Person => http.HttpContext?.User ?? throw new InvalidOperationException("There's no request.");

    public string LoginId => Person.FindFirstValue("sub") ?? throw new InvalidOperationException("Nobody is signed in.");

    public Role Role => FindRole(Person, login.Value.RolesClaim) ?? throw new InvalidOperationException("This person has no role.");

    /// <summary>The highest role in the token, or null if it has none. Other groups are ignored.</summary>
    internal static Role? FindRole(ClaimsPrincipal person, string rolesClaim)
    {
        Role? highest = null;
        foreach (var role in Enum.GetValues<Role>())
        {
            if (person.HasClaim(rolesClaim, role.ToString())) highest = role;
        }
        return highest;
    }
}
