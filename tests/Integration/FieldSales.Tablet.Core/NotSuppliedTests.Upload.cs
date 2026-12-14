using System.Net;
using System.Text.Json;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>WI-081: told records upload at the next Sync after the rep's work, and stand on the tablet until they do.</summary>
public sealed partial class NotSuppliedTests
{
    private FakeReceiver Receiving()
    {
        FakeReceiver receiver = new(tablet.Server);
        tablet.Server.RespondToUpload = receiver.Respond;
        return receiver;
    }

    private static TabletTold Body(string json) => JsonSerializer.Deserialize(json, ToldJsonContext.Default.TabletTold)!;

    [Fact] // Scenario 11 (S12)
    public async Task Should_UploadTheToldRecordAtTheNextSync_When_ToldThemWasTappedOffline()
    {
        await tablet.SyncAsync(Removals());
        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;
        FakeReceiver receiver = Receiving();

        SyncOutcome outcome = await tablet.Sync().SyncAsync();

        Assert.Equal(SyncStatus.Completed, outcome.Status);
        (string path, string body) = Assert.Single(tablet.Server.Uploads);
        Assert.Equal(TabletUploadContract.ToldRecordPath(told.Id), path);
        Assert.Equal((told.Id, ToldKind.Told, QuinnsOrder), (Body(body).Id, Body(body).Kind, Body(body).OrderId));
        Assert.Equal([Spf30, NappyWipes], Body(body).LineIds);
        Assert.Equal(tablet.Clock.GetUtcNow(), Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold()).SentUtc);
        // Not work: the Sync report counts nothing sent or waiting (D4).
        Assert.Equal((0, 0), (outcome.Upload.Total, outcome.Upload.Sent));

        await tablet.Sync().SyncAsync();
        Assert.Single(receiver.Arrivals); // A sent record isn't sent again.
    }

    [Fact] // Scenario 12 (S12)
    public async Task Should_StayTold_When_ADownloadArrivesBeforeTheToldRecordIsReceived()
    {
        await tablet.SyncAsync(Removals());
        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;

        // The upload fails (the server answers 503) but the download still lands, and the server doesn't have the record yet.
        await tablet.SyncAsync(Removals());

        Assert.Equal([Unsent(), Count(1)], Counters());
        Assert.Equal([CareysOrder], NotSupplied().Read().Select(order => order.OrderId));
        Assert.Null(Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold()).SentUtc);

        Receiving();
        await tablet.SyncAsync(Removals());
        Assert.Equal([TabletUploadContract.ToldRecordPath(told.Id)], tablet.Server.Uploads.Select(upload => upload.Path).Distinct());
        Assert.NotNull(Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold()).SentUtc);
    }

    [Fact] // Scenario 6 (S13), after the told record has uploaded
    public async Task Should_SendAnUndo_When_UndoIsTappedAfterUpload()
    {
        await tablet.SyncAsync(Removals());
        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;
        Receiving();
        await tablet.SyncAsync(Removals());

        Assert.True(NotSupplied().Undo(told));

        Assert.Equal([Unsent(), Count(2)], Counters());
        await tablet.SyncAsync(Removals());
        TabletTold undo = Body(tablet.Server.Uploads[^1].Body);
        Assert.Equal((ToldKind.Undo, (Guid?)told.Id, QuinnsOrder), (undo.Kind, undo.Undoes, undo.OrderId));
        Assert.Equal(TabletUploadContract.ToldRecordPath(undo.Id), tablet.Server.Uploads[^1].Path);
        Assert.All(new UnsentStore(tablet.Workspace()).ReadTold(), row => Assert.NotNull(row.SentUtc));
    }

    [Fact]
    public async Task Should_SendAnUndo_When_UndoIsTappedWhileTheToldRecordIsUploading()
    {
        await tablet.SyncAsync(Removals());
        TabletTold told = NotSupplied().Tell(QuinnsOrder)!;
        FakeReceiver receiver = Receiving();
        receiver.Interfere = (_, arrival) =>
        {
            if (arrival == 1) Assert.True(NotSupplied().Undo(told)); // Not sent yet, so the row is simply deleted.
            return null;
        };

        await tablet.SyncAsync(Removals());

        // The server holds the told record, so the tablet keeps an undo to take it back.
        StoredTold undo = Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal((ToldKind.Undo, (Guid?)told.Id, (DateTimeOffset?)null), (undo.Record.Kind, undo.Record.Undoes, undo.SentUtc));
        Assert.Equal([Unsent(), Count(2)], Counters());
        await tablet.SyncAsync(Removals());
        Assert.Equal([told.Id, undo.Record.Id], receiver.Arrivals);
    }

    [Fact]
    public async Task Should_KeepTheRecordAndNeverResendIt_When_TheServerRefusesIt()
    {
        await tablet.SyncAsync(Removals());
        NotSupplied().Tell(QuinnsOrder);
        tablet.Server.RespondToUpload = _ => new(HttpStatusCode.BadRequest) { Content = new StringContent("""{"fault":"told-invalid"}""") };

        SyncOutcome outcome = await tablet.Sync().SyncAsync();
        await tablet.Sync().SyncAsync();

        Assert.Equal(SyncStatus.Completed, outcome.Status);
        Assert.Equal(0, outcome.Upload.NeedsAttention);
        Assert.Single(tablet.Server.Uploads);
        StoredTold refused = Assert.Single(new UnsentStore(tablet.Workspace()).ReadTold());
        Assert.Equal(((DateTimeOffset?)null, true), (refused.SentUtc, refused.Refusal!.Contains("told-invalid", StringComparison.Ordinal)));
        Assert.Equal([Unsent(), Count(1)], Counters());
    }

    [Fact]
    public async Task Should_UploadToldRecordsAfterTheCallsTheyFollow_When_SyncRuns()
    {
        TabletSnapshot day = Removals();
        await tablet.SyncAsync(day);
        Guid callId = Guid.NewGuid();
        Assert.True(Calls().Save(callId, day.Locations[0].Id, new(CallChannel.InPerson, "Talked through the autumn range")).Succeeded);
        TabletTold careys = NotSupplied().Tell(CareysOrder)!;
        Guid quinns = new UnsentStore(tablet.Workspace()).ReadTold()[0].Record.Id;
        Receiving();

        await tablet.SyncAsync(day);

        Assert.Equal([TabletUploadContract.CallPath(callId), TabletUploadContract.ToldRecordPath(quinns), TabletUploadContract.ToldRecordPath(careys.Id)],
            tablet.Server.Uploads.Select(upload => upload.Path));
    }
}
