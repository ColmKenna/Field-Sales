using System.Data.SqlTypes;
using System.Text.Json;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Directory;

public sealed class ContactStore(DirectoryDbContext db)
{
    public Task<ContactChoice[]> ChoicesAsync(CancellationToken ct) => Choices(activeOnly: true).ToArrayAsync(ct);
    public Task<DirectoryTypeChoice[]> TypeChoicesAsync(CancellationToken ct) => db.ContactTypes.AsNoTracking()
        .Where(type => !type.IsArchived).OrderBy(type => type.Name).Select(type => new DirectoryTypeChoice(type.Id, type.Name, type.Description)).ToArrayAsync(ct);
    public Task<ContactLocationChoice[]> LocationChoicesAsync(CancellationToken ct) =>
        (from location in db.Locations.AsNoTracking()
         join customer in db.Customers on location.CustomerId equals customer.Id
         join town in db.Towns on location.TownId equals town.Id
         orderby customer.Name, location.Name, location.Id
         select new ContactLocationChoice(location.Id, location.Name, customer.Name, town.Name)).ToArrayAsync(ct);

    public async Task<ContactDetails?> FindAsync(Guid id, CancellationToken ct)
    {
        var contact = await (
            from item in db.Contacts.AsNoTracking()
            where item.Id == id
            join type in db.ContactTypes on item.ContactTypeId equals type.Id
            select new
            {
                item.Id,
                item.Name,
                Type = new DirectoryTypeChoice(type.Id, type.Name, type.Description, type.IsArchived),
                item.Status,
                item.Phone,
                item.Email,
                item.Version
            }).SingleOrDefaultAsync(ct);
        if (contact is null) return null;

        var rows = await (
            from link in db.LocationContacts.AsNoTracking()
            where link.ContactId == id
            join location in db.Locations on link.LocationId equals location.Id
            join customer in db.Customers on location.CustomerId equals customer.Id
            join town in db.Towns on location.TownId equals town.Id
            join county in db.Counties on town.CountyId equals county.Id
            join region in db.Regions on county.RegionId equals region.Id
            orderby location.Name, location.Id
            select new
            {
                location.Id,
                location.Name,
                location.CustomerId,
                CustomerName = customer.Name,
                location.Version,
                location.MainContactId,
                location.RetiredMainContactId,
                TownId = town.Id,
                TownName = town.Name,
                TownArchived = town.IsArchived,
                CountyId = county.Id,
                CountyName = county.Name,
                CountyArchived = county.IsArchived,
                RegionId = region.Id,
                RegionName = region.Name,
                RegionArchived = region.IsArchived
            }).ToArrayAsync(ct);

        ContactLocationSummary[] locations = rows.Select(row => new ContactLocationSummary(
            row.Id,
            row.Name,
            row.CustomerId,
            row.CustomerName,
            CustomerStore.BuildTownChoice(
                row.TownId, row.TownName, row.TownArchived,
                row.CountyId, row.CountyName, row.CountyArchived,
                row.RegionId, row.RegionName, row.RegionArchived),
            row.MainContactId == id,
            Convert.ToBase64String(row.Version),
            row.RetiredMainContactId is not null,
            row.RetiredMainContactId == id)).ToArray();

        return new(contact.Id, contact.Name, contact.Type, contact.Status, contact.Phone, contact.Email,
            Convert.ToBase64String(contact.Version), locations);
    }
    public async Task<LocationContactsPage?> AtLocationAsync(Guid id, bool showInactive, CancellationToken ct)
    {
        var location = await db.Locations.AsNoTracking().SingleOrDefaultAsync(location => location.Id == id, ct);
        if (location is null) return null;
        var all = await Choices(locationId: id).ToArrayAsync(ct);
        return new(id, location.Name, Convert.ToBase64String(location.Version), all.SingleOrDefault(contact => contact.Id == location.MainContactId),
            all.Where(contact => showInactive || contact.Status == ContactStatus.Active)
                .Select(contact => new LocationContactSummary(contact, contact.Id == location.MainContactId)).ToArray(),
            all.Count(contact => contact.Status == ContactStatus.Inactive), showInactive,
            location.MainContactReplacementNeeded, all.SingleOrDefault(contact => contact.Id == location.RetiredMainContactId));
    }

