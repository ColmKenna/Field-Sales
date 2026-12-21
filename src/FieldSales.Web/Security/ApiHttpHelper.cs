using System.Net;
using FieldSales.Web.Directory;

namespace FieldSales.Web.Security;

internal static class ApiHttpHelper
{
    public static async Task<DirectoryResult<T>> SendAsync<T>(
        HttpClient client,
        IHttpContextAccessor contexts,
        HttpMethod method,
        string path,
        HttpContent? content,
        Func<object?, bool> isUsable,
        Func<HttpResponseMessage, CancellationToken, Task<DirectoryResult<T>>> onFailure,
        CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, path) { Content = content };
        if (!await StaffApiTransport.AuthorizeAsync(request, contexts.HttpContext)) return new(HttpStatusCode.Unauthorized);
        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return await onFailure(response, ct);
            T? value = await response.Content.ReadFromJsonAsync<T>(ct);
            return isUsable(value) ? new(response.StatusCode, value) : new(HttpStatusCode.ServiceUnavailable);
        }
        catch (Exception exception) when (StaffApiTransport.IsOutage(exception, ct) || StaffApiTransport.IsUnreadable(exception))
        { return new(HttpStatusCode.ServiceUnavailable); }
    }
}
