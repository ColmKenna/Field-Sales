using System.Text;
using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Api.Tests;

/// <summary>WI-074 (T-7.4.2, D4, D8): the rep's flag as an optional, additive order field, and the receiver's check on it. An
/// order from before the flag, or an unflagged one, reads and writes exactly as before (TabletOrderContractTests).</summary>
[Trait("Category", "Unit")]
public sealed class OrderRepFlagContractTests
{
    private static readonly OrderSnapshotRef Morning = new("1.2", new DateTimeOffset(2026, 10, 29, 6, 30, 0, TimeSpan.Zero));

    private static TabletOrder Order(Guid id, OrderRepFlag? flag = null)
    {
        Guid shop = Guid.NewGuid();
        return new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, shop, shop, "colm",
            new DateOnly(2026, 10, 29), null, Morning,
            [new OrderLine(Guid.NewGuid(), Guid.NewGuid(), "VITD-1000-90", "Vitamin D 1000IU 90s", 12m, "Each",
                new OrderLinePrice(12.50m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), Morning)], flag);
    }

    private static string Json(TabletOrder order) => JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder);

    [Theory]
    [InlineData("Check with Mary about the Christmas order", "{\"note\":\"Check with Mary about the Christmas order\"}")]
    [InlineData(null, "{\"note\":null}")]
    public void Should_RoundTripTheFlagAndNote_When_AFlaggedOrderIsSerialised(string? note, string expected)
    {
        TabletOrder order = Order(Guid.NewGuid(), new OrderRepFlag(note));

        string body = Json(order);
        TabletOrder read = JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!;

        Assert.EndsWith($",\"flag\":{expected}}}", body);
        Assert.Equal(new OrderRepFlag(note), read.Flag);
        Assert.Equal(body, Json(read));
    }

    [Fact]
    public void Should_ReadAsNotFlagged_When_AnOrderFromBeforeTheFlagArrives()
    {
        TabletOrder unflagged = Order(Guid.NewGuid());

        string body = Json(unflagged);

        Assert.DoesNotContain("flag", body, StringComparison.OrdinalIgnoreCase);
        Assert.Null(JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!.Flag);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("   ", null)]
    [InlineData("  Check with Mary  ", null)]
    [InlineData("200", null)]
    [InlineData("201", OrderRepFlag.NoteTooLong)]
    [InlineData("Line one\nline two", OrderRepFlag.NoteHasControlCharacters)]
    [InlineData("Tab\there", OrderRepFlag.NoteHasControlCharacters)]
    public void Should_JudgeTheNoteAsTyped_When_ItIsTrimmedAndChecked(string? typed, string? expected)
    {
        string? note = typed is "200" or "201" ? new string('x', int.Parse(typed)) : typed;

        Assert.Equal(expected, OrderRepFlag.Problem(note));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Check with Mary about the Christmas order")]
    public void Should_ReceiveTheFlaggedOrder_When_TheFlagIsWellFormed(string? note)
    {
        Guid id = Guid.NewGuid();

        TabletOrder? read = TabletWorkReceiver.ReadOrder(id, Encoding.UTF8.GetBytes(Json(Order(id, new OrderRepFlag(note)))), out ReceiveResult? refused);

        Assert.Null(refused);
        Assert.Equal(new OrderRepFlag(note), read!.Flag);
    }

    // D8: a malformed note is a malformed order, refused as Incomplete, which the tablet shows as Needs Attention (WI-042).
    [Theory]
    [InlineData("")]
    [InlineData("  Check with Mary")]
    [InlineData("Line one\nline two")]
    [InlineData("201")]
    public void Should_MarkTheOrderNeedsAttention_When_TheNoteIsMalformed(string note)
    {
        Guid id = Guid.NewGuid();
        string sent = note == "201" ? new string('x', 201) : note;

        TabletOrder? read = TabletWorkReceiver.ReadOrder(id, Encoding.UTF8.GetBytes(Json(Order(id, new OrderRepFlag(sent)))), out ReceiveResult? refused);

        Assert.Null(read);
        Assert.Equal((ReceiveOutcome.Refused, UploadFaults.Incomplete), (refused!.Outcome, refused.Fault));
    }
}
