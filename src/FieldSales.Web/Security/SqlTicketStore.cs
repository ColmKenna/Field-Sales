using System.Security.Cryptography;
using FieldSales.Web.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Web.Security;

// The cookie middleware writes only an opaque ticket key to the browser. The serialized
// authentication ticket (including OIDC tokens) is encrypted before it reaches SQL Server.
public sealed class SqlTicketStore(
    IServiceScopeFactory scopeFactory,
    IDataProtectionProvider protectionProvider,
    TimeProvider timeProvider) : ITicketStore
{
    private readonly IDataProtector protector = protectionProvider.CreateProtector("StaffTicket.v1");

    public Task<string> StoreAsync(AuthenticationTicket ticket) => StoreAsync(ticket, CancellationToken.None);
    public Task RenewAsync(string key, AuthenticationTicket ticket) => RenewAsync(key, ticket, CancellationToken.None);
    public Task<AuthenticationTicket?> RetrieveAsync(string key) => RetrieveAsync(key, CancellationToken.None);
    public Task RemoveAsync(string key) => RemoveAsync(key, CancellationToken.None);

    public Task<string> StoreAsync(AuthenticationTicket ticket, CancellationToken cancellationToken) =>
        WithDbAsync(async (db, services) =>
        {
            string key = Guid.NewGuid().ToString("N");
            db.Tickets.Add(new StoredTicket
            {
                Key = key,
                ProtectedValue = protector.Protect(TicketSerializer.Default.Serialize(ticket)),
                ExpiresUtc = Expiry(ticket, services)
            });
            await db.SaveChangesAsync(cancellationToken);
            return key;
        });

    public Task RenewAsync(string key, AuthenticationTicket ticket, CancellationToken cancellationToken) =>
        WithDbAsync((db, services) =>
        {
            byte[] protectedValue = protector.Protect(TicketSerializer.Default.Serialize(ticket));
            DateTimeOffset expires = Expiry(ticket, services);
            // A key removed meanwhile (signed out elsewhere) stays removed: no row is updated.
            return db.Tickets.Where(stored => stored.Key == key).ExecuteUpdateAsync(set => set
                .SetProperty(stored => stored.ProtectedValue, protectedValue)
                .SetProperty(stored => stored.ExpiresUtc, expires), cancellationToken);
        });

    public Task<AuthenticationTicket?> RetrieveAsync(string key, CancellationToken cancellationToken) =>
        WithDbAsync(async (db, _) =>
        {
            // Runs on every signed-in request, so it reads only the two columns it needs, untracked.
            var stored = await db.Tickets.AsNoTracking()
                .Where(ticket => ticket.Key == key)
                .Select(ticket => new { ticket.ProtectedValue, ticket.ExpiresUtc })
                .SingleOrDefaultAsync(cancellationToken);
            if (stored is null) return null;
            AuthenticationTicket? ticket = stored.ExpiresUtc > timeProvider.GetUtcNow() ? Read(stored.ProtectedValue) : null;
            // An expired or unreadable session is removed, so the browser is signed out once rather than failing every request.
            if (ticket is null) await db.Tickets.Where(row => row.Key == key).ExecuteDeleteAsync(cancellationToken);
            return ticket;
        });

    public Task RemoveAsync(string key, CancellationToken cancellationToken) =>
        WithDbAsync((db, _) => db.Tickets.Where(ticket => ticket.Key == key).ExecuteDeleteAsync(cancellationToken));

    /// <summary>Runs <paramref name="work"/> in its own scope: the store is a singleton, and the scope's provider also gives
    /// <see cref="Expiry"/> the cookie options, which can't be injected (they are post-configured with this store).</summary>
    private async Task<T> WithDbAsync<T>(Func<StaffWebDbContext, IServiceProvider, Task<T>> work)
    {
        await using AsyncServiceScope scope = scopeFactory.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<StaffWebDbContext>(), scope.ServiceProvider);
    }

    private DateTimeOffset Expiry(AuthenticationTicket ticket, IServiceProvider services) =>
        ticket.Properties.ExpiresUtc ?? timeProvider.GetUtcNow().Add(
            services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                .Get(ticket.AuthenticationScheme).ExpireTimeSpan);

    /// <summary>The stored ticket, or null when it can no longer be decrypted (for example after the key ring was replaced).</summary>
    private AuthenticationTicket? Read(byte[] protectedValue)
    {
        try { return TicketSerializer.Default.Deserialize(protector.Unprotect(protectedValue)); }
        catch (CryptographicException) { return null; }
    }
}

public sealed class TicketStoreCookieOptions(SqlTicketStore store)
    : IPostConfigureOptions<CookieAuthenticationOptions>
{
    public void PostConfigure(string? name, CookieAuthenticationOptions options)
    {
        if (name == CookieAuthenticationDefaults.AuthenticationScheme)
            options.SessionStore = store;
    }
}
