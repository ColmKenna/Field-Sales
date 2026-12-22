using FieldSales.Identity.Services.AuditLogs;

namespace FieldSales.Identity.Admin.Tests.AuditLogs;

[Trait("Category", "Unit")]
public sealed class AdminAuditDenialHelperTests
{
    [Fact]
    public async Task DeniedAsync_WritesDeniedAuditEventAndReturnsResult()
    {
        var writer = new RecordingWriter();
        CategoryAudit audit = AuditOperation.For(writer, AuditCategory.Client);
        var expectedResult = new { Status = "Denied", Code = 409 };
        using var cts = new CancellationTokenSource();

        var actual = await audit.DeniedAsync(
            AuditAction.Create,
            AuditReasonCode.NameCollision,
            "client-1",
            "Client One",
            "A client with ID 'client-1' already exists.",
            expectedResult,
            cts.Token);

        Assert.Same(expectedResult, actual);
        AdminAuditEvent entry = Assert.Single(writer.Events);
        Assert.Equal(AuditCategory.Client, entry.Category);
        Assert.Equal(AuditAction.Create, entry.Action);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.NameCollision, entry.ReasonCode);
        Assert.Equal("client-1", entry.TargetId);
        Assert.Equal("Client One", entry.TargetName);
        Assert.Equal("A client with ID 'client-1' already exists.", entry.Details);
        Assert.Equal(cts.Token, writer.LastToken);
    }

    [Fact]
    public async Task DeniedAsync_AllowsNullTargetIdAndTargetName()
    {
        var writer = new RecordingWriter();
        CategoryAudit audit = AuditOperation.For(writer, AuditCategory.SecretReveal);

        bool result = await audit.DeniedAsync(
            AuditAction.Consume,
            AuditReasonCode.WrongContext,
            null,
            null,
            "Secret reveal is unavailable.",
            false,
            CancellationToken.None);

        Assert.False(result);
        AdminAuditEvent entry = Assert.Single(writer.Events);
        Assert.Equal(AuditCategory.SecretReveal, entry.Category);
        Assert.Equal(AuditAction.Consume, entry.Action);
        Assert.Equal(AuditOutcome.Denied, entry.Outcome);
        Assert.Equal(AuditReasonCode.WrongContext, entry.ReasonCode);
        Assert.Null(entry.TargetId);
        Assert.Null(entry.TargetName);
        Assert.Equal("Secret reveal is unavailable.", entry.Details);
    }

    private sealed class RecordingWriter : IAuditWriter
    {
        public List<AdminAuditEvent> Events { get; } = [];
        public CancellationToken LastToken { get; private set; }

        public Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
        {
            Events.Add(auditEvent);
            LastToken = cancellationToken;
            return Task.CompletedTask;
        }
    }
}
