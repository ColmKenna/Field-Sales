using System.Net;
using System.Net.Http.Json;

namespace FieldSales.Web.Tests;

internal sealed class PageApiHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
{
    public List<HttpMethod> Methods { get; } = [];

    public static HttpResponseMessage Json<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = JsonContent.Create(body) };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Methods.Add(request.Method);
        return Task.FromResult(reply(request));
    }
}
