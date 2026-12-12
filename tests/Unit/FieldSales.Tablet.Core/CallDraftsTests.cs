namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Unit")]
public sealed class CallDraftsTests
{
    [Fact]
    public void Should_KeepEachDraftInItsOwnSlot_When_OrderEntryUpdatesBothCallsAtOneShop()
    {
        CallDrafts drafts = new();
        Guid shop = Guid.NewGuid(), original = Guid.NewGuid();
        CallDraft current = new(Guid.NewGuid(), null, "New call", true);
        CallDraft followUp = new(Guid.NewGuid(), null, "Follow-up", true);
        drafts.Keep("colm", 1, shop, current);
        drafts.KeepFollowUp("colm", 1, shop, original, followUp);

        CallDraft updated = followUp with { AddedToOrder = true };
        drafts.KeepCall("colm", 1, shop, updated);
        Assert.Equal(updated, drafts.ReadCall("colm", 1, shop, followUp.CallId));
        Assert.Equal(current, drafts.ReadCall("colm", 1, shop, current.CallId));

        CallDraft changed = current with { AddedToOrder = true };
        drafts.KeepCall("colm", 1, shop, changed);
        Assert.Equal(changed, drafts.Read("colm", 1, shop));
        Assert.Equal(updated, drafts.ReadFollowUp("colm", 1, original));
        Assert.Equal(original, drafts.OriginalOf("colm", 1, followUp.CallId));
        Assert.Null(drafts.OriginalOf("colm", 1, current.CallId));
    }

    [Fact]
    public void Should_RestoreACorrectionOnlyForTheMatchingCallAndSession_UntilItIsSaved()
    {
        CallDrafts drafts = new();
        Guid call = Guid.NewGuid();
        CallDraft correction = new(call, null, "Correction", true);
        drafts.KeepEdit("colm", 1, correction);

        Assert.Null(drafts.ReadEdit("niamh", 1, call));
        Assert.Null(drafts.ReadEdit("colm", 2, call));
        Assert.Null(drafts.ReadEdit("colm", 1, Guid.NewGuid()));
        Assert.Equal(correction, drafts.ReadEdit("colm", 1, call));
        drafts.Corrected("colm", 1, call);
        Assert.Null(drafts.ReadEdit("colm", 1, call));
    }

    [Fact]
    public void Should_HideTheFollowUp_When_TheRepSessionShopOrCallDoesNotMatch()
    {
        CallDrafts drafts = new();
        Guid shop = Guid.NewGuid(), call = Guid.NewGuid();
        Assert.Null(drafts.ReadCall("colm", 1, shop, call));
        Assert.Null(drafts.OriginalOf("colm", 1, call));
        drafts.KeepFollowUp("colm", 1, shop, Guid.NewGuid(), new(call, null, "Follow-up", true));

        Assert.Null(drafts.OriginalOf("niamh", 1, call));
        Assert.Null(drafts.OriginalOf("colm", 2, call));
        Assert.Null(drafts.ReadCall("niamh", 1, shop, call));
        Assert.Null(drafts.ReadCall("colm", 2, shop, call));
        Assert.Null(drafts.ReadCall("colm", 1, Guid.NewGuid(), call));
        Assert.Null(drafts.ReadCall("colm", 1, shop, Guid.NewGuid()));
    }
}
