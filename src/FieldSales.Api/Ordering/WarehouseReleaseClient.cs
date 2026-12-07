using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

/// <summary>The warehouse's release endpoint, from the <c>WarehouseRelease</c> configuration section (T-7.1.1, MI-04).</summary>
/// <remarks>Off as shipped: nothing is sent until the warehouse's endpoint, acknowledgement and de-duplication by release id
/// have been confirmed. The API key comes from the secret store, never from a committed file.</remarks>
public sealed class WarehouseReleaseOptions
{
    public const string Section = "WarehouseRelease";

    public bool Enabled { get; set; }

    /// <summary>The warehouse API's base address, such as <c>https://warehouse.example/api/</c>.</summary>
    public string BaseAddress { get; set; } = "";

    public string ApiKey { get; set; } = "";

    /// <summary>How long one attempt may take before it counts as a transient failure. Default 30 seconds.</summary>
    [Range(1, 300)]
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>Whether a switched-on release has somewhere to send to and a key to send with.</summary>
    public bool IsComplete => !Enabled
        || (Uri.TryCreate(BaseAddress, UriKind.Absolute, out Uri? address) && address.Scheme == Uri.UriSchemeHttps
            && !string.IsNullOrWhiteSpace(ApiKey));
}

/// <summary>How one attempt to send a release ended.</summary>
public enum WarehouseSendOutcome
{
    /// <summary>The warehouse confirmed this release id and gave its reference.</summary>
    Confirmed,
    /// <summary>Not known to have arrived; the same id and body are sent again later.</summary>
    Transient,
    /// <summary>The warehouse refused it, or answered in a way that doesn't confirm it; Operations must look.</summary>
    Rejected
}

public sealed record WarehouseSendResult(WarehouseSendOutcome Outcome, string? WarehouseReference = null, string? Failure = null);

/// <summary>Sends one whole-order release to the warehouse (T-7.1.1) and says how it ended. It never retries itself: the
/// caller decides when to send again, always with the same id and body, which the warehouse de-duplicates by release id.</summary>
/// <remarks>The warehouse's confirmed contract (MI-04, 2026-12-07): <c>POST releases</c> with the release as JSON, the release id in
/// <c>Idempotency-Key</c> and the key in <c>X-Api-Key</c>; a success names the release and gives the warehouse's reference.</remarks>
public sealed class WarehouseReleaseClient(HttpClient http, IOptions<WarehouseReleaseOptions> options)
{
    public const string ReleasesPath = "releases";
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string ApiKeyHeader = "X-Api-Key";
    private const int MaximumFailureLength = 500;

    public async Task<WarehouseSendResult> SendAsync(Guid releaseId, string body, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, ReleasesPath)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Add(IdempotencyKeyHeader, releaseId.ToString());
        request.Headers.Add(ApiKeyHeader, options.Value.ApiKey);
        try
        {
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken);
            return await ReadAsync(releaseId, response, cancellationToken);
        }
        catch (HttpRequestException error)
        {
            return new(WarehouseSendOutcome.Transient, Failure: $"The warehouse couldn't be reached: {error.Message}");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new(WarehouseSendOutcome.Transient, Failure: "The warehouse didn't answer in time.");
        }
    }

    private static async Task<WarehouseSendResult> ReadAsync(Guid releaseId, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.IsSuccessStatusCode)
            // A reference too long to keep would leave a confirmed release looking unconfirmed, so it doesn't confirm.
            return Confirmation(text) is { } confirmation && confirmation.ReleaseId == releaseId
                    && !string.IsNullOrWhiteSpace(confirmation.WarehouseReference)
                    && confirmation.WarehouseReference.Trim().Length <= OrderReleaseRequest.MaximumReferenceLength
                ? new(WarehouseSendOutcome.Confirmed, confirmation.WarehouseReference.Trim())
                : new(WarehouseSendOutcome.Rejected, Failure: Describe(
                    $"The warehouse answered {(int)response.StatusCode} without confirming release {releaseId}", text));
        bool transient = response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests
            || (int)response.StatusCode >= 500;
        return new(transient ? WarehouseSendOutcome.Transient : WarehouseSendOutcome.Rejected,
            Failure: Describe($"The warehouse answered {(int)response.StatusCode} {response.ReasonPhrase}", text));
    }

    private static WarehouseReleaseConfirmation? Confirmation(string text)
    {
        try { return JsonSerializer.Deserialize(text, WarehouseJsonContext.Default.WarehouseReleaseConfirmation); }
        catch (JsonException) { return null; }
    }

    private static string Describe(string summary, string body)
    {
        string described = string.IsNullOrWhiteSpace(body) ? $"{summary}." : $"{summary}: {body.Trim()}";
        return described.Length <= MaximumFailureLength ? described : described[..MaximumFailureLength];
    }
}
