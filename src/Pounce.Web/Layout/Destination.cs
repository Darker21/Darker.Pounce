using Microsoft.AspNetCore.Components.Routing;
using MudBlazor;

namespace Pounce.Web.Layout;

/// <summary>The site's main pages. The side nav lists them on a computer, and a menu does on a phone.</summary>
public sealed record Destination(string Name, string Address, string Icon, NavLinkMatch Match = NavLinkMatch.Prefix)
{
    /// <param name="role">Null until the API has said. It checks the role itself, so this only decides what to show.</param>
    public static IEnumerable<Destination> For(string? role)
    {
        yield return new("Watch list", "", Icons.Material.Outlined.FormatListBulleted, NavLinkMatch.All);
        yield return new("Add products", "add", Icons.Material.Outlined.Add);
        yield return new("Where alerts go", "alerts", Icons.Material.Outlined.NotificationsActive);
        if (role == "Owner") yield return new("Budget", "budget", Icons.Material.Outlined.Savings);
    }
}
