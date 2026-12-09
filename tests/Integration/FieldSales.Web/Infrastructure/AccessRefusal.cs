using System.Net;

namespace FieldSales.Web.Tests;

/// <summary>How a page answers when the API refuses access (403): through the site's access-denied flow, as catalogue
/// pages do, rather than with the API's bare status.</summary>
internal static class AccessRefusal
{
    public static void AssertRedirected(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains(response.Headers.Location?.AbsolutePath, new[] { "/AccessDenied", "/AccessChanged" });
    }
}
