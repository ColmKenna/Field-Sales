using System.Net.Http.Headers;
using FieldSales.Directory.Contracts;
using FieldSales.ReferenceData;
using Microsoft.AspNetCore.WebUtilities;

namespace FieldSales.Web.Directory;

public sealed partial class DirectoryApiClient
{
    private const string Geography = "/directory/geography";

    public Task<DirectoryResult<GeographyPage>> PageAsync(Guid? regionId, Guid? countyId, bool showArchived, CancellationToken ct)
    {
        List<KeyValuePair<string, string?>> query = [];
        if (regionId is Guid region) query.Add(new("regionId", region.ToString()));
        if (countyId is Guid county) query.Add(new("countyId", county.ToString()));
        if (showArchived) query.Add(new("showArchived", "true"));
        return GetAsync<GeographyPage>(QueryHelpers.AddQueryString(Geography + "/", query), ct);
    }

    public Task<DirectoryResult<TownChoice[]>> TownChoicesAsync(CancellationToken ct) =>
        GetAsync<TownChoice[]>($"{Geography}/town-choices", ct);

    public Task<DirectoryResult<TownChoice>> TownReferenceAsync(Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<TownChoice>($"{Geography}/towns/{id}/reference", ct), id, town => town.Id);

    /// <summary><paramref name="level"/> is a <see cref="GeographyPage.Level"/>: regions, counties or towns.</summary>
    public Task<DirectoryResult<GeographyItem>> FindAsync(string level, Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<GeographyItem>($"{Geography}/{level}/{id}", ct), id, item => item.Id);

    public Task<DirectoryResult<GeographyMutationResult>> RetireAsync(string level, Guid id, ReferenceAction action, string? version,
        CancellationToken ct) =>
        SendJsonAsync<GeographyMutationResult>(HttpMethod.Post, $"{Geography}/{level}/{id}/retire", new RetireGeographyRequest(action, version), ct);

    public Task<DirectoryResult<GeographyItem>> CreateAsync(string level, string? name, Guid? parentId, decimal? latitude, decimal? longitude,
        CancellationToken ct) =>
        SendJsonAsync<GeographyItem>(HttpMethod.Post, $"{Geography}/{level}", new CreateGeographyRequest(name, parentId, latitude, longitude), ct);

    public Task<DirectoryResult<GeographyItem>> SetTownCoordinatesAsync(Guid id, SetTownCoordinatesRequest request, CancellationToken ct) =>
        SendJsonAsync<GeographyItem>(HttpMethod.Put, $"{Geography}/towns/{id}/coordinates", request, ct);

    public Task<DirectoryResult<GeographyItem>> RenameAsync(string level, Guid id, string? name, string? version, CancellationToken ct) =>
        SendJsonAsync<GeographyItem>(HttpMethod.Put, $"{Geography}/{level}/{id}/name", new RenameGeographyRequest(name, version), ct);

    public Task<DirectoryResult<GeographyImportResult>> ImportAsync(byte[] csv, CancellationToken ct)
    {
        var content = new ByteArrayContent(csv);
        content.Headers.ContentType = new MediaTypeHeaderValue("text/csv");
        return SendAsync<GeographyImportResult>(HttpMethod.Post, $"{Geography}/import", content, ct);
    }
}
