using FieldSales.Directory.Contracts;

namespace FieldSales.Web.Directory;

public sealed partial class DirectoryApiClient
{
    public Task<DirectoryResult<ContactDetails>> ContactAsync(Guid id, CancellationToken ct) =>
        ExpectingAsync(GetAsync<ContactDetails>($"/directory/contacts/{id}", ct), id, contact => contact.Id);

    public Task<DirectoryResult<ContactChoice[]>> ContactChoicesAsync(CancellationToken ct) =>
        GetAsync<ContactChoice[]>("/directory/contacts/choices", ct);

    public Task<DirectoryResult<DirectoryTypeChoice[]>> ContactTypeChoicesAsync(CancellationToken ct) =>
        GetAsync<DirectoryTypeChoice[]>("/directory/contacts/type-choices", ct);

    public Task<DirectoryResult<ContactLocationChoice[]>> ContactLocationChoicesAsync(CancellationToken ct) =>
        GetAsync<ContactLocationChoice[]>("/directory/contacts/location-choices", ct);

    public Task<DirectoryResult<LocationContactsPage>> LocationContactsAsync(Guid id, bool showInactive, CancellationToken ct) =>
        ExpectingAsync(GetAsync<LocationContactsPage>($"/directory/locations/{id}/contacts?showInactive={showInactive}", ct),
            id, page => page.LocationId);

    public Task<DirectoryResult<ContactDetails>> CreateContactAsync(CreateContactRequest request, CancellationToken ct) =>
        SendJsonAsync<ContactDetails>(HttpMethod.Post, "/directory/contacts", request, ct);

    public Task<DirectoryResult<ContactDetails>> EditContactAsync(Guid id, EditContactRequest request, CancellationToken ct) =>
        SendJsonAsync<ContactDetails>(HttpMethod.Put, $"/directory/contacts/{id}", request, ct);

    public Task<DirectoryResult<ContactMutationResult>> RemoveContactAsync(Guid locationId, Guid contactId,
        RemoveLocationContactRequest request, CancellationToken ct) =>
        SendJsonAsync<ContactMutationResult>(HttpMethod.Post, $"/directory/locations/{locationId}/contacts/{contactId}/remove", request, ct);

    public Task<DirectoryResult<MainContactRetirementResult>> RetireContactAsync(Guid id, RetireMainContactRequest request, CancellationToken ct) =>
        SendJsonAsync<MainContactRetirementResult>(HttpMethod.Post, $"/directory/contacts/{id}/retire", request, ct);

    public Task<DirectoryResult<ContactMutationResult>> LinkContactAsync(Guid locationId, LinkContactRequest request, CancellationToken ct) =>
        SendJsonAsync<ContactMutationResult>(HttpMethod.Post, $"/directory/locations/{locationId}/contacts", request, ct);

    /// <summary>A 409 may carry the API's <see cref="MainContactConfirmation"/>: the replacement it needs confirmed.</summary>
    public Task<DirectoryResult<ContactMutationResult>> SetMainContactAsync(Guid locationId, SetMainContactRequest request, CancellationToken ct) =>
        SendJsonAsync<ContactMutationResult>(HttpMethod.Post, $"/directory/locations/{locationId}/main-contact", request, ct);
}