    public Task<ContactDetails> CreateAsync(CreateContactRequest request, CancellationToken ct) => GeographyTransactions.RunAsync(db, async () =>
    {
        if (request.LocationIds is not { Count: > 0 } || request.LocationIds.Contains(Guid.Empty))
            throw new CustomerDirectoryValidationException("LocationIds", "Choose at least one location.");
        var type = await TypeAsync(request.ContactTypeId, ct);
        Guid[] locationIds = request.LocationIds.Distinct().OrderBy(id => new SqlGuid(id)).ToArray();
        List<Location> locations = await RostersAsync(locationIds, ct);
        if (locations.Count != locationIds.Length)
            throw new CustomerDirectoryValidationException("LocationIds", "Choose existing locations.");
        Contact contact = Contact.Create(request.Name, type, request.Phone, request.Email, locations);
        db.Contacts.Add(contact);
        SuppressMainWrites(locations);
        await db.SaveChangesAsync(ct);
        await AdvanceRostersAsync(locations, ct);
        return (await FindAsync(contact.Id, ct))!;
    }, ct);

    public Task<ContactDetails?> EditAsync(Guid id, EditContactRequest request, CancellationToken ct) => GeographyTransactions.RunAsync(db, async () =>
    {
        var contact = await LockContactAsync(id, ct);
        if (contact is null) return null;
        CheckVersion(contact.Version, request.Version);
        List<Location> locations = await LinkedRostersAsync(id, ct);
        contact.Edit(request.Name, await TypeAsync(request.ContactTypeId, ct), request.Phone, request.Email);
        contact.SetStatus(request.Status);
        db.Entry(contact).Property(item => item.Name).IsModified = true;
        SuppressMainWrites(locations);
        await db.SaveChangesAsync(ct);
        await AdvanceRostersAsync(locations, ct);
        return await FindAsync(id, ct);
    }, ct);

    public Task<ContactMutationResult?> LinkAsync(Guid locationId, LinkContactRequest request, CancellationToken ct) => GeographyTransactions.RunAsync(db, async () =>
    {
        var contact = await LockContactAsync(request.ContactId, ct);
        var location = await RosterAsync(locationId, ct);
        if (location is null || contact is null) return null;
        if (location.Contacts.Any(link => link.ContactId == contact.Id)) return new ContactMutationResult(contact.Id, location.Id, AlreadyLinked: true);
        CheckVersion(location.Version, request.LocationVersion);
        bool automatic = location.MainContactId is null;
        location.LinkContact(contact);
        SuppressMainWrites([location]);
        await db.SaveChangesAsync(ct);
        await AdvanceRostersAsync([location], ct);
        Guid? mainContactId = automatic
            ? await db.Locations.AsNoTracking().Where(item => item.Id == location.Id).Select(item => item.MainContactId).SingleAsync(ct)
            : location.MainContactId;
        return new ContactMutationResult(contact.Id, location.Id, AutomaticallyMadeMain: automatic && mainContactId == contact.Id);
    }, ct);

    public Task<SetMainContactResult?> SetMainAsync(Guid locationId, SetMainContactRequest request, CancellationToken ct) => GeographyTransactions.RunAsync(db, async () =>
    {
        var location = await RosterAsync(locationId, ct); if (location is null) return null;
        CheckVersion(location.Version, request.LocationVersion);
        var contact = location.Contacts.SingleOrDefault(link => link.ContactId == request.ContactId)?.Contact
            ?? throw new CustomerDirectoryValidationException("ContactId", "Choose an active contact linked to this location.");
        try { location.SetMain(contact, request.ExpectedMainContactId, request.ConfirmReplacement); }
        catch (MainContactReplacementRequiredException exception)
        {
            var outgoing = (await Choices(exception.OutgoingContactId).SingleAsync(ct));
            var proposed = (await Choices(contact.Id).SingleAsync(ct));
            return new SetMainContactResult(null, new(outgoing, proposed, Convert.ToBase64String(location.Version)));
        }
        db.Entry(location).Property(item => item.Name).IsModified = true;
        await db.SaveChangesAsync(ct);
        return new SetMainContactResult(new(contact.Id, location.Id));
    }, ct);

