using System.ComponentModel.DataAnnotations;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.Extensions.Logging;

namespace FieldSales.Api.Tests;

// WI-073 (T-7.4.1): order annotations at the rule level: New location's wording and limit, the order notes are listed in, an
// annotator that fails, and the setting's range. The acceptance job, release and storage are covered by OrderAnnotationTests.
[Trait("Category", "Unit")]
public sealed class OrderAnnotationRulesTests
{
    private static readonly DateTimeOffset Accepted = new(2026, 10, 8, 15, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(1, 3, "New location — 1st order")]
    [InlineData(2, 3, "New location — 2nd order")]
    [InlineData(3, 3, "New location — 3rd order")]
    [InlineData(4, 3, null)]
    [InlineData(5, 5, "New location — 5th order")]
    [InlineData(1, 0, null)]
    public void Should_ReadNewLocationNthOrder_When_TheOrderIsWithinTheThreshold(int number, int limit, string? expected)
    {
        OrderNote? note = NewLocationAnnotator.Note(number, limit);

        Assert.Equal(expected, note?.Text);
        if (note is not null) Assert.Equal((NewLocationAnnotator.Kind, OrderAnnotationRank.NewLocation), (note.Kind, note.Rank));
    }

    [Fact] // S1, as notes rather than a Flagged section
    public async Task Should_ListNotesMostConsequentialFirst_When_SeveralAnnotatorsApply()
    {
        OrderAnnotations annotations = new(
            [
                new Fixed(new OrderNote("RepFlagged", OrderAnnotationRank.RepFlagged, "Rep-flagged")),
                new Fixed(new OrderNote("UnavailableLine", OrderAnnotationRank.UnavailableLine, "Unavailable line — Autumn Cough Syrup 100ml")),
                new Fixed(new OrderNote("Large", OrderAnnotationRank.Large, "Large — 3.2× target for October"))
            ], new Recording());
        OrderAnnotationContext order = Order();

        IReadOnlyList<OrderAnnotation> notes = await annotations.AnnotateAsync(order, Accepted, default);

        Assert.Equal(["Unavailable line — Autumn Cough Syrup 100ml", "Large — 3.2× target for October", "Rep-flagged"],
            notes.Select(note => note.Text));
        Assert.Equal([1, 2, 3], notes.Select(note => note.Position));
        Assert.All(notes, note => Assert.Equal((order.Order.Id, Accepted), (note.OrderId, note.RecordedUtc)));
    }

