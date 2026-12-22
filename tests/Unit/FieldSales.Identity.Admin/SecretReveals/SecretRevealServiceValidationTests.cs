using System.Security.Claims;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.SecretReveals;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace FieldSales.Identity.Admin.Tests.SecretReveals;

[Trait("Category", "Unit")]
public sealed class SecretRevealServiceValidationTests
{
    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task IssueAsync_MissingPlaintext_ThrowsArgumentExceptionWithPlaintextParamNameAndAuditsDenial(string? plaintext)
    {
        var store = new Mock<ISecretRevealStore>(MockBehavior.Strict);
        var auditEvents = new List<AdminAuditEvent>();
        var auditWriter = new Mock<IAuditWriter>();
        auditWriter
            .Setup(writer => writer.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
            .Callback<AdminAuditEvent, CancellationToken>((auditEvent, _) => auditEvents.Add(auditEvent))
            .Returns(Task.CompletedTask);

        var httpContextAccessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "actor-a")], "TestAuth"))
            }
        };

        var service = new SecretRevealService(
            store.Object,
            new EphemeralDataProtectionProvider(),
            httpContextAccessor,
            new FakeTimeProvider(new DateTimeOffset(2026, 8, 13, 12, 0, 0, TimeSpan.Zero)),
            auditWriter.Object,
            NullLogger<SecretRevealService>.Instance);

        ArgumentException ex = await Assert.ThrowsAsync<ArgumentException>(() => service.IssueAsync(
            new SecretRevealTarget(SecretRevealPurpose.ClientCreated, " client-a "), plaintext!));

        Assert.Equal("plaintext", ex.ParamName);
        Assert.StartsWith("A non-empty plaintext value is required.", ex.Message, StringComparison.Ordinal);
        AdminAuditEvent audit = Assert.Single(auditEvents);
        Assert.Equal(AuditAction.Issue, audit.Action);
        Assert.Equal(AuditOutcome.Denied, audit.Outcome);
        Assert.Equal(AuditReasonCode.ValidationFailed, audit.ReasonCode);
        Assert.Equal("client-a", audit.TargetId);
        Assert.Equal("Secret reveal payload is invalid.", audit.Details);
    }
}
