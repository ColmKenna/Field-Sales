using FieldSales.Tablet.Core;

namespace FieldSales.Tablet.Components.Tests;

/// <summary>WI-079 (T-8.3.2-S) checkpoint: characterisation tests pinning the Low tab's behaviour for orderable Call items and
/// carried gaps before introducing CAN'T ADD.</summary>
public sealed partial class TabletSessionScreenTests
{
    [Fact]
    public async Task Should_ResolveNotAddedAddedAndRemovedAndCountOnlyNotAdded_When_AllLowProductsAreOrderable()
    {
        CallDraft draft = Recording((ColdFlu, "3", true), (Lozenges, "1", true), (Sudocrem125, "0", true), (Plasters, "5", false))
            .TakeOff([Sudocrem125.Id]);
        (Screen screen, _) = await OrderEntryAsync(draft, ShopOrders.Holding(draft.CallId, (ColdFlu, 24m)), draft.CallId);
        await using Screen disposing = screen;

        Assert.Equal("Low (1)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        Assert.Equal(["Cold & Flu Relief 16s: ADDED - 24", "Throat Lozenges 36s: not added", "Sudocrem 125g: REMOVED"],
            LowRows(screen));
        Assert.False(Labelled(screen, $"Add to order: {ColdFlu.Name}"));
        Assert.True(Labelled(screen, $"Add to order: {Lozenges.Name}"));
        Assert.True(Labelled(screen, $"Add to order: {Sudocrem125.Name}"));
    }

    [Fact]
    public async Task Should_ShowCarriedGapsAsNotAddedWithAddAction_When_OrderHasNoCallAndCarriedProductsAreOrderable()
    {
        (Screen screen, _) = await OrderWithNoCallAsync(null,
            Carrying(new(2026, 9, 15), [NappyWipes, Lozenges]), shop: "Carey's");
        await using Screen disposing = screen;

        Assert.Equal("Low (2)", LowTabLabel(screen));
        await OpenLowTabAsync(screen);

        string text = screen.Renderer.Text(screen.Id);
        Assert.Contains("No stock check with this order.", text);
        Assert.Contains("Still open from your call at Carey's - Tue 15 Sep", text);
        Assert.Contains("marked Low 15 Sep", text);
        Assert.Equal(["Nappy Wipes 64s: not added", "Throat Lozenges 36s: not added"], LowRows(screen));
        Assert.True(Labelled(screen, $"Add to order: {NappyWipes.Name}"));
        Assert.True(Labelled(screen, $"Add to order: {Lozenges.Name}"));
    }
}
