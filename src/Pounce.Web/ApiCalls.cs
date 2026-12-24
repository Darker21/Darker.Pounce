using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;

namespace Pounce.Web;

/// <summary>Calls to the API that give an answer even when it can't be reached.</summary>
internal static class ApiCalls
{
    /// <returns>What's there, if anything, and whether there was a clear answer.</returns>
    public static async Task<(T? Found, bool Answered)> TryReadAsync<T>(this HttpClient api, string address) where T : class
    {
        try
        {
            return (await api.GetFromJsonAsync<T>(address), true);
        }
        catch (HttpRequestException missing) when (missing.StatusCode == HttpStatusCode.NotFound)
        {
            return (null, true);
        }
        catch (AccessTokenNotAvailableException expired)
        {
            // Their login ran out and couldn't be renewed, so they need to sign in again.
            expired.Redirect();
            return (null, false);
        }
        catch (Exception problem) when (problem is HttpRequestException or JsonException)
        {
            return (null, false);
        }
    }

    /// <returns>Null if there was no answer.</returns>
    public static async Task<HttpStatusCode?> TrySendAsync(this HttpClient api, HttpMethod method, string address, object? body = null) =>
        (await api.AskAsync<object>(method, address, body, read: false)).Status;

    /// <returns>What came back, if it worked. The status is null if there was no answer.</returns>
    public static Task<(HttpStatusCode? Status, T? Found)> TryAskAsync<T>(this HttpClient api, HttpMethod method, string address, object? body = null)
        where T : class => api.AskAsync<T>(method, address, body, read: true);

    private static async Task<(HttpStatusCode? Status, T? Found)> AskAsync<T>(
        this HttpClient api, HttpMethod method, string address, object? body, bool read) where T : class
    {
        try
        {
            using var request = new HttpRequestMessage(method, address) { Content = body is null ? null : JsonContent.Create(body) };
            using var response = await api.SendAsync(request);
            return (response.StatusCode, read && response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<T>() : null);
        }
        catch (AccessTokenNotAvailableException expired)
        {
            // Their login ran out and couldn't be renewed, so they need to sign in again.
            expired.Redirect();
            return (null, null);
        }
        catch (Exception problem) when (problem is HttpRequestException or JsonException)
        {
            return (null, null);
        }
    }
}
