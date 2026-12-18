namespace Pounce.Core.Users;

/// <summary>What someone may do. Each role can also do everything the ones before it can.</summary>
public enum Role
{
    Member = 1,
    Admin = 2,
    Owner = 3,
}
