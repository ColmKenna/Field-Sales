using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Authentication;

namespace FieldSales.Web.Security;

/// <summary>The steps every Staff API client shares: sending the signed-in user's access token, and telling a refusal,
/// an outage and an unreadable reply apart.</summary>
internal static class StaffApiTransport
{
    /// <summary>Sends an authorized request, decodes refusals with <paramref name="readRefusal"/>, validates successful
    /// replies with <paramref name="isUsable"/>, and maps outages or unreadable replies to 503.</summary>
    public static async Task<DirectoryResult<T>> SendAsync<T>(HttpClient client, HttpContext? context,
        HttpMethod method, string path, HttpContent? content,
        Func<object?, bool> isUsable,
        Func<HttpResponseMessage, CancellationToken, Task<DirectoryResult<T>>> readRefusal,
        CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, path) { Content = content };
        if (!await AuthorizeAsync(request, context)) return new(HttpStatusCode.Unauthorized);
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return IsRefusal(response.StatusCode) ? await readRefusal(response, ct) : new(response.StatusCode);
            T? value = await response.Content.ReadFromJsonAsync<T>(ct);
            return isUsable(value) ? new(response.StatusCode, value) : new(HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception exception) when (IsOutage(exception, ct) || IsUnreadable(exception))
        { return new(HttpStatusCode.ServiceUnavailable); }
    }
    /// <summary>Adds the signed-in user's access token as a bearer header. False when there is no request or token,
    /// in which case the caller answers 401 without calling the API.</summary>
    public static async Task<bool> AuthorizeAsync(HttpRequestMessage request, HttpContext? context)
    {
        string? token = context is null ? null : await RequestTokenAsync(context);
        if (string.IsNullOrWhiteSpace(token)) return false;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return true;
    }

    private static readonly object TokenKey = new();

    /// <summary>The request's access token, read once however many API calls the page makes at the same time. Reading it
    /// runs the request's authentication handlers, which are not safe to run concurrently, so the first call's read is
    /// shared with the rest.</summary>
    private static Task<string?> RequestTokenAsync(HttpContext context)
    {
        lock (context.Items)
        {
            if (context.Items[TokenKey] is not Task<string?> token)
            {
                token = context.GetTokenAsync(StaffTokenNames.AccessToken);
                context.Items[TokenKey] = token;
            }
            return token;
        }
    }

    /// <summary>The API refused the change and said why (400 or 409). Any other failure carries only its status.</summary>
    public static bool IsRefusal(HttpStatusCode status) => status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict;

    /// <summary>The API could not be reached in time. A timeout is an outage; the caller's own cancellation is not.</summary>
    public static bool IsOutage(Exception exception, CancellationToken ct) =>
        exception is HttpRequestException or Polly.Timeout.TimeoutRejectedException or Polly.CircuitBreaker.BrokenCircuitException
        || exception is OperationCanceledException && !ct.IsCancellationRequested;

    /// <summary>The API answered, but not with the JSON the client expects.</summary>
    public static bool IsUnreadable(Exception exception) => exception is JsonException or ArgumentException or NotSupportedException;
}
