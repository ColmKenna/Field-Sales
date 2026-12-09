using System.Net;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Security;

namespace FieldSales.Web.Directory;

/// <summary>Calls the Staff API's Directory routes for the head office pages. Every call answers with a usable value or the
/// failure's status; the calls are grouped by area in the other <c>DirectoryApiClient.*.cs</c> files.</summary>
public sealed partial class DirectoryApiClient(HttpClient client, IHttpContextAccessor contexts)
{
    private sealed record ApiError(string Error, string? Field = null, bool RequiresDuplicateConfirmation = false,
        MainContactConfirmation? Confirmation = null);

    private Task<DirectoryResult<T>> GetAsync<T>(string path, CancellationToken ct) => SendAsync<T>(HttpMethod.Get, path, null, ct);

    private Task<DirectoryResult<T>> SendJsonAsync<T>(HttpMethod method, string path, object body, CancellationToken ct) =>
        SendAsync<T>(method, path, JsonContent.Create(body), ct);

    /// <summary>A read whose reply must be about the record asked for; a reply about another record is unusable.</summary>
    private static async Task<DirectoryResult<T>> ExpectingAsync<T>(Task<DirectoryResult<T>> read, Guid id, Func<T, Guid> idOf)
    {
        DirectoryResult<T> result = await read;
        return result.Success && idOf(result.Value!) != id ? new(HttpStatusCode.ServiceUnavailable) : result;
    }

    private async Task<DirectoryResult<T>> SendAsync<T>(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, path) { Content = content };
        if (!await StaffApiTransport.AuthorizeAsync(request, contexts.HttpContext)) return new(HttpStatusCode.Unauthorized);
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return await FailureAsync<T>(response, ct);
            T? value = await response.Content.ReadFromJsonAsync<T>(ct);
            return IsUsable(value) ? new(response.StatusCode, value) : new(HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception exception) when (StaffApiTransport.IsOutage(exception, ct) || StaffApiTransport.IsUnreadable(exception))
        { return new(HttpStatusCode.ServiceUnavailable); }
    }

    /// <summary>A refusal (400 or 409) carries the API's message; any other failure carries only its status.</summary>
    private static async Task<DirectoryResult<T>> FailureAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (!StaffApiTransport.IsRefusal(response.StatusCode)) return new(response.StatusCode);
        var error = await response.Content.ReadFromJsonAsync<ApiError>(ct);
        return new(response.StatusCode, Error: error?.Error ?? "This change could not be saved.",
            Field: error?.Field, RequiresDuplicateConfirmation: error?.RequiresDuplicateConfirmation == true,
            Confirmation: error?.Confirmation is { } confirmation && ValidConfirmation(confirmation) ? confirmation : null);
    }
}
