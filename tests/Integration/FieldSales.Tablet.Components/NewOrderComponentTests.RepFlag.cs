using FieldSales.Ordering.Contracts;
using FieldSales.Tablet.Components.Pages;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WI-074 (T-7.4.2, MI-09 D1–D3): the rep asks head office to look at an order, with an optional note, on the order
/// screen while the order is In Progress; once it is Ready to Send the request reads back and can't change.</summary>
public sealed partial class NewOrderComponentTests
{
    [Fact]
    public async Task Should_ShowTheCheckboxAndNote_When_AnInProgressOrderIsOpen()
    {
        SavedOrder saved = new(OrderState.InProgress, LineFor(ColdFlu, 24m));
        await using Screen screen = await saved.OpenAsync();
        Assert.Contains(NewOrder.AskHeadOffice, screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("flag-note", screen.Renderer.AttributeValues(screen.Id, "id")); // The note field waits for the tick.

        await screen.Change("rep-flag", true);
        await screen.Until(() => screen.Renderer.AttributeValues(screen.Id, "id").Contains("flag-note"));
        await screen.Change("flag-note", "  Check with Mary about the Christmas order ");
        await screen.Until(() => saved.Order.Flag?.Note is not null);

        Assert.Equal("Check with Mary about the Christmas order", screen.Renderer.InputValue(screen.Id, "flag-note"));
        await screen.Change("rep-flag", false);
        await screen.Until(() => !screen.Renderer.AttributeValues(screen.Id, "id").Contains("flag-note"));
        Assert.Equal([(true, null), (true, "  Check with Mary about the Christmas order "), (false, null)], saved.Flags);
        Assert.Null(saved.Order.Flag);
    }

    [Fact]
    public async Task Should_KeepWhatWasTypedAndSayWhy_When_TheNoteIsRefused()
    {
        SavedOrder saved = new(OrderState.InProgress, LineFor(ColdFlu, 24m)) { Flag = OrderRepFlag.For(null) };
        await using Screen screen = await saved.OpenAsync();
        string tooLong = new('x', OrderRepFlag.MaximumNoteLength + 1);

        await screen.Change("flag-note", tooLong);
        await screen.Until(() => screen.Renderer.Text(screen.Id).Contains(OrderRepFlag.NoteTooLong));

        Assert.Equal(tooLong, screen.Renderer.InputValue(screen.Id, "flag-note"));
        Assert.Null(saved.Order.Flag!.Note);
        string markup = screen.Renderer.Markup(screen.Id);
        Assert.Matches("<input id=\"flag-note\"[^>]*aria-invalid=\"true\" aria-describedby=\"flag-note-problem\"", markup);
        Assert.Contains($"id=\"flag-note-problem\"", markup);
    }

    [Theory]
    [InlineData("Check with Mary about the Christmas order", "Head office is asked to look at this order — Check with Mary about the Christmas order")]
    [InlineData(null, "Head office is asked to look at this order")]
    public async Task Should_ShowTheFlagReadOnly_When_AFlaggedOrderIsReadyToSend(string? note, string expected)
    {
        SavedOrder saved = new(OrderState.ReadyToSend, LineFor(ColdFlu, 24m)) { Flag = OrderRepFlag.For(note) };
        await using Screen screen = await saved.OpenAsync();

        Assert.Contains(expected, screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain("rep-flag", screen.Renderer.AttributeValues(screen.Id, "id"));
        Assert.DoesNotContain(NewOrder.AskHeadOffice, screen.Renderer.Text(screen.Id));
    }

    [Fact]
    public async Task Should_ShowNothingAboutTheFlag_When_AnUnflaggedOrderIsReadyToSend()
    {
        SavedOrder saved = new(OrderState.ReadyToSend, LineFor(ColdFlu, 24m));
        await using Screen screen = await saved.OpenAsync();

        Assert.DoesNotContain("Head office is asked", screen.Renderer.Text(screen.Id));
        Assert.DoesNotContain(NewOrder.AskHeadOffice, screen.Renderer.Text(screen.Id));
    }
}
