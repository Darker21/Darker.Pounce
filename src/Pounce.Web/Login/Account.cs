using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Pounce.Web.Login;

public enum AccountState
{
    Ready,

    /// <summary>Signed in, but nobody has given them a role.</summary>
    NoRole,

    /// <summary>The API couldn't be reached or had a problem.</summary>
    Unavailable,
}

/// <summary>What the API says about the signed-in person. Only for display: the API checks roles itself.</summary>
public sealed record Account(AccountState State, string? Role = null);

public interface IAccountService
{
    Task<Account> GetAsync();
}

public sealed class AccountService(HttpClient api) : IAccountService
{
    private sealed record Me(string Role);

    public async Task<Account> GetAsync()
    {
        try
        {
            using var response = await api.GetAsync("api/me");
            if (response.StatusCode == HttpStatusCode.Forbidden) return new Account(AccountState.NoRole);
            response.EnsureSuccessStatusCode();
            var me = await response.Content.ReadFromJsonAsync<Me>();
            return new Account(AccountState.Ready, me?.Role);
        }
        catch (AccessTokenNotAvailableException expired)
        {
            // Their login ran out and couldn't be renewed, so they need to sign in again.
            expired.Redirect();
            return new Account(AccountState.Ready);
        }
        catch (HttpRequestException)
        {
            return new Account(AccountState.Unavailable);
        }
    }
}
