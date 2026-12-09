using FieldSales.Directory.Contracts;
using FieldSales.ReferenceData;

namespace FieldSales.Web.Directory;

/// <summary>Contact and Location types, shown as reference-data lists on the Reference Data page.</summary>
public sealed partial class DirectoryApiClient
{
    private static string TypeList(string key) => "/directory/reference-data/" + Uri.EscapeDataString(key);

    public Task<DirectoryResult<ReferenceListViewModel>> TypeListAsync(string key, bool showArchived, CancellationToken ct) =>
        GetAsync<ReferenceListViewModel>($"{TypeList(key)}?showArchived={showArchived}", ct);

    public Task<DirectoryResult<ReferenceListItem>> TypeItemAsync(string key, Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<ReferenceListItem>($"{TypeList(key)}/{id}", ct), id, item => item.Id);

    public Task<DirectoryResult<DirectoryTypeChoice[]>> LocationTypeChoicesAsync(CancellationToken ct) =>
        GetAsync<DirectoryTypeChoice[]>("/directory/reference-data/location-types/choices", ct);

    public Task<DirectoryResult<DirectoryTypeChoice>> SaveTypeAsync(string key, Guid? id, SaveDirectoryTypeRequest request, CancellationToken ct) =>
        id is Guid existing
            ? SendJsonAsync<DirectoryTypeChoice>(HttpMethod.Put, $"{TypeList(key)}/{existing}", request, ct)
            : SendJsonAsync<DirectoryTypeChoice>(HttpMethod.Post, TypeList(key), request, ct);

    public Task<DirectoryResult<DirectoryTypeMutationResult>> RetireTypeAsync(string key, Guid id, ReferenceAction action, string? version,
        CancellationToken ct) =>
        SendJsonAsync<DirectoryTypeMutationResult>(HttpMethod.Post, $"{TypeList(key)}/{id}/retire", new RetireDirectoryTypeRequest(action, version), ct);
}
