using System.Text.Json;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>Characterization tests locking in malformed JSON state handling across UnsentView, UnsentStore, and WorkUploader,
/// as well as multi-step schema upgrades in <see cref="UnsentStore"/>.</summary>
[Trait("Category", "Integration")]
public sealed class OfflineOrderWorkflowCharacterizationTests : IDisposable
{
    private readonly TestTablet tablet = new();

    public void Dispose() => tablet.Dispose();

    private UnsentStore Unsent() => new(tablet.Workspace());

    private void InsertRawWorkRow(Guid id, UnsentKind kind, string rawJson)
    {
        // Ensure schema exists first, then insert raw JSON directly so Save's object validation is bypassed.
        _ = Unsent().Read();
        using SqliteConnection connection = SqliteEngine.Open(tablet.Workspace().UnsentPath);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "INSERT INTO work(id, kind, saved_utc, json) VALUES($id, $kind, $saved, $json)";
        command.Parameters.AddWithValue("$id", id.ToString());
        command.Parameters.AddWithValue("$kind", kind.ToString());
        command.Parameters.AddWithValue("$saved", tablet.Clock.GetUtcNow().ToString("O"));
        command.Parameters.AddWithValue("$json", rawJson);
        command.ExecuteNonQuery();
    }

    [Fact]
    public void Should_IgnoreMalformedAndNonObjectOrderJson_When_BuildingUploadQueue()
    {
        DateTimeOffset now = tablet.Clock.GetUtcNow();
        Guid validReadyId = Guid.NewGuid();
        UnsentItem[] items =
        [
            new(Guid.NewGuid(), UnsentKind.Order, now, "{not-valid-json"),
            new(Guid.NewGuid(), UnsentKind.Order, now, "[]"),
            new(Guid.NewGuid(), UnsentKind.Order, now, "\"ReadyToSend\""),
            new(Guid.NewGuid(), UnsentKind.Order, now, "123"),
            new(Guid.NewGuid(), UnsentKind.Order, now, "null"),
            new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":42}"""),
            new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":"InProgress"}"""),
            new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":"Unknown"}"""),
            new(validReadyId, UnsentKind.Order, now, """{"state":"ReadyToSend"}""")
        ];

        IReadOnlyList<UnsentItem> queue = WorkUploader.Queue(items);

        UnsentItem queued = Assert.Single(queue);
        Assert.Equal(validReadyId, queued.Id);
    }

    [Fact]
    public void Should_ThrowJsonException_When_SummariseEncountersMalformedOrderJson()
    {
        InsertRawWorkRow(Guid.NewGuid(), UnsentKind.Order, "{broken");

        Assert.ThrowsAny<JsonException>(() => Unsent().Summarise());
    }

    [Fact]
    public void Should_ClassifyValidOrderStatesAndIgnoreUnknownStates_When_Summarising()
    {
        DateTimeOffset now = tablet.Clock.GetUtcNow();
        Unsent().Save(new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":"InProgress"}"""));
        Unsent().Save(new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":"ReadyToSend"}"""));
        Unsent().Save(new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":"LegacyState"}"""));
        Unsent().Save(new(Guid.NewGuid(), UnsentKind.Order, now, """{"state":123}"""));
        Unsent().Save(new(Guid.NewGuid(), UnsentKind.Call, now, """{"channel":"InPerson"}"""));

        UnsentSummary summary = Unsent().Summarise();

        Assert.Equal(new UnsentSummary(Total: 5, InProgress: 1, ReadyToSend: 2, NeedsAttention: 0), summary);
    }

    [Fact]
    public void Should_DeferMalformedJsonFailureUntilSectionIsAccessed_When_ConstructingUnsentView()
    {
        DateTimeOffset now = tablet.Clock.GetUtcNow();
        UnsentItem malformedOrder = new(Guid.NewGuid(), UnsentKind.Order, now, "{broken");

        // Construction must not parse Item.Json.
        UnsentView view = new(malformedOrder, "Shop details unavailable", null, null);

        Assert.ThrowsAny<JsonException>(() => _ = view.Section);
    }

    [Fact]
    public void Should_NotParseOrderJsonForRejectedOrCallItems_When_ReadingUnsentViewSection()
    {
        DateTimeOffset now = tablet.Clock.GetUtcNow();
        UploadRejection rejection = new("order-invalid", "Bad request", 400, now);
        UnsentView rejectedMalformedOrder = new(
            new(Guid.NewGuid(), UnsentKind.Order, now, "{broken") { Rejection = rejection },
            "Shop", null, null);
        UnsentView malformedCall = new(
            new(Guid.NewGuid(), UnsentKind.Call, now, "{broken"),
            "Shop", null, null);

        Assert.Equal(UnsentSection.NeedsAttention, rejectedMalformedOrder.Section);
        Assert.Equal(UnsentSection.ReadyToSend, malformedCall.Section);
    }

    [Fact]
    public void Should_UpgradeFromFormat1To7AndPreserveWork_When_Format1DatabaseIsOpened()
    {
        RepWorkspace workspace = tablet.Workspace();
        Directory.CreateDirectory(Path.GetDirectoryName(workspace.UnsentPath)!);
        Guid existingId = Guid.NewGuid();
        string savedUtc = tablet.Clock.GetUtcNow().ToString("O");
        string json = """{"state":"InProgress"}""";

        using (SqliteConnection connection = SqliteEngine.Open(workspace.UnsentPath))
        {
            SqliteEngine.Execute(connection, """
                CREATE TABLE work(id TEXT PRIMARY KEY, kind TEXT NOT NULL CHECK(kind IN ('Call','Order','ScheduleChange')),
                    saved_utc TEXT NOT NULL, json TEXT NOT NULL);
                PRAGMA user_version=1;
                """);
            using SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO work(id, kind, saved_utc, json) VALUES($id, 'Order', $saved, $json)";
            insert.Parameters.AddWithValue("$id", existingId.ToString());
            insert.Parameters.AddWithValue("$saved", savedUtc);
            insert.Parameters.AddWithValue("$json", json);
            insert.ExecuteNonQuery();
        }

        IReadOnlyList<UnsentItem> items = Unsent().Read();

        UnsentItem preserved = Assert.Single(items);
        Assert.Equal(existingId, preserved.Id);
        Assert.Equal(json, preserved.Json);
        Assert.Empty(Unsent().ReadPendingTold());
        Assert.True(Unsent().MarkSent(existingId, tablet.Clock.GetUtcNow()));
        Assert.Single(Unsent().ReadSent());

        using SqliteConnection check = SqliteEngine.Open(workspace.UnsentPath);
        using SqliteCommand version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal(7L, (long)version.ExecuteScalar()!);
    }

    [Fact]
    public async Task Should_UpgradeFromFormat2To7AndBackfillSentKeys_When_Format2DatabaseIsOpened()
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 1, products: 1, version: SnapshotContract.CurrentVersion);
        await tablet.SyncAsync(snapshot);

        // Capture a valid order and serialize it so we can seed a format 2 database with a sent row.
        OrderStore orders = new(tablet.Workspace(), tablet.Clock);
        Guid orderId = Guid.NewGuid();
        TabletOrder order = orders.AddLine(orderId, snapshot.Locations[0].Id, snapshot.Products[0].Id, 6m).Order!;
        string orderJson = Unsent().Find(orderId)!.Json;
        DateTimeOffset savedUtc = tablet.Clock.GetUtcNow();
        DateTimeOffset sentUtc = savedUtc.AddMinutes(5);

        // Replace the Unsent database with a pure format 2 database containing that sent order.
        RepWorkspace workspace = tablet.Workspace();
        foreach (string suffix in new[] { "", "-wal", "-shm" })
        {
            string file = workspace.UnsentPath + suffix;
            if (File.Exists(file)) File.Delete(file);
        }

        using (SqliteConnection connection = SqliteEngine.Open(workspace.UnsentPath))
        {
            SqliteEngine.Execute(connection, """
                CREATE TABLE work(id TEXT PRIMARY KEY, kind TEXT NOT NULL CHECK(kind IN ('Call','Order','ScheduleChange')),
                    saved_utc TEXT NOT NULL, json TEXT NOT NULL);
                CREATE TABLE sent(id TEXT PRIMARY KEY, kind TEXT NOT NULL CHECK(kind IN ('Call','Order','ScheduleChange')),
                    saved_utc TEXT NOT NULL, sent_utc TEXT NOT NULL, json TEXT NOT NULL);
                PRAGMA user_version=2;
                """);
            using SqliteCommand insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO sent(id, kind, saved_utc, sent_utc, json) VALUES($id, 'Order', $saved, $sent, $json)";
            insert.Parameters.AddWithValue("$id", order.Id.ToString());
            insert.Parameters.AddWithValue("$saved", savedUtc.ToString("O"));
            insert.Parameters.AddWithValue("$sent", sentUtc.ToString("O"));
            insert.Parameters.AddWithValue("$json", orderJson);
            insert.ExecuteNonQuery();
        }

        // Opening upgrades format 2 -> 3 -> 4 -> 5 -> 6 (with KeySent backfill) -> 7.
        IReadOnlyList<SentItem> sentForLocation = Unsent().ReadSent(order.LocationId);

        SentItem upgraded = Assert.Single(sentForLocation);
        Assert.Equal(order.Id, upgraded.Item.Id);

        using SqliteConnection check = SqliteEngine.Open(workspace.UnsentPath);
        using SqliteCommand version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal(7L, (long)version.ExecuteScalar()!);

        using SqliteCommand keyQuery = check.CreateCommand();
        keyQuery.CommandText = "SELECT location_id, work_date FROM sent WHERE id=$id";
        keyQuery.Parameters.AddWithValue("$id", order.Id.ToString());
        using SqliteDataReader reader = keyQuery.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(order.LocationId.ToString(), reader.GetString(0));
        Assert.Equal(order.TakenOn.ToString("yyyy-MM-dd"), reader.GetString(1));
    }
}
