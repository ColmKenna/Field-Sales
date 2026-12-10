using System.Text.Json;
using FieldSales.Web.Security;
using Microsoft.AspNetCore.DataProtection;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]
public sealed class AccessChangedTokenServiceTests
{
    private readonly IDataProtectionProvider protection = new EphemeralDataProtectionProvider();
    private readonly StepClock clock = new();

    private AccessChangedTokenService Tokens => new(protection, clock);

    [Fact]
    public void Should_ReadBackTheSubjectAreaAndWrite_When_TheTokenIsFresh()
    {
        AccessChangedState? state = Tokens.Read(Tokens.Create("staff-1", StaffAreas.HeadOffice, wasWrite: true));

        Assert.Equal(new AccessChangedState("staff-1", StaffAreas.HeadOffice, true, clock.Now.AddMinutes(5)), state);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(5, false)]
    public void Should_RefuseTheToken_When_FiveMinutesHavePassed(int minutes, bool readable)
    {
        string token = Tokens.Create("staff-1", StaffAreas.Rep, wasWrite: false);
        clock.Now = clock.Now.AddMinutes(minutes);

        Assert.Equal(readable, Tokens.Read(token) is not null);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-protected-token")]
    public void Should_RefuseTheToken_When_ItIsMissingOrNotProtected(string? token) => Assert.Null(Tokens.Read(token));

    [Fact]
    public void Should_RefuseTheToken_When_ItHasBeenAltered()
    {
        string token = Tokens.Create("staff-1", StaffAreas.Manager, wasWrite: false);
        string altered = token[..^2] + (token[^2] == 'A' ? "B" : "A") + token[^1];

        Assert.Null(Tokens.Read(altered));
    }

    [Fact]
    public void Should_RefuseTheToken_When_ItWasProtectedForAnotherPurpose()
    {
        string json = JsonSerializer.Serialize(new AccessChangedState("staff-1", StaffAreas.Rep, false, clock.Now.AddMinutes(5)));
        string other = protection.CreateProtector("StaffTicket.v1").Protect(json);

        Assert.Null(Tokens.Read(other));
    }

    private sealed class StepClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
