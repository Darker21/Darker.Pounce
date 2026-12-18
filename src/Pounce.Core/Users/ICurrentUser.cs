namespace Pounce.Core.Users;

/// <summary>Whoever is making this request. The rest of the app uses this, so it doesn't depend on a login provider.</summary>
public interface ICurrentUser
{
    /// <summary>The login provider's ID for this person. Use the app's own user ID for anything that's stored.</summary>
    string LoginId { get; }

    Role Role { get; }
}
