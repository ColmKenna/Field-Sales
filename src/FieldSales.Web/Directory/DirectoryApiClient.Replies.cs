using FieldSales.Directory.Contracts;
using FieldSales.ReferenceData;
using FieldSales.Web.ReferenceData;

namespace FieldSales.Web.Directory;

public sealed partial class DirectoryApiClient
{
    /// <summary>Whether a reply has everything the pages read from it. A reply type with no checks is refused, so a new call
    /// can't skip them.</summary>
    private static bool IsUsable(object? value) => value switch
    {
        GeographyPage page => ValidGeographyPage(page),
        GeographyItem item => item.Name is not null && item.Version is not null,
        GeographyMutationResult result => result.Saved,
        GeographyImportResult imported => ValidImport(imported),
        DirectoryTypeMutationResult result => result.Saved,
        DirectoryTypeChoice[] types => types.All(ValidType),
        DirectoryTypeChoice type => ValidType(type),
        ReferenceListViewModel list => ReferenceDataReplyValidator.ValidReferenceList(list, requireVersion: true),
        ReferenceListItem item => ReferenceDataReplyValidator.ValidReferenceItem(item, requireVersion: true),
        CustomerSummary[] customers => ValidCustomers(customers),
        CustomerSearchResponse search => ValidCustomerSearch(search),
        CustomerDetails customer => ValidCustomer(customer),
        LocationDetails location => ValidLocation(location),
        ContactChoice[] contacts => contacts.All(ValidContact),
        ContactDetails contact => ValidContactDetails(contact),
        ContactLocationChoice[] locations => ValidContactLocations(locations),
        LocationContactsPage page => ValidLocationContacts(page),
        ContactMutationResult mutation => mutation.ContactId != Guid.Empty,
        MainContactRetirementResult retired => ValidRetirement(retired),
        TownChoice[] towns => towns.All(ValidTown),
        TownChoice town => ValidTown(town),
        _ => false
    };

    private static bool ValidImport(GeographyImportResult imported) => imported is
        { RegionsAdded: >= 0, CountiesAdded: >= 0, TownsAdded: >= 0, TownsAlreadyPresent: >= 0, TownCoordinatesUpdated: >= 0 };

    private static bool ValidGeographyPage(GeographyPage page) => page.Path is not null && page.Items is not null
        && page.Level is "regions" or "counties" or "towns"
        && page.Items.All(item => item is not null && item.Name is not null && item.Version is not null && item.Usage is not null)
        && page.Path.All(item => item is not null && item.Name is not null);

    private static bool ValidCustomers(IReadOnlyList<CustomerSummary> customers) =>
        customers.All(item => item is not null && item.Name is not null && item.LocationCount >= 1);

    private static bool ValidCustomerSearch(CustomerSearchResponse search) =>
        search.Items is not null && search.TotalCount >= 0 && search.Page >= 1 && search.PageSize >= 1
        && ValidCustomers(search.Items);

    private static bool ValidCustomer(CustomerDetails customer) => customer.Name is not null && customer.Version is not null
        && customer.Locations is { Count: > 0 } && customer.Locations.All(item => item is not null && item.Name is not null
            && item.Version is not null && ValidTown(item.Town) && (item.Type is null || ValidType(item.Type)));

    private static bool ValidLocation(LocationDetails location) => location.Name is not null && location.CustomerName is not null
        && location.CustomerId != Guid.Empty && location.Version is not null && ValidTown(location.Town)
        && (location.Type is null || ValidType(location.Type));

    private static bool ValidContactLocations(ContactLocationChoice[] locations) =>
        locations.All(item => item is not null && item.Id != Guid.Empty && item.Name is not null
            && item.CustomerName is not null && item.TownName is not null);

    private static bool ValidContactDetails(ContactDetails contact) => contact.Id != Guid.Empty && contact.Name is not null
        && ValidType(contact.Type) && Enum.IsDefined(contact.Status) && contact.Version is not null && contact.Locations is not null
        && contact.Locations.All(link => link is not null && link.LocationId != Guid.Empty && link.Name is not null
            && link.CustomerId != Guid.Empty && link.CustomerName is not null && ValidTown(link.Town) && link.LocationVersion is not null);

    private static bool ValidLocationContacts(LocationContactsPage page) => page.LocationId != Guid.Empty && page.LocationName is not null
        && page.LocationVersion is not null && page.InactiveCount >= 0 && page.Contacts is not null
        && page.Contacts.All(item => item is not null && ValidContact(item.Contact))
        && (page.MainContact is null || ValidContact(page.MainContact));

    private static bool ValidRetirement(MainContactRetirementResult retired) => retired.ContactId != Guid.Empty
        && retired.FlaggedLocations is not null && retired.FlaggedLocations.All(id => id != Guid.Empty);

    private static bool ValidConfirmation(MainContactConfirmation confirmation) => ValidContact(confirmation.Outgoing)
        && ValidContact(confirmation.Proposed) && confirmation.LocationVersion is not null;

    private static bool ValidTown(TownChoice? town) => town is not null && town.Id != Guid.Empty
        && town.Name is not null && town.Label is not null && town.CountyName is not null && town.RegionName is not null;

    private static bool ValidType(DirectoryTypeChoice? type) => type is not null && type.Id != Guid.Empty && type.Name is not null;

    private static bool ValidContact(ContactChoice? contact) => contact is not null && contact.Id != Guid.Empty
        && contact.Name is not null && ValidType(contact.Type) && Enum.IsDefined(contact.Status);
}