    public Task<MainContactRetirementResult?> RetireAsync(Guid id, RetireMainContactRequest request, CancellationToken ct) =>
        GeographyTransactions.RunAsync(db, async () =>
        {
            var contact = await LockContactAsync(id, ct);
            if (contact is null) return null;
            CheckVersion(contact.Version, request.ContactVersion);
            var locations = await LinkedRostersAsync(id, ct);
            CheckAffectedVersions(locations, request.AffectedLocations);
            return await RetireLoadedAsync(contact, locations, ct);
        }, ct);

    public Task<ContactMutationResult?> RemoveAsync(Guid locationId, Guid contactId, RemoveLocationContactRequest request, CancellationToken ct) =>
        GeographyTransactions.RunAsync(db, async () =>
        {
            var contact = await LockContactAsync(contactId, ct);
            if (contact is null) return null;
            CheckVersion(contact.Version, request.ContactVersion);
            // Global retirement locks every linked shop in stable order, including non-Main shops.
            var locations = await LinkedRostersAsync(contactId, ct);
            var location = locations.SingleOrDefault(item => item.Id == locationId);
            if (location is null) return null;
            CheckVersion(location.Version, request.LocationVersion);
            int choices = (request.ReplacementContactId is null ? 0 : 1) + (request.NewContact is null ? 0 : 1)
                + (request.NoReplacementYet ? 1 : 0);
            bool outgoing = location.MainContactId == contactId || location.RetiredMainContactId == contactId;
            if ((outgoing && choices != 1) || (!outgoing && choices != 0))
                throw new CustomerDirectoryValidationException("ReplacementContactId", "Choose a replacement, add a new contact, or choose No replacement yet.");
            if (request.NoReplacementYet)
            {
                CheckAffectedVersions(locations, request.AffectedLocations);
                await RetireLoadedAsync(contact, locations, ct);
                return new ContactMutationResult(contactId, locationId);
            }
            if (outgoing)
                await ReplaceMainAsync(location, contactId, request, ct);
            db.LocationContacts.Remove(location.UnlinkContact(contact));
            db.Entry(location).Property(item => item.Name).IsModified = true;
            // Advance Contact version too: stale global-impact confirmations must see link removal.
            db.Entry(contact).Property(item => item.Name).IsModified = true;
            await db.SaveChangesAsync(ct);
            return new ContactMutationResult(contactId, locationId);
        }, ct);

    private async Task ReplaceMainAsync(Location location, Guid contactId, RemoveLocationContactRequest request, CancellationToken ct)
    {
        Contact replacement;
        if (request.NewContact is { } details)
        {
            replacement = Contact.Create(details.Name, await TypeAsync(details.ContactTypeId, ct),
                details.Phone, details.Email, [location]);
            db.Contacts.Add(replacement);
            // The new link must exist before Main can refer to it. Gap repair is suppressed by design.
            SuppressMainWrites([location]);
            await db.SaveChangesAsync(ct);
            await db.Entry(location).ReloadAsync(ct);
        }
        else
            replacement = location.Contacts.SingleOrDefault(link => link.ContactId == request.ReplacementContactId)?.Contact
                ?? throw new CustomerDirectoryValidationException("ReplacementContactId", "Choose an active contact linked to this location.");
        if (replacement.Id == contactId)
            throw new CustomerDirectoryValidationException("ReplacementContactId", "Choose a different contact as replacement.");
        location.SetMain(replacement, location.MainContactId, confirmReplacement: true);
        // Break the Main/link FK dependency before deleting the outgoing link, within this transaction.
        await db.SaveChangesAsync(ct);
    }

