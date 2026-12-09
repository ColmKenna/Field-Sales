using System.Net;
using System.Text;
using FieldSales.Api.Ordering;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Tests;

// WI-067 (T-7.1.1) increment 5: the release adapter sends one whole order and says whether the warehouse confirmed it, failed
// for now, or refused it. The warehouse here is a stub of its confirmed contract (MI-04).
[Trait("Category", "Unit")]
public sealed class WarehouseReleaseClientTests
{
    private static readonly Guid ReleaseId = new("0f8e6c1a-0000-0000-0000-000000000001");
    private const string Body = """{"releaseId":"0f8e6c1a-0000-0000-0000-000000000001","lines":[]}""";

    [Fact]
    public async Task Should_SendTheBodyUnchangedWithTheReleaseIdAndKey_When_Releasing()
    {
        StubWarehouse warehouse = new(_ => Json(HttpStatusCode.Created, $$"""{"releaseId":"{{ReleaseId}}","warehouseReference":"WH-1"}"""));

        await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        (HttpRequestMessage request, string body) = Assert.Single(warehouse.Received);
        Assert.Equal((HttpMethod.Post, "https://warehouse.test/api/releases", Body, "application/json"),
            (request.Method, request.RequestUri!.AbsoluteUri, body, request.Content!.Headers.ContentType!.MediaType));
        Assert.Equal(ReleaseId.ToString(), Assert.Single(request.Headers.GetValues(WarehouseReleaseClient.IdempotencyKeyHeader)));
        Assert.Equal("secret-key", Assert.Single(request.Headers.GetValues(WarehouseReleaseClient.ApiKeyHeader)));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Created)]
    public async Task Should_Confirm_When_TheWarehouseNamesTheReleaseAndGivesItsReference(HttpStatusCode status)
    {
        StubWarehouse warehouse = new(_ => Json(status, $$"""{"releaseId":"{{ReleaseId}}","warehouseReference":" WH-1 "}"""));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(new WarehouseSendResult(WarehouseSendOutcome.Confirmed, "WH-1"), result);
    }

    [Theory]
    [InlineData("""{"releaseId":"00000000-0000-0000-0000-000000000002","warehouseReference":"WH-1"}""")]
    [InlineData("""{"releaseId":"0f8e6c1a-0000-0000-0000-000000000001","warehouseReference":""}""")]
    [InlineData("""{"releaseId":"0f8e6c1a-0000-0000-0000-000000000001"}""")]
    [InlineData("""{"releaseId":"0f8e6c1a-0000-0000-0000-000000000001","warehouseReference":"WH-12345678901234567890123456789012345678901234567890123456789012345678901234567890123456789012345678901"}""")]
    [InlineData("accepted")]
    [InlineData("")]
    public async Task Should_NotConfirm_When_TheAcknowledgementDoesNotNameThisReleaseWithAReference(string acknowledgement)
    {
        StubWarehouse warehouse = new(_ => Json(HttpStatusCode.OK, acknowledgement));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(WarehouseSendOutcome.Rejected, result.Outcome);
        Assert.StartsWith($"The warehouse answered 200 without confirming release {ReleaseId}", result.Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout, WarehouseSendOutcome.Transient)]
    [InlineData(HttpStatusCode.TooManyRequests, WarehouseSendOutcome.Transient)]
    [InlineData(HttpStatusCode.InternalServerError, WarehouseSendOutcome.Transient)]
    [InlineData(HttpStatusCode.ServiceUnavailable, WarehouseSendOutcome.Transient)]
    [InlineData(HttpStatusCode.BadRequest, WarehouseSendOutcome.Rejected)]
    [InlineData(HttpStatusCode.Unauthorized, WarehouseSendOutcome.Rejected)]
    [InlineData(HttpStatusCode.UnprocessableEntity, WarehouseSendOutcome.Rejected)]
    public async Task Should_ClassifyTheFailure_When_TheWarehouseRefusesTheRequest(HttpStatusCode status, WarehouseSendOutcome expected)
    {
        StubWarehouse warehouse = new(_ => Json(status, """{"detail":"Unknown product P-1"}"""));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(expected, result.Outcome);
        Assert.Contains($"{(int)status}", result.Failure);
        Assert.Contains("Unknown product P-1", result.Failure);
    }

    [Fact]
    public async Task Should_RetryLater_When_TheWarehouseCannotBeReached()
    {
        StubWarehouse warehouse = new(_ => throw new HttpRequestException("Connection refused"));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(WarehouseSendOutcome.Transient, result.Outcome);
        Assert.Contains("Connection refused", result.Failure);
    }

    [Fact]
    public async Task Should_RetryLater_When_TheWarehouseDoesNotAnswerInTime()
    {
        StubWarehouse warehouse = new(_ => throw new TaskCanceledException("timed out", new TimeoutException()));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(new WarehouseSendResult(WarehouseSendOutcome.Transient, Failure: "The warehouse didn't answer in time."), result);
    }

    [Fact]
    public async Task Should_StopWithoutAnOutcome_When_TheCallerCancels()
    {
        using CancellationTokenSource cancelled = new();
        await cancelled.CancelAsync();
        StubWarehouse warehouse = new((_, ct) => throw new TaskCanceledException("canceled", null, ct));

        await Assert.ThrowsAsync<TaskCanceledException>(() => Client(warehouse).SendAsync(ReleaseId, Body, cancelled.Token));
    }

    [Fact]
    public async Task Should_KeepTheFailureShort_When_TheWarehouseSendsALongError()
    {
        StubWarehouse warehouse = new(_ => Json(HttpStatusCode.BadRequest, new string('x', 5000)));

        WarehouseSendResult result = await Client(warehouse).SendAsync(ReleaseId, Body, CancellationToken.None);

        Assert.Equal(500, result.Failure!.Length);
    }

    [Theory]
    [InlineData(false, "", "", true)]
    [InlineData(true, "https://warehouse.test/api/", "key", true)]
    [InlineData(true, "", "key", false)]
    [InlineData(true, "http://warehouse.test/api/", "key", false)]
    [InlineData(true, "warehouse.test/api", "key", false)]
    [InlineData(true, "https://warehouse.test/api/", " ", false)]
    public void Should_RequireAnHttpsAddressAndKey_When_ReleaseIsSwitchedOn(bool enabled, string address, string key, bool complete) =>
        Assert.Equal(complete, new WarehouseReleaseOptions { Enabled = enabled, BaseAddress = address, ApiKey = key }.IsComplete);

    private static WarehouseReleaseClient Client(StubWarehouse warehouse) =>
        new(new HttpClient(warehouse) { BaseAddress = new Uri("https://warehouse.test/api/") },
            Options.Create(new WarehouseReleaseOptions { Enabled = true, BaseAddress = "https://warehouse.test/api/", ApiKey = "secret-key" }));

    private static HttpResponseMessage Json(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class StubWarehouse(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public StubWarehouse(Func<HttpRequestMessage, HttpResponseMessage> answer)
            : this((request, _) => answer(request))
        {
        }

        public List<(HttpRequestMessage Request, string Body)> Received { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Received.Add((request, await request.Content!.ReadAsStringAsync(CancellationToken.None)));
            return answer(request, cancellationToken);
        }
    }
}
