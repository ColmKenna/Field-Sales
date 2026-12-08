using System.Text.Json;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-074 (T-7.4.2, MI-09 D2–D4): a rep's "please look at this" on an unsent order, kept in the Unsent body so it uploads
/// with the order. It changes only while the order is In Progress, like its lines.</summary>
[Trait("Category", "Integration")]
public sealed class OrderRepFlagTests : IDisposable
{
    private readonly TestTablet tablet = new();

    public OrderRepFlagTests()
    {
        FakeReceiver receiver = new(tablet.Server);
        tablet.Server.RespondToUpload = receiver.Respond;
    }

    public void Dispose() => tablet.Dispose();

    private OrderStore Orders() => new(tablet.Workspace(), tablet.Clock);
    private UnsentStore Unsent() => new(tablet.Workspace());

    private async Task<(TabletSnapshot Day, Guid Order)> InProgressOrderAsync()
    {
        TabletSnapshot day = Snapshots.Build("colm", 1, 1);
        await tablet.SyncAsync(day);
        Guid id = Guid.NewGuid();
        Assert.True(Orders().AddLine(id, day.Locations[0].Id, day.Products[0].Id, 24m).Succeeded);
        return (day, id);
    }

    // The order as it will upload: the body saved in Unsent.
    private TabletOrder Saved(Guid id) => JsonSerializer.Deserialize(
        Unsent().Find(id)!.Json, OrderJsonContext.Default.TabletOrder)!;

    [Theory]
    [InlineData("  Check with Mary about the Christmas order ", "Check with Mary about the Christmas order")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public async Task Should_SaveTheFlagWithItsTrimmedNote_When_TheRepTicksItWhileInProgress(string? typed, string? expected)
    {
        (_, Guid id) = await InProgressOrderAsync();

        OrderResult result = Orders().SetFlag(id, flagged: true, typed);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(new OrderRepFlag(expected), Saved(id).Flag);
        Assert.Equal(OrderState.InProgress, Saved(id).State);
    }

    [Fact]
    public async Task Should_ClearTheFlagAndNote_When_TheRepUnticksIt()
    {
        (_, Guid id) = await InProgressOrderAsync();
        Assert.True(Orders().SetFlag(id, true, "Check with Mary").Succeeded);

        Assert.True(Orders().SetFlag(id, flagged: false, "ignored").Succeeded);

        Assert.Null(Saved(id).Flag);
        Assert.DoesNotContain("\"flag\"", Unsent().Find(id)!.Json);
    }

    [Fact]
    public async Task Should_RefuseTheChange_When_TheOrderIsReadyToSendOrSent()
    {
        (TabletSnapshot day, Guid id) = await InProgressOrderAsync();
        Assert.True(Orders().SetFlag(id, true, "Check with Mary").Succeeded);
        Assert.True(Orders().MarkReadyToSend(id).Succeeded);

        Assert.Equal(OrderStore.AlreadyReady, Orders().SetFlag(id, false, null).Error);
        Assert.True(Orders().Reopen(id).Succeeded);
        Assert.True(Orders().SetFlag(id, true, "Check with Mary after Christmas").Succeeded);
        Assert.True(Orders().MarkReadyToSend(id).Succeeded);
        tablet.Clock.Advance(TimeSpan.FromMinutes(1));
        tablet.Server.Serve(EncodedSnapshot.From(day));
        await tablet.Sync().SyncAsync();

        Assert.Equal(OrderStanding.Sent, Orders().Read(id)!.Standing);
        Assert.Equal(OrderStore.NotChangeable, Orders().SetFlag(id, false, null).Error);
        TabletOrder sent = JsonSerializer.Deserialize(Assert.Single(Unsent().ReadSent()).Item.Json, OrderJsonContext.Default.TabletOrder)!;
        Assert.Equal(new OrderRepFlag("Check with Mary after Christmas"), sent.Flag);
    }

    [Theory]
    [InlineData(201, "", OrderRepFlag.NoteTooLong)]
    [InlineData(10, "\n", OrderRepFlag.NoteHasControlCharacters)]
    [InlineData(10, "\t", OrderRepFlag.NoteHasControlCharacters)]
    public async Task Should_RefuseTheNote_When_ItIsOver200CharactersOrHasControlCharacters(int length, string inside, string expected)
    {
        (_, Guid id) = await InProgressOrderAsync();
        Assert.True(Orders().SetFlag(id, true, "Check with Mary").Succeeded);
        string note = new string('x', length / 2) + inside + new string('x', length - length / 2);

        Assert.Equal(expected, Orders().SetFlag(id, true, note).Error);

        Assert.Equal(new OrderRepFlag("Check with Mary"), Saved(id).Flag);
    }

    [Fact]
    public async Task Should_AcceptA200CharacterNote_When_ItIsAtTheLimit()
    {
        (_, Guid id) = await InProgressOrderAsync();
        string note = new('x', OrderRepFlag.MaximumNoteLength);

        Assert.True(Orders().SetFlag(id, true, $"  {note}  ").Succeeded);

        Assert.Equal(note, Saved(id).Flag!.Note);
    }
}
