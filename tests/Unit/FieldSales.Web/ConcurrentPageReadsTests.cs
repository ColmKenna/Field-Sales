using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Directory;
using FieldSales.Web.Pages.HeadOffice.Contacts;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using LocationDetailModel = FieldSales.Web.Pages.HeadOffice.Locations.DetailModel;

namespace FieldSales.Web.Tests;

/// <summary>Pages read independent APIs at the same time, share one read of the access token and still report the first
/// failure in the order they check their reads.</summary>
[Trait("Category", "Unit")]
public sealed class ConcurrentPageReadsTests
{
    [Fact]
    public async Task Should_SendTheTokenOnEveryCallAndAuthenticateOnce_When_APageReadsSeveralApisAtOnce()
    {
        using var handler = new GatedHandler(3, _ => Json(HttpStatusCode.OK, Array.Empty<DirectoryTypeChoice>()));
        using var host = new StaffApiTestHost(handler);
        var client = host.CreateDirectoryClient();

        DirectoryResult<DirectoryTypeChoice[]>[] reads = await Task.WhenAll(client.LocationTypeChoicesAsync(default),
            client.ContactTypeChoicesAsync(default), client.LocationTypeChoicesAsync(default));

        Assert.All(reads, read => Assert.True(read.Success));
        Assert.Equal(1, host.Authentications);
        Assert.Equal(["server-held-access-token", "server-held-access-token", "server-held-access-token"], handler.Tokens);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, HttpStatusCode.ServiceUnavailable, typeof(NotFoundResult))]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.NotFound, typeof(ForbidResult))]
    public async Task Should_ReportTheLocationFailureFirst_When_LocationDetailReadsFailTogether(HttpStatusCode location,
        HttpStatusCode others, Type expected)
    {
        Guid id = Guid.NewGuid();
        using var handler = new GatedHandler(4, request =>
            request.RequestUri!.AbsolutePath == $"/directory/locations/{id}" ? new(location) : new HttpResponseMessage(others));
        using var host = new StaffApiTestHost(handler);
        var page = new LocationDetailModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        IActionResult result = await page.OnGetAsync(id);

        Assert.IsType(expected, result);
        Assert.Equal(4, handler.Tokens.Count);
    }

    [Fact]
    public async Task Should_ReportTheRosterFailureBeforeTheChoices_When_LinkingFromAShopAndEveryReadFails()
    {
        Guid shop = Guid.NewGuid();
        using var handler = new GatedHandler(3, request => request.RequestUri!.AbsolutePath == $"/directory/locations/{shop}/contacts"
            ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var host = new StaffApiTestHost(handler);
        var page = new LinkModel(host.CreateDirectoryClient()) { PageContext = Context(host), LocationId = shop };

        Assert.IsType<NotFoundResult>(await page.OnGetAsync());
    }

    [Fact]
    public async Task Should_ShowTheChoices_When_LinkingWithoutAShop()
    {
        using var handler = new GatedHandler(2, request => request.RequestUri!.AbsolutePath == "/directory/contacts/choices"
            ? Json(HttpStatusCode.OK, Array.Empty<ContactChoice>()) : Json(HttpStatusCode.OK, Array.Empty<ContactLocationChoice>()));
        using var host = new StaffApiTestHost(handler);
        var page = new LinkModel(host.CreateDirectoryClient()) { PageContext = Context(host) };

        Assert.IsType<PageResult>(await page.OnGetAsync());
        Assert.Empty(page.Contacts);
        Assert.Empty(page.Locations);
    }

    private static PageContext Context(StaffApiTestHost host) => new() { HttpContext = host.HttpContextAccessor.HttpContext! };

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) => new(status) { Content = JsonContent.Create(value) };

    /// <summary>Answers no request until the expected number have arrived, so reads made one after another time out instead
    /// of passing.</summary>
    private sealed class GatedHandler(int expected, Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        private readonly TaskCompletionSource _allArrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly ConcurrentQueue<string?> _tokens = new();

        public IReadOnlyList<string?> Tokens => [.. _tokens];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            _tokens.Enqueue(request.Headers.Authorization?.Parameter);
            if (_tokens.Count >= expected) _allArrived.TrySetResult();
            await _allArrived.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
            return reply(request);
        }
    }
}