    private Task<Contact?> LockContactAsync(Guid id, CancellationToken ct) => db.Contacts
        .FromSqlInterpolated($"SELECT * FROM [Contacts] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}").SingleOrDefaultAsync(ct);
    private Task<List<Location>> LinkedRostersAsync(Guid contactId, CancellationToken ct) => db.Locations
        .FromSqlInterpolated($"""
            SELECT * FROM [Locations] WITH (UPDLOCK,HOLDLOCK)
            WHERE [Id] IN (SELECT [LocationId] FROM [LocationContacts] WHERE [ContactId]={contactId})
            """)
        .OrderBy(location => location.Id)
        .Include(location => location.Contacts).ThenInclude(link => link.Contact)
        .ToListAsync(ct);
    private static void CheckAffectedVersions(IReadOnlyList<Location> locations, IReadOnlyList<ContactLocationVersion>? supplied)
    {
        if (supplied is null || supplied.Any(item => item is null) || supplied.Count != locations.Count || supplied.Select(item => item.LocationId).Distinct().Count() != supplied.Count
            || supplied.Any(item => locations.All(location => location.Id != item.LocationId)))
            throw new DbUpdateConcurrencyException();
        foreach (var location in locations) CheckVersion(location.Version, supplied.Single(item => item.LocationId == location.Id).Version);
    }
    private async Task<MainContactRetirementResult> RetireLoadedAsync(Contact contact, IReadOnlyList<Location> locations, CancellationToken ct)
    {
        foreach (var location in locations) location.RetireMain(contact);
        // Persist the flagged exception before changing global status. Both saves share the transaction.
        await db.SaveChangesAsync(ct);
        contact.SetStatus(ContactStatus.Inactive);
        db.Entry(contact).Property(item => item.Name).IsModified = true;
        await db.SaveChangesAsync(ct);
        await AdvanceRostersAsync(locations, ct);
        return new(contact.Id, locations.Where(location => location.RetiredMainContactId == contact.Id).Select(location => location.Id).ToArray());
    }

    private IQueryable<ContactChoice> Choices(Guid? id = null, Guid? locationId = null, bool activeOnly = false) =>
        from contact in db.Contacts.AsNoTracking()
        where (id == null || contact.Id == id) && (locationId == null || db.LocationContacts.Any(link => link.ContactId == contact.Id && link.LocationId == locationId))
            && (!activeOnly || contact.Status == ContactStatus.Active)
        join type in db.ContactTypes on contact.ContactTypeId equals type.Id
        orderby contact.Name, contact.Id
        select new ContactChoice(contact.Id, contact.Name, new(type.Id, type.Name, type.Description, type.IsArchived), contact.Status, contact.Phone, contact.Email);
    private async Task<ContactType> TypeAsync(Guid? id, CancellationToken ct) =>
        id is Guid value && await db.ContactTypes.SingleOrDefaultAsync(type => type.Id == value, ct) is { } type
            ? type : throw new CustomerDirectoryValidationException("ContactTypeId", "Choose an active contact type.");
    private Task<Location?> RosterAsync(Guid id, CancellationToken ct) => db.Locations
        .FromSqlInterpolated($"SELECT * FROM [Locations] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={id}")
        .Include(location => location.Contacts).ThenInclude(link => link.Contact).SingleOrDefaultAsync(ct);
    private Task<List<Location>> RostersAsync(IReadOnlyList<Guid> orderedIds, CancellationToken ct)
    {
        if (orderedIds.Count == 0) return Task.FromResult<List<Location>>([]);
        string json = JsonSerializer.Serialize(orderedIds);
        return db.Locations
            .FromSqlInterpolated($"""
                SELECT * FROM [Locations] WITH (UPDLOCK,HOLDLOCK)
                WHERE [Id] IN (SELECT [value] FROM OPENJSON({json}) WITH ([value] uniqueidentifier '$'))
                """)
            .OrderBy(location => location.Id)
            .Include(location => location.Contacts).ThenInclude(link => link.Contact)
            .ToListAsync(ct);
    }
    private void SuppressMainWrites(IReadOnlyList<Location> locations)
    {
        db.ChangeTracker.DetectChanges();
        foreach (var location in locations) db.Entry(location).Property(item => item.MainContactId).IsModified = false;
    }
    private async Task AdvanceRostersAsync(IReadOnlyList<Location> locations, CancellationToken ct)
    {
        if (locations.Count == 0) return;
        Guid[] ids = locations.Select(location => location.Id).Distinct().OrderBy(id => new SqlGuid(id)).ToArray();
        await db.Locations
            .Where(location => ids.Contains(location.Id))
            .ExecuteUpdateAsync(setters => setters.SetProperty(location => location.Name, location => location.Name), ct);
    }
    private static void CheckVersion(byte[] current, string? supplied) =>
        RowVersionToken.EnsureMatch(current, supplied, () => new CustomerDirectoryValidationException("Version", "Reload before saving this change."));
}
