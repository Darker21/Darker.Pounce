using Microsoft.AspNetCore.Components;

namespace Pounce.Web.Login;

public static class SignInPages
{
    /// <summary>Asking the API for anything on these pages could start another sign-in and stop the first one from finishing.</summary>
    public static bool IsSigningInOrOut(this NavigationManager navigation) =>
        navigation.ToBaseRelativePath(navigation.Uri).StartsWith("authentication/", StringComparison.OrdinalIgnoreCase);
}