    [Fact]
    public async Task Should_AcceptWithoutTheNote_When_AnAnnotatorFails()
    {
        Recording log = new();
        OrderAnnotations annotations = new(
            [
                new Failing(),
                new Fixed(new OrderNote("Blank", 5, "  ")),
                new Fixed(new OrderNote(NewLocationAnnotator.Kind, OrderAnnotationRank.NewLocation, "New location — 2nd order"))
            ], log);

        IReadOnlyList<OrderAnnotation> notes = await annotations.AnnotateAsync(Order(), Accepted, default);

        Assert.Equal(["New location — 2nd order"], notes.Select(note => note.Text));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(nameof(Failing)));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("unusable note"));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(0, 1)]
    [InlineData(OrderAnnotation.MaximumKindLength + 1, 1)]
    [InlineData(1, null)]
    [InlineData(1, 0)]
    [InlineData(1, OrderAnnotation.MaximumTextLength + 1)]
    public async Task Should_OmitInvalidNotesAndKeepTheNextNoteAtTheLimits_When_Annotating(int? kindLength, int? textLength)
    {
        string? kind = kindLength is int k ? new string('K', k) : null;
        string? text = textLength is int t ? new string('T', t) : null;
        string longestKind = new('K', OrderAnnotation.MaximumKindLength);
        string longestText = new('T', OrderAnnotation.MaximumTextLength);
        Recording log = new();
        OrderAnnotations annotations = new(
            [
                new Fixed(new OrderNote(kind!, 1, text!)),
                new Fixed(new OrderNote(longestKind, 2, longestText))
            ], log);

        IReadOnlyList<OrderAnnotation> notes = await annotations.AnnotateAsync(Order(), Accepted, default);

        OrderAnnotation note = Assert.Single(notes);
        Assert.Equal((longestKind, longestText, 1), (note.Kind, note.Text, note.Position));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("unusable note"));
    }

    [Theory] // WI-074 D5
    [InlineData("Check with Mary about the Christmas order", "Rep-flagged — Check with Mary about the Christmas order")]
    [InlineData(null, "Rep-flagged")]
    public async Task Should_ReadRepFlagged_When_TheRepFlaggedTheOrder(string? note, string expected)
    {
        OrderAnnotationContext order = Order();
        order = order with { Captured = order.Captured with { Flag = new OrderRepFlag(note) } };

        OrderNote note1 = Assert.Single(await new RepFlaggedAnnotator().AnnotateAsync(order, default));

        Assert.Equal((RepFlaggedAnnotator.Kind, OrderAnnotationRank.RepFlagged, expected), (note1.Kind, note1.Rank, note1.Text));
        Assert.Empty(await new RepFlaggedAnnotator().AnnotateAsync(Order(), default));
    }

    [Fact] // D4 against the stored column: the longest note fits in an annotation.
    public async Task Should_FitTheLongestNote_When_ItIsRecordedAsAnAnnotation()
    {
        OrderAnnotations annotations = new([new RepFlaggedAnnotator()], new Recording());
        OrderAnnotationContext order = Order();
        order = order with { Captured = order.Captured with { Flag = new OrderRepFlag(new string('x', OrderRepFlag.MaximumNoteLength)) } };

        OrderAnnotation annotation = Assert.Single(await annotations.AnnotateAsync(order, Accepted, CancellationToken.None));

        Assert.Equal(RepFlaggedAnnotator.Kind, annotation.Kind);
        Assert.True(annotation.Text.Length <= OrderAnnotation.MaximumTextLength);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void Should_RefuseToStart_When_TheNewLocationSettingIsOutOfRange(int orders, bool valid)
    {
        OrderAnnotationOptions options = new() { NewLocationOrders = orders };

        Assert.Equal(valid, Validator.TryValidateObject(options, new ValidationContext(options), [], validateAllProperties: true));
    }

    private static OrderAnnotationContext Order()
    {
        OrderSnapshotRef snapshot = new("1.2", new DateTimeOffset(2026, 10, 1, 6, 42, 0, TimeSpan.Zero));
        Guid location = Guid.NewGuid();
        TabletOrder captured = new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend, location,
            location, "colm", new DateOnly(2026, 10, 8), null, snapshot,
            [new OrderLine(Guid.NewGuid(), Guid.NewGuid(), "SUN-30", "SPF30", 12, "Each",
                new OrderLinePrice(8.95m, OrderContract.BasePriceKind, OrderContract.BasePriceLabel, []), snapshot)]);
        return new OrderAnnotationContext(ReceivedOrder.Pending(captured, Accepted.AddHours(-5), Accepted), captured);
    }

    private sealed class Fixed(OrderNote note) : IOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([note]);
    }

    [Fact]
    public async Task Should_AcceptWithoutTheNote_When_ABatchAnnotatorFailsToPrepare()
    {
        Recording log = new();
        OrderAnnotations annotations = new(
            [
                new FailingBatch(),
                new Fixed(new OrderNote(NewLocationAnnotator.Kind, OrderAnnotationRank.NewLocation, "New location — 1st order"))
            ], log);
        OrderAnnotationContext order = Order();

        OrderAnnotationBatch batch = await annotations.PrepareBatchAsync([order], default);
        IReadOnlyList<OrderAnnotation> notes = await batch.AnnotateAsync(order, Accepted, default);
        batch.OnAccepted(order);

        Assert.Equal(["New location — 1st order"], notes.Select(note => note.Text));
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(nameof(FailingBatch)));
    }

    [Fact]
    public async Task Should_NotifyAllPreparedBatchesAndIsolateErrors_When_OnAcceptedIsCalled()
    {
        Recording log = new();
        List<Guid> notified = [];
        OrderAnnotations annotations = new(
            [
                new ThrowingOnAcceptedBatch(),
                new RecordingOnAcceptedBatch(notified)
            ], log);
        OrderAnnotationContext order = Order();

        OrderAnnotationBatch batch = await annotations.PrepareBatchAsync([order], default);
        batch.OnAccepted(order);

        Assert.Equal([order.Order.Id], notified);
        Assert.Contains(log.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains(nameof(ThrowingOnAcceptedBatch)));
    }

    private sealed class ThrowingOnAcceptedBatch : IBatchOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([]);

        public Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct) =>
            Task.FromResult<IOrderAnnotationBatch>(new Batch());

        private sealed class Batch : IOrderAnnotationBatch
        {
            public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
                Task.FromResult<IReadOnlyList<OrderNote>>([]);

            public void OnAccepted(OrderAnnotationContext order) =>
                throw new InvalidOperationException("Post-commit callback failed.");
        }
    }

    private sealed class RecordingOnAcceptedBatch(List<Guid> notified) : IBatchOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([]);

        public Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct) =>
            Task.FromResult<IOrderAnnotationBatch>(new Batch(notified));

        private sealed class Batch(List<Guid> notified) : IOrderAnnotationBatch
        {
            public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
                Task.FromResult<IReadOnlyList<OrderNote>>([]);

            public void OnAccepted(OrderAnnotationContext order) => notified.Add(order.Order.Id);
        }
    }

    private sealed class Failing : IOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            throw new InvalidOperationException("The baseline couldn't be read.");
    }

    private sealed class FailingBatch : IBatchOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            throw new InvalidOperationException("The baseline couldn't be read.");

        public Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct) =>
            throw new InvalidOperationException("Batch prefetch failed.");
    }

    private sealed class Recording : ILogger<OrderAnnotations>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
