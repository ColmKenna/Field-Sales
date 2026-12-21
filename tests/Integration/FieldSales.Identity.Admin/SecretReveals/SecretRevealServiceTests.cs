using System.Security.Claims;
using System.Text.Json;
using FieldSales.Identity.Data;
using FieldSales.Identity.Data.Adapters;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.SecretReveals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Identity.Admin.Tests.SecretReveals;

[Trait("Category", "Integration")]
public sealed class SecretRevealServiceTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 8, 13, 12, 0, 0, TimeSpan.Zero);
    private readonly RecordingAuditWriter _auditWriter = new();
    private readonly SqliteConnection _connection;
    private readonly ApplicationDbContext _dbContext;
    private readonly HttpContextAccessor _httpContextAccessor = new();
    private readonly RecordingLogger _logger = new();
    private readonly SecretRevealService _service;
    private readonly FakeTimeProvider _timeProvider = new(Now);

    public SecretRevealServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _dbContext = new ApplicationDbContext(
            new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
        SetActor("actor-a");
        _service = new SecretRevealService(
            new EfSecretRevealStore(_dbContext),
            new EphemeralDataProtectionProvider(),
            _httpContextAccessor,
            _timeProvider,
            _auditWriter,
            _logger);
    }

    public void Dispose()
    {
        _dbContext.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task IssueAndConsume_StoresOnlyDigestAndProtectedPayload_AndRevealsExactlyOnce()
    {
        const string plaintext = "top-secret-value-that-must-not-leak";
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, " client-a "), plaintext);

        SecretRevealRecord stored = await _dbContext.SecretRevealRecords.AsNoTracking().SingleAsync();
        Assert.Equal(32, stored.HandleDigest.Length);
        Assert.Equal("actor-a", stored.ActorSubjectId);
        Assert.Equal("client-a", stored.TargetId);
        Assert.Equal(Now, stored.CreatedUtc);
        Assert.Equal(Now.AddMinutes(5), stored.ExpiresUtc);
        Assert.DoesNotContain(plaintext, stored.ProtectedPayload, StringComparison.Ordinal);
        Assert.DoesNotContain(ticket.Handle, stored.ProtectedPayload, StringComparison.Ordinal);
        Assert.All(new[] { stored.ActorSubjectId, stored.Purpose, stored.TargetId, stored.ProtectedPayload },
            value => Assert.DoesNotContain(ticket.Handle, value, StringComparison.Ordinal));

        SecretRevealConsumeResult first = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), ticket.Handle);
        SecretRevealConsumeResult second = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), ticket.Handle);

        Assert.Equal(SecretRevealConsumeStatus.Revealed, first.Status);
        Assert.Equal(plaintext, first.Plaintext);
        Assert.Equal(SecretRevealConsumeStatus.Unavailable, second.Status);
        Assert.Null(second.Plaintext);
        Assert.Empty(_dbContext.SecretRevealRecords);
        AssertAuditIsRedacted(plaintext, ticket.Handle, stored.ProtectedPayload);
    }

    [Fact]
    public async Task WrongActorPurposeOrTarget_IsUnavailableAndCannotInvalidateLegitimateReveal()
    {
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), "bound-secret");

        SetActor("actor-b");
        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), ticket.Handle));
        Assert.Single(_dbContext.SecretRevealRecords);

        SetActor("actor-a");
        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "client-a"), ticket.Handle));
        Assert.Single(_dbContext.SecretRevealRecords);

        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-b"), ticket.Handle));
        Assert.Single(_dbContext.SecretRevealRecords);

        SecretRevealConsumeResult legitimate = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), ticket.Handle);
        Assert.Equal(SecretRevealConsumeStatus.Revealed, legitimate.Status);
        Assert.Equal("bound-secret", legitimate.Plaintext);
    }

    [Fact]
    public async Task ExpiredMalformedMissingAndUnauthenticatedHandles_AreGenericallyUnavailable()
    {
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"), "expiring-secret");
        _timeProvider.Advance(TimeSpan.FromMinutes(5));

        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"), ticket.Handle));
        Assert.Empty(_dbContext.SecretRevealRecords);

        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"),
            SecretRevealHandle.Create("not base64url!")));
        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"),
            SecretRevealHandle.Create(WebEncoders.Base64UrlEncode(new byte[32]))));

        _httpContextAccessor.HttpContext = new DefaultHttpContext();
        AssertUnavailable(await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"), ticket.Handle));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ApiResourceSecretGenerated, "sales.api"), "secret"));
    }

    [Fact]
    public async Task UnprotectFailure_IsUnavailableAndDoesNotRecreateConsumedRecord()
    {
        SecretRevealTicket ticket = await _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), "do-not-log-me");
        SecretRevealRecord record = await _dbContext.SecretRevealRecords.SingleAsync();
        record.ProtectedPayload = "invalid-protected-payload";
        await _dbContext.SaveChangesAsync();

        SecretRevealConsumeResult result = await _service.ConsumeAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientSecretGenerated, "client-a"), ticket.Handle);

        AssertUnavailable(result);
        Assert.Empty(_dbContext.SecretRevealRecords);
        Assert.Contains(_auditWriter.Events, audit =>
            audit.Action == AuditAction.Consume
            && audit.Outcome == AuditOutcome.Failed
            && audit.ReasonCode == AuditReasonCode.PersistenceFailure);
        AssertAuditIsRedacted("do-not-log-me", ticket.Handle, "invalid-protected-payload");
        AssertLogsAreRedacted("do-not-log-me", ticket.Handle, "invalid-protected-payload");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Issue_InvalidTarget_IsRejected(string targetId)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, targetId), "secret"));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    [Fact]
    public async Task Issue_EmptyPlaintext_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-a"), string.Empty));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    [Fact]
    public async Task Issue_UndefinedPurpose_ThrowsArgumentOutOfRangeException()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => _service.IssueAsync(
            new SecretRevealTarget((SecretRevealPurpose)999, "client-a"), "secret"));
        Assert.Empty(_dbContext.SecretRevealRecords);
    }

    [Fact]
    public async Task Issue_DigestCollisionThenSuccess_RetriesAndIssuesTicket()
    {
        int attempts = 0;
        var stubStore = new StubSecretRevealStore(
            tryInsert: (_, _, _, _, _, _) =>
            {
                attempts++;
                return Task.FromResult(attempts == 1
                    ? SecretRevealInsertStatus.DigestCollision
                    : SecretRevealInsertStatus.Inserted);
            });
        SecretRevealService service = CreateServiceWithStore(stubStore);

        SecretRevealTicket ticket = await service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-retry"), "retry-secret");

        Assert.Equal(2, attempts);
        Assert.False(string.IsNullOrWhiteSpace(ticket.Handle.Value));
        Assert.Contains(_auditWriter.Events, audit =>
            audit.Action == AuditAction.Issue
            && audit.Outcome == AuditOutcome.Succeeded
            && audit.ReasonCode == AuditReasonCode.Succeeded
            && audit.TargetId == "client-retry");
    }

    [Fact]
    public async Task Issue_AllHandleAttemptsCollide_AuditsFailureAndThrows()
    {
        int attempts = 0;
        var stubStore = new StubSecretRevealStore(
            tryInsert: (_, _, _, _, _, _) =>
            {
                attempts++;
                return Task.FromResult(SecretRevealInsertStatus.DigestCollision);
            });
        SecretRevealService service = CreateServiceWithStore(stubStore);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-collide"), "secret"));

        Assert.Equal(3, attempts);
        Assert.Equal("Unable to allocate a secret reveal handle.", ex.Message);
        Assert.Contains(_auditWriter.Events, audit =>
            audit.Action == AuditAction.Issue
            && audit.Outcome == AuditOutcome.Failed
            && audit.ReasonCode == AuditReasonCode.PersistenceFailure
            && audit.TargetId == "client-collide"
            && audit.Details == "Secret reveal handle allocation failed.");
    }

    [Fact]
    public async Task Issue_StoreInsertThrows_AuditsFailureAndRethrows()
    {
        var stubStore = new StubSecretRevealStore(
            tryInsert: (_, _, _, _, _, _) => throw new InvalidOperationException("Simulated DB failure"));
        SecretRevealService service = CreateServiceWithStore(stubStore);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-fail"), "secret"));

        Assert.Contains(_auditWriter.Events, audit =>
            audit.Action == AuditAction.Issue
            && audit.Outcome == AuditOutcome.Failed
            && audit.ReasonCode == AuditReasonCode.PersistenceFailure
            && audit.TargetId == "client-fail"
            && audit.Details == "Secret reveal issuance failed (InvalidOperationException).");
    }

    [Fact]
    public async Task Issue_CleanupThrows_LogsWarningAndStillReturnsTicket()
    {
        var stubStore = new StubSecretRevealStore(
            tryInsert: (_, _, _, _, _, _) => Task.FromResult(SecretRevealInsertStatus.Inserted),
            cleanup: (_, _, _) => throw new InvalidOperationException("Cleanup boom"));
        SecretRevealService service = CreateServiceWithStore(stubStore);

        SecretRevealTicket ticket = await service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, "client-cleanup"), "secret");

        Assert.False(string.IsNullOrWhiteSpace(ticket.Handle.Value));
        Assert.Contains(_logger.Messages, m => m.Contains("Expired secret reveal cleanup failed", StringComparison.Ordinal));
    }

    private SecretRevealService CreateServiceWithStore(ISecretRevealStore store) =>
        new(
            store,
            new EphemeralDataProtectionProvider(),
            _httpContextAccessor,
            _timeProvider,
            _auditWriter,
            _logger);

    private sealed class StubSecretRevealStore(
        Func<byte[], SecretSecurityContext, string, DateTimeOffset, DateTimeOffset, CancellationToken,
            Task<SecretRevealInsertStatus>>? tryInsert = null,
        Func<DateTimeOffset, int, CancellationToken, Task>? cleanup = null) : ISecretRevealStore
    {
        public Task<SecretRevealInsertStatus> TryInsertAsync(
            byte[] handleDigest,
            SecretSecurityContext securityContext,
            string protectedPayload,
            DateTimeOffset createdUtc,
            DateTimeOffset expiresUtc,
            CancellationToken cancellationToken = default) =>
            tryInsert is not null
                ? tryInsert(handleDigest, securityContext, protectedPayload, createdUtc, expiresUtc, cancellationToken)
                : Task.FromResult(SecretRevealInsertStatus.Inserted);

        public Task<SecretRevealLookup> ConsumeAsync(
            byte[] handleDigest,
            SecretSecurityContext securityContext,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(SecretRevealLookup.NotFound());

        public Task CleanupExpiredAsync(DateTimeOffset now, int batchSize, CancellationToken cancellationToken = default) =>
            cleanup is not null ? cleanup(now, batchSize, cancellationToken) : Task.CompletedTask;
    }

    private void SetActor(string subjectId)
    {
        _httpContextAccessor.HttpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, subjectId) }, "SecretRevealTests"))
        };
    }

    private static void AssertUnavailable(SecretRevealConsumeResult result)
    {
        Assert.Equal(SecretRevealConsumeStatus.Unavailable, result.Status);
        Assert.Null(result.Plaintext);
    }

    private void AssertAuditIsRedacted(params string[] forbiddenValues)
    {
        string auditJson = JsonSerializer.Serialize(_auditWriter.Events);
        foreach (string forbiddenValue in forbiddenValues)
            Assert.DoesNotContain(forbiddenValue, auditJson, StringComparison.Ordinal);
    }

    private void AssertLogsAreRedacted(params string[] forbiddenValues)
    {
        string logText = string.Join(Environment.NewLine, _logger.Messages);
        foreach (string forbiddenValue in forbiddenValues)
            Assert.DoesNotContain(forbiddenValue, logText, StringComparison.Ordinal);
    }

    private sealed class RecordingAuditWriter : IAuditWriter
    {
        public List<AdminAuditEvent> Events { get; } = new();

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLogger : ILogger<SecretRevealService>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}