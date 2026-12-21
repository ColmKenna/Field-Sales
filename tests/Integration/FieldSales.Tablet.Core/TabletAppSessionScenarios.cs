using FieldSales.Tablet;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Tablet.Core.Tests;

[Trait("Category", "Integration")]
public sealed partial class TabletAppSessionScenarios
{
    [Fact]
    public async Task Should_CountOnlyTheActiveRepsWork_When_PreparingSignOut()
    {
        using SessionTablet tablet = new();
        using TabletApp app = Create(tablet);
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        TabletSignOutScenarios.SaveWork(tablet.Device);
        long colmSession = app.SessionVersion;
        Assert.Equal([UnsentKind.Call, UnsentKind.Call, UnsentKind.Order], await app.ReadUnsentKindsAsync(colmSession));
        Assert.True(await app.SignOutAsync(colmSession));
        await Assert.ThrowsAsync<OperationCanceledException>(() => app.ReadUnsentKindsAsync(colmSession));

        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("aoife"));
        Assert.Empty(await app.ReadUnsentKindsAsync(app.SessionVersion));
        Assert.False(await app.SignOutAsync(colmSession));
        Assert.Equal("aoife", (await app.EnterAsync()).RepSubject);
    }

    [Fact]
    public async Task Should_RejectOldHandoffsAndDirectEntry_When_ManualSignOutEndsTheSession()
    {
        using SessionTablet tablet = new();
        using TabletApp app = Create(tablet);
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        TabletEntry old = await app.EnterAsync();
        app.HandOff(old);
        Assert.True(await app.SignOutAsync(old.SessionVersion));
        Assert.Null((await app.EnterOnArrivalAsync()).RepSubject);
        app.HandOff(old);
        Assert.Null((await app.EnterOnArrivalAsync()).RepSubject);
        Assert.Null((await app.EnterAsync()).RepSubject);
    }

    [Fact]
    public async Task Should_CheckTheWindowAgain_When_ACachedHomeCrossesExpiry()
    {
        using SessionTablet tablet = new();
        using TabletApp app = Create(tablet);
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        tablet.Clock.UtcNow = SessionTablet.Morning.AddHours(24).AddTicks(-1);
        app.HandOff(await app.EnterAsync());
        tablet.Clock.UtcNow = SessionTablet.Morning.AddHours(24);
        Assert.Null((await app.EnterOnArrivalAsync()).RepSubject);
    }

    [Fact]
    public async Task Should_CancelTheOldSyncResult_When_SignOutHappensDuringDownload()
    {
        using SessionTablet tablet = new();
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        UnsentItem[] captured = TabletSignOutScenarios.SaveWork(tablet.Device);
        string generation = new SnapshotStore(tablet.Device.Workspace("colm")).ReadActive()!.Generation;
        using PausedApi api = new();
        using HttpClient client = new(api) { BaseAddress = new("https://api.test/") };
        using TabletApp app = new(tablet.Device, new(client, tablet.Identity.Client()), new TestSpace(), tablet.Clock, NullLogger<TabletApp>.Instance);
        Task<SyncOutcome> sync = app.SyncAsync("colm");
        await api.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await app.SignOutAsync(app.SessionVersion);
        tablet.Server.Serve(EncodedSnapshot.From(Snapshots.Build("colm", 1, 2, label: "B")));
        api.Result.SetResult(tablet.Server.Respond(new HttpRequestMessage()));
        SyncOutcome late = await sync.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(SyncStatus.Cancelled, late.Status);
        Assert.Null(late.Active);
        Assert.Null((await app.EnterAsync()).RepSubject);
        Assert.Equal(generation, new SnapshotStore(tablet.Device.Workspace("colm")).ReadActive()!.Generation);
        Assert.Equal(captured, new UnsentStore(tablet.Device.Workspace("colm")).Read());
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("signed-out")]
    [InlineData("another-rep")]
    public async Task Should_KeepRejectedWork_When_ADeleteUsesAnExpiredOrDifferentSession(string change)
    {
        using SessionTablet tablet = new();
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        using TabletApp app = Create(tablet);
        UnsentStore store = new(tablet.Device.Workspace("colm"));
        UnsentItem captured = TabletSignOutScenarios.SaveWork(tablet.Device).First(item => item.Kind == UnsentKind.Call);
        Assert.True(store.MarkNeedsAttention(captured, new("incomplete", "missing field", 400, tablet.Clock.GetUtcNow())));
        long version = app.SessionVersion;
        if (change == "expired") tablet.Clock.UtcNow = SessionTablet.Morning.AddHours(24);
        else
        {
            await app.SignOutAsync(version);
            if (change == "another-rep") await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("aoife"));
        }

        Assert.False(await app.ChangeRejectedWorkAsync("colm", captured.Id, version, delete: true, confirmed: true));
        Assert.NotNull(store.Find(captured.Id)!.Rejection);
    }

    [Fact]
    public async Task Should_LogCleanupFailures_When_SyncAsyncBackgroundCleanupFails()
    {
        using SessionTablet tablet = new();
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        AddFailingRetiredGeneration(tablet.Device.Workspace("colm"));
        tablet.Server.Serve(EncodedSnapshot.From(Snapshots.Build("colm", locations: 3, products: 20, label: "Next")));

        RecordingLogger logger = new();
        using TabletApp app = new(tablet.Device, new(tablet.Server.Client(), tablet.Identity.Client()), new TestSpace(), tablet.Clock, logger);

        SyncOutcome outcome = await app.SyncAsync("colm");

        Assert.Equal(SyncStatus.Completed, outcome.Status);
        var logged = await logger.FirstError.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.IsType<SqliteException>(logged.Exception);
    }

    [Fact]
    public async Task Should_LogCleanupFailures_When_ResumeCleanupFails()
    {
        using SessionTablet tablet = new();
        await tablet.Device.CompleteSignInAsync(SessionTablet.SignIn("colm"));
        await tablet.SyncAsync("colm");
        AddFailingRetiredGeneration(tablet.Device.Workspace("colm"));

        RecordingLogger logger = new();
        using TabletApp app = new(tablet.Device, new(tablet.Server.Client(), tablet.Identity.Client()), new TestSpace(), tablet.Clock, logger);

        app.ResumeCleanup("colm");

        var logged = await logger.FirstError.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.IsType<SqliteException>(logged.Exception);
    }

    private static void AddFailingRetiredGeneration(RepWorkspace workspace)
    {
        using SqliteConnection connection = new($"Data Source={workspace.SnapshotPath};Pooling=False");
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO generations(id, state, completed, manifest)
            VALUES ('retired-failure-test', 'retired', '2026-10-01T07:00:00Z', '{}');
            CREATE TRIGGER fail_retired_delete
            BEFORE DELETE ON generations
            BEGIN
                SELECT RAISE(ABORT, 'simulated cleanup failure');
            END;
            """;
        command.ExecuteNonQuery();
    }

    private static TabletApp Create(SessionTablet tablet) => new(tablet.Device,
        new(tablet.Server.Client(), tablet.Identity.Client()), new TestSpace(), tablet.Clock, NullLogger<TabletApp>.Instance);

    private sealed class RecordingLogger : ILogger<TabletApp>
    {
        public TaskCompletionSource<(LogLevel Level, Exception? Exception, string Message)> FirstError { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Error)
                FirstError.TrySetResult((logLevel, exception, formatter(state, exception)));
        }
    }

    private sealed class PausedApi : HttpMessageHandler
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<HttpResponseMessage> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Started.SetResult(); return Result.Task; }
    }
}
