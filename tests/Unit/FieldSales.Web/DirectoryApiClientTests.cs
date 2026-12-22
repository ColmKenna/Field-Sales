using System.Net;
using System.Net.Http.Json;
using System.Text;
using FieldSales.Directory.Contracts;
using FieldSales.ReferenceData;
using FieldSales.Web.Directory;
using Microsoft.AspNetCore.Http;

namespace FieldSales.Web.Tests;

/// <summary>Characterization tests: they pin what <see cref="DirectoryApiClient"/> does today with each kind of API reply.</summary>
[Trait("Category", "Unit")]
public sealed class DirectoryApiClientTests : IDisposable
{
    private readonly List<StaffApiTestHost> _hosts = [];
    private static readonly TownChoice Town = new(Guid.NewGuid(), "Rathdrum", Guid.NewGuid(), "Wicklow", Guid.NewGuid(), "Leinster", "Rathdrum, Wicklow");
    private static readonly DirectoryTypeChoice Role = new(Guid.NewGuid(), "Owner", null);
    private static readonly ContactChoice Contact = new(Guid.NewGuid(), "Mary Byrne", Role, default, null, null);

    [Fact]
    public async Task Should_ReturnUnauthorizedWithoutCallingTheApi_When_NoAccessTokenIsHeld()
    {
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, Town));
        using var http = new HttpClient(handler) { BaseAddress = new("https://staff-api.test") };
        var client = new DirectoryApiClient(http, new HttpContextAccessor());

        DirectoryResult<TownChoice> result = await client.TownReferenceAsync(Town.Id, default);

        Assert.Equal(HttpStatusCode.Unauthorized, result.Status);
        Assert.False(result.Success);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task Should_ReturnTheValueAndSendTheBearerToken_When_TheReplyIsValid()
    {
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, Town));

        DirectoryResult<TownChoice> result = await Client(handler).TownReferenceAsync(Town.Id, default);

        Assert.Equal(HttpStatusCode.OK, result.Status);
        Assert.True(result.Success);
        Assert.Equal(Town, result.Value);
        Assert.Equal(HttpMethod.Get, handler.Method);
        Assert.Equal($"/directory/geography/towns/{Town.Id}/reference", handler.Path);
        Assert.Equal("server-held-access-token", handler.Token);
    }

    [Theory]
    [InlineData("empty-id")] [InlineData("null-name")] [InlineData("null-label")] [InlineData("null-county")]
    [InlineData("null-region")] [InlineData("null-json")] [InlineData("malformed-json")]
    public async Task Should_ReturnServiceUnavailableWithoutAValue_When_ATownReplyIsNotUsable(string kind)
    {
        TownChoice town = kind switch
        {
            "empty-id" => Town with { Id = Guid.Empty },
            "null-name" => Town with { Name = null! },
            "null-label" => Town with { Label = null! },
            "null-county" => Town with { CountyName = null! },
            "null-region" => Town with { RegionName = null! },
            _ => Town
        };
        using var handler = new ReplyHandler(_ => kind switch
        {
            "null-json" => Json<object?>(HttpStatusCode.OK, null),
            "malformed-json" => new(HttpStatusCode.OK) { Content = new StringContent("{invalid", Encoding.UTF8, "application/json") },
            _ => Json(HttpStatusCode.OK, town)
        });

        DirectoryResult<TownChoice> result = await Client(handler).TownReferenceAsync(Town.Id, default);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.False(result.Success);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("valid", true)] [InlineData("one-invalid", false)] [InlineData("null-entry", false)] [InlineData("empty", true)]
    public async Task Should_AcceptATownListOnlyWhenEveryTownIsUsable_When_TownChoicesAreRead(string kind, bool accepted)
    {
        TownChoice?[] towns = kind switch
        {
            "one-invalid" => [Town, Town with { Id = Guid.Empty }],
            "null-entry" => [Town, null],
            "empty" => [],
            _ => [Town]
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, towns));

        DirectoryResult<TownChoice[]> result = await Client(handler).TownChoicesAsync(default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(accepted, result.Success);
        Assert.Equal("/directory/geography/town-choices", handler.Path);
    }

    [Theory]
    [InlineData("regions", true)] [InlineData("counties", true)] [InlineData("towns", true)] [InlineData("streets", false)]
    [InlineData("null-path", false)] [InlineData("null-items", false)] [InlineData("item-without-usage", false)]
    [InlineData("item-without-version", false)] [InlineData("path-without-name", false)] [InlineData("null-path-entry", false)]
    public async Task Should_AcceptAGeographyPageOnlyWhenItsLevelAndRowsAreUsable_When_APageIsRead(string kind, bool accepted)
    {
        var item = new GeographyItem(Guid.NewGuid(), "Wicklow", null, "AAAAAAAAB9E=", Usage: new([]));
        var path = new GeographyPath(Guid.NewGuid(), "Leinster", "regions");
        var page = new GeographyPage(accepted ? kind : "regions", null, [path], [item]);
        page = kind switch
        {
            "streets" => page with { Level = "streets" },
            "null-path" => page with { Path = null! },
            "null-items" => page with { Items = null! },
            "item-without-usage" => page with { Items = [item with { Usage = null }] },
            "item-without-version" => page with { Items = [item with { Version = null! }] },
            "path-without-name" => page with { Path = [path with { Name = null! }] },
            "null-path-entry" => page with { Path = [null!] },
            _ => page
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, page));

        DirectoryResult<GeographyPage> result = await Client(handler).PageAsync(null, null, false, default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(accepted, result.Success);
    }

    [Theory]
    [InlineData(true, true)] [InlineData(false, false)]
    public async Task Should_TreatAnUnsavedMutationAsUnavailable_When_ARetireReplyIsRead(bool saved, bool accepted)
    {
        Guid id = Guid.NewGuid();
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, new GeographyMutationResult(saved)));

        DirectoryResult<GeographyMutationResult> result = await Client(handler).RetireAsync("towns", id, default, "AAAAAAAAB9E=", default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal($"/directory/geography/towns/{id}/retire", handler.Path);
    }

    [Theory]
    [InlineData(1, 2, 3, 4, 5, true)]
    [InlineData(0, 0, 0, 0, 0, true)]
    [InlineData(-1, 0, 0, 0, 0, false)]
    [InlineData(0, -1, 0, 0, 0, false)]
    [InlineData(0, 0, -1, 0, 0, false)]
    [InlineData(0, 0, 0, -1, 0, false)]
    [InlineData(0, 0, 0, 0, -1, false)]
    public async Task Should_AcceptAnImportResultOnlyWhenNoCountIsNegative_When_AnImportResultIsRead(
        int regions, int counties, int towns, int existing, int updated, bool accepted)
    {
        var imported = new GeographyImportResult(regions, counties, towns, existing, updated);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, imported));

        DirectoryResult<GeographyImportResult> result = await Client(handler).ImportAsync([1, 2, 3], default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(accepted ? imported : null, result.Value);
        Assert.Equal("text/csv", handler.ContentType);
    }

    [Theory]
    [InlineData("valid", true)] [InlineData("no-flagged-list", false)] [InlineData("empty-flagged-id", false)] [InlineData("empty-contact-id", false)]
    public async Task Should_AcceptARetirementOnlyWhenItListsTheFlaggedLocations_When_AContactIsRetired(string kind, bool accepted)
    {
        Guid contact = Guid.NewGuid();
        object reply = kind switch
        {
            "no-flagged-list" => new { contactId = contact, flaggedLocations = (Guid[]?)null },
            "empty-flagged-id" => new MainContactRetirementResult(contact, [Guid.NewGuid(), Guid.Empty]),
            "empty-contact-id" => new MainContactRetirementResult(Guid.Empty, []),
            _ => new MainContactRetirementResult(contact, [Guid.NewGuid()])
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, reply));

        DirectoryResult<MainContactRetirementResult> result = await Client(handler).RetireContactAsync(contact, new("AAAAAAAAB9E=", []), default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(accepted, result.Success);
        Assert.Equal($"/directory/contacts/{contact}/retire", handler.Path);
    }

    [Theory]
    [InlineData("Wicklow", "v1", HttpStatusCode.OK)]
    [InlineData(null, "v1", HttpStatusCode.ServiceUnavailable)]
    [InlineData("Wicklow", null, HttpStatusCode.ServiceUnavailable)]
    public async Task Should_RequireNameAndVersion_When_ReadingACounty(string? name, string? version, HttpStatusCode expected)
    {
        var county = new GeographyItem(Guid.NewGuid(), name!, null, version!);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, county));

        var result = await Client(handler).FindAsync("counties", county.Id, default);

        Assert.Equal(expected, result.Status);
    }

    [Theory]
    [InlineData("valid")] [InlineData("null-entry")] [InlineData("missing-name")] [InlineData("no-locations")]
    public async Task Should_RejectTheListIfAnyCustomerIsIncomplete_When_ReadingCustomers(string kind)
    {
        var customer = new CustomerSummary(Guid.NewGuid(), "Byrne's", 1);
        CustomerSummary? row = kind switch
        {
            "null-entry" => null,
            "missing-name" => customer with { Name = null! },
            "no-locations" => customer with { LocationCount = 0 },
            _ => customer
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, new[] { row }));

        var result = await Client(handler).CustomersAsync(default);

        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (kind == "valid") Assert.Equal(customer, Assert.Single(result.Value!));
        else Assert.Null(result.Value);
    }

    [Fact]
    public async Task Should_SendOnlyTheSearchParametersGiven_When_SearchingCustomers()
    {
        var page = new CustomerSearchResponse([], 0, 1, 50);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, page));

        _ = await Client(handler).SearchCustomersAsync(null, ct: default);
        Assert.Equal("/directory/customers/search", handler.PathAndQuery);
        _ = await Client(handler).SearchCustomersAsync("", ct: default);
        Assert.Equal("/directory/customers/search", handler.PathAndQuery);
        _ = await Client(handler).SearchCustomersAsync("O'Brien & Co", page: 2, pageSize: 25, ct: default);
        Assert.Equal("/directory/customers/search?q=O%27Brien%20%26%20Co&page=2&pageSize=25", handler.PathAndQuery);
    }

    [Theory]
    [InlineData("valid", true)] [InlineData("empty", true)] [InlineData("null-items", false)]
    [InlineData("negative-total", false)] [InlineData("zero-page", false)] [InlineData("zero-page-size", false)]
    [InlineData("null-entry", false)] [InlineData("missing-name", false)] [InlineData("no-locations", false)]
    public async Task Should_RejectAnIncompleteCustomerSearchReply_When_SearchingCustomers(string kind, bool accepted)
    {
        var customer = new CustomerSummary(Guid.NewGuid(), "Byrne's", 1);
        CustomerSearchResponse reply = kind switch
        {
            "empty" => new([], 0, 1, 50),
            "null-items" => new(null!, 0, 1, 50),
            "negative-total" => new([customer], -1, 1, 50),
            "zero-page" => new([customer], 1, 0, 50),
            "zero-page-size" => new([customer], 1, 1, 0),
            "null-entry" => new([null!], 1, 1, 50),
            "missing-name" => new([customer with { Name = null! }], 1, 1, 50),
            "no-locations" => new([customer with { LocationCount = 0 }], 1, 1, 50),
            _ => new([customer], 1, 1, 50)
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, reply));

        var result = await Client(handler).SearchCustomersAsync("Byrne", page: 1, pageSize: 50, ct: default);

        Assert.Equal(accepted ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(accepted, result.Success);
        if (accepted) Assert.Equal(reply.TotalCount, result.Value!.TotalCount);
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Should_RequireAValidTypeOnEachContact_When_ListingContactChoices(bool valid)
    {
        var choice = valid ? Contact : Contact with { Type = null! };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, new[] { choice }));

        var result = await Client(handler).ContactChoicesAsync(default);

        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Should_RequireAContactId_When_LinkingAContact(bool valid)
    {
        Guid location = Guid.NewGuid();
        var reply = new ContactMutationResult(valid ? Contact.Id : Guid.Empty, location);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, reply));

        var result = await Client(handler).LinkContactAsync(location, new(Contact.Id, "v1"), default);

        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(valid ? reply : null, result.Value);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Should_RequireAUsableTypeForBothListsAndSaves_When_ManagingContactTypes(bool valid)
    {
        var type = valid ? Role : Role with { Id = Guid.Empty };
        using var handler = new ReplyHandler(request => request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, new[] { type }) : Json(HttpStatusCode.OK, type));
        var client = Client(handler);

        var choices = await client.ContactTypeChoicesAsync(default);
        var saved = await client.SaveTypeAsync("contact-types", null, new(Role.Name), default);

        HttpStatusCode expected = valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable;
        Assert.Equal(expected, choices.Status);
        Assert.Equal(expected, saved.Status);
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task Should_RequireConfirmationOfTheSave_When_RetiringAContactType(bool saved)
    {
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, new DirectoryTypeMutationResult(saved)));

        var result = await Client(handler).RetireTypeAsync("contact-types", Role.Id, default, "v1", default);

        Assert.Equal(saved ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
    }

    [Theory]
    [InlineData("valid")] [InlineData("name")] [InlineData("version")] [InlineData("no-locations")]
    [InlineData("empty")] [InlineData("null-entry")] [InlineData("location-name")] [InlineData("location-version")]
    [InlineData("town")] [InlineData("type")]
    public async Task Should_RequireAtLeastOneUsableLocationAndRejectAnyBadEntry_When_ReadingACustomer(string kind)
    {
        var location = new LocationSummary(Guid.NewGuid(), "Rathdrum", Town, null, "v1", Role);
        var customer = new CustomerDetails(Guid.NewGuid(), "Byrne's", "v2", [location]);
        customer = kind switch
        {
            "name" => customer with { Name = null! },
            "version" => customer with { Version = null! },
            "no-locations" => customer with { Locations = null! },
            "empty" => customer with { Locations = [] },
            "null-entry" => customer with { Locations = [location, null!] },
            "location-name" => customer with { Locations = [location with { Name = null! }] },
            "location-version" => customer with { Locations = [location with { Version = null! }] },
            "town" => customer with { Locations = [location with { Town = null! }] },
            "type" => customer with { Locations = [location with { Type = Role with { Id = Guid.Empty } }] },
            _ => customer
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, customer));

        var result = await Client(handler).CustomerAsync(customer.Id, default);

        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (kind == "valid") Assert.Equal(location, Assert.Single(result.Value!.Locations));
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("valid")] [InlineData("selected")] [InlineData("available")] [InlineData("items")]
    [InlineData("null-entry")] [InlineData("missing-version")]
    public async Task Should_RequireListMetadataAndVersionedItems_When_ReadingDirectoryTypes(string kind)
    {
        var definition = new ReferenceListDefinition("location-types", "Type", "Types", []);
        var item = new ReferenceListItem(Guid.NewGuid(), "Shop", false, new([]), Version: "v1");
        var list = new ReferenceListViewModel(definition, [definition], [item], 0, false);
        list = kind switch
        {
            "selected" => list with { SelectedList = null! },
            "available" => list with { AvailableLists = null! },
            "items" => list with { Items = null! },
            "null-entry" => list with { Items = [null!] },
            "missing-version" => list with { Items = [item with { Version = null }] },
            _ => list
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, list));

        var result = await Client(handler).TypeListAsync(definition.Key, false, default);

        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (kind == "valid") Assert.Equal(item.Id, Assert.Single(result.Value!.Items).Id);
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("v1", HttpStatusCode.OK)]
    [InlineData(null, HttpStatusCode.ServiceUnavailable)]
    public async Task Should_RequireVersion_When_ReadingADirectoryTypeItem(string? version, HttpStatusCode expected)
    {
        var item = new ReferenceListItem(Guid.NewGuid(), "Shop", false, new([]), Version: version);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, item));

        var result = await Client(handler).TypeItemAsync("location-types", item.Id, default);

        Assert.Equal(expected, result.Status);
    }

    [Theory]
    [InlineData("valid")] [InlineData("null")] [InlineData("id")] [InlineData("name")] [InlineData("customer")] [InlineData("town")]
    public async Task Should_RejectIncompleteChoices_When_ReadingLocationsForAContact(string kind)
    {
        var location = new ContactLocationChoice(Guid.NewGuid(), "Shop", "Byrne's", Town.Name);
        ContactLocationChoice? choice = kind switch
        {
            "null" => null,
            "id" => location with { Id = Guid.Empty },
            "name" => location with { Name = null! },
            "customer" => location with { CustomerName = null! },
            "town" => location with { TownName = null! },
            _ => location
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, new[] { choice }));

        var result = await Client(handler).ContactLocationChoicesAsync(default);

        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (kind == "valid") Assert.Equal(location, Assert.Single(result.Value!));
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("valid")] [InlineData("no-type")] [InlineData("invalid-type")]
    [InlineData("name")] [InlineData("customer-name")] [InlineData("customer-id")] [InlineData("version")] [InlineData("town")]
    public async Task Should_RequireCustomerAndTownDetails_When_ReadingALocation(string kind)
    {
        var location = new LocationDetails(Guid.NewGuid(), Guid.NewGuid(), "Byrne's", "Rathdrum", Town, null, "v1", Role);
        location = kind switch
        {
            "no-type" => location with { Type = null },
            "invalid-type" => location with { Type = Role with { Id = Guid.Empty } },
            "name" => location with { Name = null! },
            "customer-name" => location with { CustomerName = null! },
            "customer-id" => location with { CustomerId = Guid.Empty },
            "version" => location with { Version = null! },
            "town" => location with { Town = null! },
            _ => location
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, location));

        var result = await Client(handler).LocationAsync(location.Id, default);

        bool valid = kind is "valid" or "no-type";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(valid ? location : null, result.Value);
    }

    [Theory]
    [InlineData("valid")] [InlineData("id")] [InlineData("name")] [InlineData("type")] [InlineData("status")]
    [InlineData("version")] [InlineData("locations")] [InlineData("null-link")] [InlineData("location-id")]
    [InlineData("location-name")] [InlineData("customer-id")] [InlineData("customer-name")] [InlineData("town")] [InlineData("location-version")]
    public async Task Should_ValidateTheContactAndEachLinkedLocation_When_ReadingAContact(string kind)
    {
        var link = new ContactLocationSummary(Guid.NewGuid(), "Rathdrum", Guid.NewGuid(), "Byrne's", Town, true, "v1");
        var contact = new ContactDetails(Contact.Id, Contact.Name, Role, ContactStatus.Active, null, null, "v2", [link]);
        contact = kind switch
        {
            "id" => contact with { Id = Guid.Empty },
            "name" => contact with { Name = null! },
            "type" => contact with { Type = null! },
            "status" => contact with { Status = (ContactStatus)999 },
            "version" => contact with { Version = null! },
            "locations" => contact with { Locations = null! },
            "null-link" => contact with { Locations = [null!] },
            "location-id" => contact with { Locations = [link with { LocationId = Guid.Empty }] },
            "location-name" => contact with { Locations = [link with { Name = null! }] },
            "customer-id" => contact with { Locations = [link with { CustomerId = Guid.Empty }] },
            "customer-name" => contact with { Locations = [link with { CustomerName = null! }] },
            "town" => contact with { Locations = [link with { Town = null! }] },
            "location-version" => contact with { Locations = [link with { LocationVersion = null! }] },
            _ => contact
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, contact));

        var result = await Client(handler).ContactAsync(contact.Id, default);

        Assert.Equal(kind == "valid" ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (kind == "valid") Assert.Equal(link, Assert.Single(result.Value!.Locations));
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("valid")] [InlineData("no-main")] [InlineData("invalid-main")] [InlineData("id")] [InlineData("name")]
    [InlineData("version")] [InlineData("negative")] [InlineData("contacts")] [InlineData("null-entry")] [InlineData("invalid-entry")]
    public async Task Should_ValidateBothMainAndListedContacts_When_ReadingLocationContacts(string kind)
    {
        var page = new LocationContactsPage(Guid.NewGuid(), "Rathdrum", "v1", Contact, [new(Contact, true)], 0, false);
        page = kind switch
        {
            "no-main" => page with { MainContact = null, Contacts = [new(Contact, false)] },
            "invalid-main" => page with { MainContact = Contact with { Id = Guid.Empty } },
            "id" => page with { LocationId = Guid.Empty },
            "name" => page with { LocationName = null! },
            "version" => page with { LocationVersion = null! },
            "negative" => page with { InactiveCount = -1 },
            "contacts" => page with { Contacts = null! },
            "null-entry" => page with { Contacts = [null!] },
            "invalid-entry" => page with { Contacts = [new(Contact with { Type = null! }, false)] },
            _ => page
        };
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, page));

        var result = await Client(handler).LocationContactsAsync(page.LocationId, false, default);

        bool valid = kind is "valid" or "no-main";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        if (valid) Assert.Equal(Contact, Assert.Single(result.Value!.Contacts).Contact);
        else Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("contact")] [InlineData("customer")] [InlineData("location")] [InlineData("location-contacts")]
    [InlineData("town")] [InlineData("type-item")] [InlineData("geography-item")]
    public async Task Should_RefuseAReplyAboutAnotherRecord_When_ARecordIsReadById(string kind)
    {
        Guid asked = Guid.NewGuid(), other = Guid.NewGuid();
        object Reply(Guid id) => kind switch
        {
            "contact" => new ContactDetails(id, "Mary Byrne", Role, ContactStatus.Active, null, null, "AAAAAAAAB9E=", []),
            "customer" => new CustomerDetails(id, "Byrne's", "AAAAAAAAB9E=", [new LocationSummary(Guid.NewGuid(), "Rathdrum", Town, null, "AAAAAAAAB9E=")]),
            "location" => new LocationDetails(id, Guid.NewGuid(), "Byrne's", "Rathdrum", Town, null, "AAAAAAAAB9E="),
            "location-contacts" => new LocationContactsPage(id, "Rathdrum", "AAAAAAAAB9E=", null, [], 0, false),
            "town" => Town with { Id = id },
            "type-item" => new FieldSales.ReferenceData.ReferenceListItem(id, "Owner", false, new([]), Version: "AAAAAAAAB9E="),
            _ => new GeographyItem(id, "Wicklow", null, "AAAAAAAAB9E=")
        };
        async Task<HttpStatusCode> ReadAsync(Guid replyId)
        {
            using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, Reply(replyId)));
            DirectoryApiClient client = Client(handler);
            return kind switch
            {
                "contact" => (await client.ContactAsync(asked, default)).Status,
                "customer" => (await client.CustomerAsync(asked, default)).Status,
                "location" => (await client.LocationAsync(asked, default)).Status,
                "location-contacts" => (await client.LocationContactsAsync(asked, false, default)).Status,
                "town" => (await client.TownReferenceAsync(asked, default)).Status,
                "type-item" => (await client.TypeItemAsync("contact-types", asked, default)).Status,
                _ => (await client.FindAsync("counties", asked, default)).Status
            };
        }

        Assert.Equal(HttpStatusCode.OK, await ReadAsync(asked));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await ReadAsync(other));
    }

    [Fact]
    public async Task Should_SendOnlyTheFiltersGiven_When_AGeographyPageIsRead()
    {
        Guid region = Guid.NewGuid(), county = Guid.NewGuid();
        var page = new GeographyPage("towns", county, [], []);
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.OK, page));

        _ = await Client(handler).PageAsync(null, null, false, default);
        Assert.Equal("/directory/geography/", handler.PathAndQuery);
        _ = await Client(handler).PageAsync(region, county, true, default);
        Assert.Equal($"/directory/geography/?regionId={region}&countyId={county}&showArchived=true", handler.PathAndQuery);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)] [InlineData(HttpStatusCode.Conflict)]
    public async Task Should_CarryTheApiErrorAndField_When_TheApiRefusesAChange(HttpStatusCode status)
    {
        using var handler = new ReplyHandler(_ => Json(status, new { error = "Enter a name.", field = "Name", requiresDuplicateConfirmation = true }));

        DirectoryResult<GeographyItem> result = await Client(handler).CreateAsync("towns", null, null, null, null, default);

        Assert.Equal(status, result.Status);
        Assert.False(result.Success);
        Assert.Equal("Enter a name.", result.Error);
        Assert.Equal("Name", result.Field);
        Assert.True(result.RequiresDuplicateConfirmation);
        Assert.Null(result.Confirmation);
    }

    [Fact]
    public async Task Should_UseTheDefaultMessage_When_ARefusalHasNoBody()
    {
        using var handler = new ReplyHandler(_ => Json<object?>(HttpStatusCode.Conflict, null));

        DirectoryResult<GeographyItem> result = await Client(handler).CreateAsync("towns", "Rathdrum", null, null, null, default);

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Equal("This change could not be saved.", result.Error);
        Assert.Null(result.Field);
        Assert.False(result.RequiresDuplicateConfirmation);
    }

    [Theory]
    [InlineData("valid", true)] [InlineData("outgoing-without-id", false)] [InlineData("proposed-without-type", false)]
    [InlineData("no-location-version", false)]
    public async Task Should_KeepAMainContactConfirmationOnlyWhenItIsComplete_When_TheApiAsksForOne(string kind, bool kept)
    {
        var confirmation = new MainContactConfirmation(Contact, Contact with { Id = Guid.NewGuid(), Name = "Sean Doyle" }, "AAAAAAAAB9E=");
        confirmation = kind switch
        {
            "outgoing-without-id" => confirmation with { Outgoing = Contact with { Id = Guid.Empty } },
            "proposed-without-type" => confirmation with { Proposed = Contact with { Type = null! } },
            "no-location-version" => confirmation with { LocationVersion = null! },
            _ => confirmation
        };
        Guid location = Guid.NewGuid();
        using var handler = new ReplyHandler(_ => Json(HttpStatusCode.Conflict, new { error = "Confirm the replacement.", confirmation }));

        DirectoryResult<ContactMutationResult> result = await Client(handler)
            .SetMainContactAsync(location, new SetMainContactRequest(Contact.Id, "AAAAAAAAB9E=", null), default);

        Assert.Equal(HttpStatusCode.Conflict, result.Status);
        Assert.Equal("Confirm the replacement.", result.Error);
        Assert.Equal(kept, result.Confirmation is not null);
        Assert.Equal($"/directory/locations/{location}/main-contact", handler.Path);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] [InlineData(HttpStatusCode.Forbidden)] [InlineData(HttpStatusCode.InternalServerError)]
    public async Task Should_ReturnOnlyTheStatus_When_TheApiFailsWithoutARefusal(HttpStatusCode status)
    {
        using var handler = new ReplyHandler(_ => Json(status, new { error = "ignored" }));

        DirectoryResult<TownChoice> result = await Client(handler).TownReferenceAsync(Town.Id, default);

        Assert.Equal(status, result.Status);
        Assert.Null(result.Error);
        Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("outage")] [InlineData("timeout")] [InlineData("malformed-refusal")]
    public async Task Should_ReturnServiceUnavailable_When_TheApiCannotBeReachedOrRead(string kind)
    {
        using var handler = new ReplyHandler(_ => kind switch
        {
            "outage" => throw new HttpRequestException("Unavailable"),
            "timeout" => throw new TaskCanceledException("Timed out"),
            _ => new(HttpStatusCode.BadRequest) { Content = new StringContent("{invalid", Encoding.UTF8, "application/json") }
        });

        DirectoryResult<TownChoice> result = await Client(handler).TownReferenceAsync(Town.Id, default);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.False(result.Success);
    }

    [Fact]
    public async Task Should_PropagateCancellation_When_TheCallerCancels()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var handler = new ReplyHandler(_ => throw new OperationCanceledException(cancelled.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).TownReferenceAsync(Town.Id, cancelled.Token));
    }

    public void Dispose()
    {
        foreach (StaffApiTestHost host in _hosts)
        {
            host.Dispose();
        }
    }

    private static HttpResponseMessage Json<T>(HttpStatusCode status, T value) => new(status) { Content = JsonContent.Create(value) };

    private DirectoryApiClient Client(ReplyHandler handler)
    {
        var host = new StaffApiTestHost(handler);
        _hosts.Add(host);
        return host.CreateDirectoryClient();
    }

    private sealed class ReplyHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public HttpMethod? Method { get; private set; }
        public string? Path { get; private set; }
        public string? PathAndQuery { get; private set; }
        public string? Token { get; private set; }
        public string? ContentType { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Method = request.Method;
            Path = request.RequestUri!.AbsolutePath;
            PathAndQuery = request.RequestUri.PathAndQuery;
            Token = request.Headers.Authorization?.Parameter;
            ContentType = request.Content?.Headers.ContentType?.MediaType;
            return Task.FromResult(reply(request));
        }
    }
}
