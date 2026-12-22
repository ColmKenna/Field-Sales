using FieldSales.Api.TabletSync;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FieldSales.Api.Ordering;

/// <summary>Work received from tablets and the orders it starts (T-4.1.2). The ledger holds every received item once,
/// exactly as sent; a received order also enters the order lifecycle as Pending, and a received Call keeps a row with its
/// stock entries for the next Morning Snapshot (T-5.4.1).</summary>
public sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options) : DbContext(options)
{
    private const string SubjectCollation = "Latin1_General_100_BIN2";
    /// <summary>Refuses any change to or removal of a lifecycle event with error 51067 (created by its migration).</summary>
    public const string OrderLifecycleAppendOnlyTrigger = "TR_OrderLifecycleEvents_AppendOnly";
    /// <summary>Refuses any change to or removal of a release log entry with error 51068 (created by its migration).</summary>
    public const string OrderReleaseLogAppendOnlyTrigger = "TR_OrderReleaseLog_AppendOnly";
    /// <summary>Refuse any change to or removal of a despatch or its lines with error 51072 (created by their migration).</summary>
    public const string OrderDespatchesAppendOnlyTrigger = "TR_OrderDespatches_AppendOnly";
    public const string OrderDespatchLinesAppendOnlyTrigger = "TR_OrderDespatchLines_AppendOnly";
    /// <summary>Refuses any change to or removal of an order annotation with error 51073 (created by its migration).</summary>
    public const string OrderAnnotationsAppendOnlyTrigger = "TR_OrderAnnotations_AppendOnly";
    /// <summary>Refuses removing a removed-line record, or changing anything but its ToldUtc, with error 51074 (created by its
    /// migration).</summary>
    public const string OrderRemovedLinesRecordTrigger = "TR_OrderRemovedLines_Record";

    public DbSet<ReceivedWork> ReceivedWork => Set<ReceivedWork>();
    public DbSet<ReceivedOrder> Orders => Set<ReceivedOrder>();
    public DbSet<OrderProductUnit> OrderProductUnits => Set<OrderProductUnit>();
    public DbSet<OrderLifecycleEvent> OrderLifecycleEvents => Set<OrderLifecycleEvent>();
    public DbSet<OrderReleaseRequest> ReleaseRequests => Set<OrderReleaseRequest>();
    public DbSet<OrderReleaseLogEntry> ReleaseLog => Set<OrderReleaseLogEntry>();
    public DbSet<OrderDespatch> Despatches => Set<OrderDespatch>();
    public DbSet<OrderDespatchLine> DespatchLines => Set<OrderDespatchLine>();
    public DbSet<OrderAnnotation> OrderAnnotations => Set<OrderAnnotation>();
    public DbSet<OrderRemovedLine> OrderRemovedLines => Set<OrderRemovedLine>();
    public DbSet<ReceivedCall> Calls => Set<ReceivedCall>();
    public DbSet<ReceivedCallStockEntry> CallStockEntries => Set<ReceivedCallStockEntry>();
    public DbSet<ReceivedCallCompetitorNote> CallCompetitorNotes => Set<ReceivedCallCompetitorNote>();
    public DbSet<ServedSnapshot> ServedSnapshots => Set<ServedSnapshot>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var work = modelBuilder.Entity<ReceivedWork>();
        work.ToTable("ReceivedWork", table => table.HasCheckConstraint("CK_ReceivedWork_Item", """
            [Id] <> '00000000-0000-0000-0000-000000000000' AND LEN([RepSubject]) > 0
            AND LEN([ContentSha256]) = 64 AND [ResentWithChangesCount] >= 0 AND DATEPART(TZOFFSET, [ReceivedUtc]) = 0
            """.ReplaceLineEndings("\n")));
        work.HasKey(item => item.Id);
        work.Property(item => item.Id).ValueGeneratedNever();
        work.Property(item => item.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        work.Property(item => item.RepSubject).HasMaxLength(450).UseCollation(SubjectCollation);
        work.Property(item => item.ContentSha256).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        work.Property(item => item.Body);

        var orders = modelBuilder.Entity<ReceivedOrder>();
        orders.ToTable("Orders", table =>
        {
            table.HasCheckConstraint("CK_Orders_Received", """
                [LocationId] <> '00000000-0000-0000-0000-000000000000' AND [OrderedById] <> '00000000-0000-0000-0000-000000000000'
                AND LEN([CapturingRep]) > 0 AND LEN([SnapshotVersion]) > 0 AND DATEPART(TZOFFSET, [ReceivedUtc]) = 0
                """.ReplaceLineEndings("\n"));
            // T-7.1.1: an order is Accepted exactly when it has an acceptance time; both times are UTC.
            table.HasCheckConstraint("CK_Orders_Acceptance", """
                ([DueUtc] IS NULL OR DATEPART(TZOFFSET, [DueUtc]) = 0)
                AND (([Status] = 'Accepted' AND [AcceptedUtc] IS NOT NULL AND DATEPART(TZOFFSET, [AcceptedUtc]) = 0)
                    OR ([Status] <> 'Accepted' AND [AcceptedUtc] IS NULL))
                """.ReplaceLineEndings("\n"));
            // T-7.2.1: a hold is recorded whole and stays as history once the order moves on; a Held order has one. A rejection
            // is recorded whole exactly when the order is Rejected.
            table.HasCheckConstraint("CK_Orders_Decisions", """
                (([HoldNote] IS NULL AND [HeldUtc] IS NULL AND [HeldBy] IS NULL)
                    OR (LEN([HoldNote]) > 0 AND DATEPART(TZOFFSET, [HeldUtc]) = 0 AND LEN([HeldBy]) > 0))
                AND ([Status] <> 'Held' OR [HeldUtc] IS NOT NULL)
                AND (([Status] = 'Rejected' AND LEN([RejectionReason]) > 0 AND DATEPART(TZOFFSET, [RejectedUtc]) = 0 AND LEN([RejectedBy]) > 0)
                    OR ([Status] <> 'Rejected' AND [RejectionReason] IS NULL AND [RejectedUtc] IS NULL AND [RejectedBy] IS NULL))
                """.ReplaceLineEndings("\n"));
        });
        orders.HasKey(item => item.Id);
        orders.Property(item => item.Id).ValueGeneratedNever();
        // A status change applies only to the status it was read in, so two acceptance runs can't both accept an order.
        orders.Property(item => item.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false).IsConcurrencyToken();
        orders.Property(item => item.CapturingRep).HasMaxLength(450).UseCollation(SubjectCollation);
        orders.Property(item => item.SnapshotVersion).HasMaxLength(20).IsUnicode(false);
        orders.Property(item => item.HoldNote).HasMaxLength(ReceivedOrder.MaximumHoldNoteLength);
        orders.Property(item => item.HeldBy).HasMaxLength(450).UseCollation(SubjectCollation);
        orders.Property(item => item.RejectionReason).HasMaxLength(ReceivedOrder.MaximumRejectionReasonLength);
        orders.Property(item => item.RejectedBy).HasMaxLength(450).UseCollation(SubjectCollation);
        orders.HasOne<ReceivedWork>().WithOne().HasForeignKey<ReceivedOrder>(item => item.Id).OnDelete(DeleteBehavior.Restrict);
        orders.HasIndex(item => new { item.Status, item.ReceivedUtc });
        // The acceptance job reads Pending orders that are due (T-7.1.1).
        orders.HasIndex(item => new { item.Status, item.DueUtc });
        // Product retirement impact reads Pending, Held, and recently Accepted orders within its window.
        orders.HasIndex(item => new { item.Status, item.AcceptedUtc });
        // The Suggested List reads a Location's newest Accepted orders (T-5.4.1).
        orders.HasIndex(item => new { item.LocationId, item.Status, item.TakenOn, item.ReceivedUtc });
        // The order list (H-31) reads one business day's orders, counts them by status and pages them newest first; the index
        // carries every column those reads touch, so none of them reads the table.
        orders.Property(item => item.EffectiveDateUtc).HasComputedColumnSql("COALESCE([DueUtc], [ReceivedUtc])", stored: true);
        orders.HasIndex(item => new { item.EffectiveDateUtc, item.Status })
            .IncludeProperties(item => new { item.LocationId, item.CapturingRep, item.ReceivedUtc, item.DueUtc });
        // The Morning Snapshot reads a rep's own sent orders within SentOrderDays (T-7.5.1); covering it avoids table lookups.
        orders.HasIndex(item => new { item.CapturingRep, item.ReceivedUtc })
            .IncludeProperties(item => new { item.LocationId, item.Status, item.RejectionReason, item.TakenOn });
        // Last-call gap resolution checks any order at a Location taken on or after the Call's date regardless of status (T-5.1.5).
        orders.HasIndex(item => new { item.LocationId, item.TakenOn });

        // Append-only product-unit index per received order: lets ProductOrderUnits.CountAsync seek (ProductId, Unit) without
        // scanning ReceivedWork.Body with OPENJSON.
        var orderProductUnits = modelBuilder.Entity<OrderProductUnit>();
        orderProductUnits.ToTable("OrderProductUnits", table => table.HasCheckConstraint("CK_OrderProductUnits_Entry",
            "[OrderId] <> '00000000-0000-0000-0000-000000000000' AND [ProductId] <> '00000000-0000-0000-0000-000000000000' AND LEN([Unit]) > 0"));
        orderProductUnits.HasKey(item => new { item.OrderId, item.ProductId, item.Unit });
        orderProductUnits.Property(item => item.Unit).HasMaxLength(20).IsUnicode(false);
        orderProductUnits.HasOne<ReceivedOrder>().WithMany().HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);
        orderProductUnits.HasIndex(item => new { item.ProductId, item.Unit });

        // T-7.1.1: each order's lifecycle steps, append-only. The first step has no earlier status; every later one has.
        var lifecycle = modelBuilder.Entity<OrderLifecycleEvent>();
        lifecycle.ToTable("OrderLifecycleEvents", table =>
        {
            table.HasCheckConstraint("CK_OrderLifecycleEvents_Step", """
                [Sequence] >= 1 AND DATEPART(TZOFFSET, [OccurredUtc]) = 0
                AND (([Sequence] = 1 AND [FromStatus] IS NULL) OR ([Sequence] > 1 AND [FromStatus] IS NOT NULL))
                """.ReplaceLineEndings("\n"));
            // T-7.2.1: a step head office made by hand names who made it; no other step does.
            table.HasCheckConstraint("CK_OrderLifecycleEvents_Actor", """
                ([Cause] = 'HeadOffice' AND LEN([Actor]) > 0) OR ([Cause] <> 'HeadOffice' AND [Actor] IS NULL)
                """.ReplaceLineEndings("\n"));
            table.HasTrigger(OrderLifecycleAppendOnlyTrigger);
        });
        lifecycle.HasKey(item => new { item.OrderId, item.Sequence });
        lifecycle.Property(item => item.FromStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        lifecycle.Property(item => item.ToStatus).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        lifecycle.Property(item => item.Cause).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        lifecycle.Property(item => item.Actor).HasMaxLength(450).UseCollation(SubjectCollation);
        lifecycle.HasOne<ReceivedOrder>().WithMany().HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);

        // T-7.1.1: one release per accepted order, never split, waiting to be sent to the warehouse.
        var releases = modelBuilder.Entity<OrderReleaseRequest>();
        releases.ToTable("OrderReleaseRequests", table =>
        {
            table.HasCheckConstraint("CK_OrderReleaseRequests_Request", """
                [Id] <> '00000000-0000-0000-0000-000000000000' AND LEN([Body]) > 0 AND [Attempts] >= 0
                AND DATEPART(TZOFFSET, [CreatedUtc]) = 0 AND DATEPART(TZOFFSET, [NextAttemptUtc]) = 0
                """.ReplaceLineEndings("\n"));
            // A confirmed release has its time and the warehouse's reference; a refused one its time; neither otherwise.
            table.HasCheckConstraint("CK_OrderReleaseRequests_Outcome", """
                (([Status] = 'Confirmed' AND [ConfirmedUtc] IS NOT NULL AND LEN([WarehouseReference]) > 0)
                    OR ([Status] <> 'Confirmed' AND [ConfirmedUtc] IS NULL AND [WarehouseReference] IS NULL))
                AND (([Status] = 'Rejected' AND [RejectedUtc] IS NOT NULL) OR ([Status] <> 'Rejected' AND [RejectedUtc] IS NULL))
                """.ReplaceLineEndings("\n"));
        });
        releases.HasKey(item => item.Id);
        releases.Property(item => item.Id).ValueGeneratedNever();
        // A change applies only to the status it was read in, so a replay and an attempt can't both win.
        releases.Property(item => item.Status).HasConversion<string>().HasMaxLength(20).IsUnicode(false).IsConcurrencyToken();
        releases.Property(item => item.LastFailure).HasMaxLength(OrderReleaseRequest.MaximumFailureLength);
        releases.Property(item => item.WarehouseReference).HasMaxLength(OrderReleaseRequest.MaximumReferenceLength);
        releases.HasOne<ReceivedOrder>().WithOne().HasForeignKey<OrderReleaseRequest>(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);
        releases.HasIndex(item => item.OrderId).IsUnique();
        // The sender reads Pending releases whose next attempt is due.
        releases.HasIndex(item => new { item.Status, item.NextAttemptUtc });

        // T-7.1.1: every attempt and replay of a release, append-only.
        var releaseLog = modelBuilder.Entity<OrderReleaseLogEntry>();
        releaseLog.ToTable("OrderReleaseLog", table =>
        {
            table.HasCheckConstraint("CK_OrderReleaseLog_Entry", "DATEPART(TZOFFSET, [OccurredUtc]) = 0");
            table.HasTrigger(OrderReleaseLogAppendOnlyTrigger);
        });
        releaseLog.HasKey(item => item.Id);
        releaseLog.Property(item => item.Kind).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        releaseLog.Property(item => item.Detail).HasMaxLength(OrderReleaseRequest.MaximumFailureLength);
        releaseLog.Property(item => item.Actor).HasMaxLength(450).UseCollation(SubjectCollation);
        releaseLog.HasOne<OrderReleaseRequest>().WithMany().HasForeignKey(item => item.ReleaseId).OnDelete(DeleteBehavior.Restrict);
        releaseLog.HasIndex(item => new { item.ReleaseId, item.OccurredUtc });

        // T-7.3.1: what the warehouse sent against an order, append-only. Each order numbers its despatches from 1, so two
        // despatches recorded at once can't both save. Head office's entries name who made them.
        var despatches = modelBuilder.Entity<OrderDespatch>();
        despatches.ToTable("OrderDespatches", table =>
        {
            table.HasCheckConstraint("CK_OrderDespatches_Despatch", """
                [Number] >= 1 AND DATEPART(TZOFFSET, [RecordedUtc]) = 0
                AND (([Source] = 'HeadOffice' AND LEN([RecordedBy]) > 0) OR [Source] <> 'HeadOffice')
                """.ReplaceLineEndings("\n"));
            table.HasTrigger(OrderDespatchesAppendOnlyTrigger);
        });
        despatches.HasKey(despatch => new { despatch.OrderId, despatch.Number });
        despatches.Property(despatch => despatch.Source).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        despatches.Property(despatch => despatch.RecordedBy).HasMaxLength(450).UseCollation(SubjectCollation);
        despatches.HasOne<ReceivedOrder>().WithMany().HasForeignKey(despatch => despatch.OrderId).OnDelete(DeleteBehavior.Restrict);
        despatches.HasMany(despatch => despatch.Lines).WithOne()
            .HasForeignKey(line => new { line.OrderId, line.Number }).OnDelete(DeleteBehavior.Restrict);

        var despatchLines = modelBuilder.Entity<OrderDespatchLine>();
        despatchLines.ToTable("OrderDespatchLines", table =>
        {
            table.HasCheckConstraint("CK_OrderDespatchLines_Line",
                "[LineId] <> '00000000-0000-0000-0000-000000000000' AND [Quantity] > 0");
            table.HasTrigger(OrderDespatchLinesAppendOnlyTrigger);
        });
        despatchLines.HasKey(line => new { line.OrderId, line.Number, line.LineId });
        despatchLines.Property(line => line.Quantity).HasPrecision(18, 6);

        // T-7.4.1: the notes recorded on an order at acceptance, most consequential first, append-only.
        var annotations = modelBuilder.Entity<OrderAnnotation>();
        annotations.ToTable("OrderAnnotations", table =>
        {
            table.HasCheckConstraint("CK_OrderAnnotations_Note",
                "[Position] >= 1 AND LEN([Kind]) > 0 AND LEN([Text]) > 0 AND DATEPART(TZOFFSET, [RecordedUtc]) = 0");
            table.HasTrigger(OrderAnnotationsAppendOnlyTrigger);
        });
        annotations.HasKey(note => new { note.OrderId, note.Position });
        annotations.Property(note => note.Kind).HasMaxLength(OrderAnnotation.MaximumKindLength).IsUnicode(false);
        annotations.Property(note => note.Text).HasMaxLength(OrderAnnotation.MaximumTextLength);
        annotations.HasOne<ReceivedOrder>().WithMany().HasForeignKey(note => note.OrderId).OnDelete(DeleteBehavior.Restrict);

        // T-8.4.1: the captured lines removed at acceptance with their reason. A row is kept as recorded; only whether the rep has
        // told the customer (ToldUtc, WI-081) changes.
        var removedLines = modelBuilder.Entity<OrderRemovedLine>();
        removedLines.ToTable("OrderRemovedLines", table =>
        {
            table.HasCheckConstraint("CK_OrderRemovedLines_Line", """
                [LineId] <> '00000000-0000-0000-0000-000000000000' AND [ProductId] <> '00000000-0000-0000-0000-000000000000'
                AND [Reason] IN ('Retired', 'NoActiveRange') AND LEN([ReasonText]) > 0 AND DATEPART(TZOFFSET, [RemovedUtc]) = 0
                AND ([ToldUtc] IS NULL OR DATEPART(TZOFFSET, [ToldUtc]) = 0)
                """.ReplaceLineEndings("\n"));
            table.HasTrigger(OrderRemovedLinesRecordTrigger);
        });
        removedLines.HasKey(line => new { line.OrderId, line.LineId });
        removedLines.Property(line => line.Reason).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        removedLines.Property(line => line.ReasonText).HasMaxLength(OrderRemovedLine.MaximumReasonTextLength);
        removedLines.HasOne<ReceivedOrder>().WithMany().HasForeignKey(line => line.OrderId).OnDelete(DeleteBehavior.Restrict);

        var calls = modelBuilder.Entity<ReceivedCall>();
        calls.ToTable("ReceivedCalls", table => table.HasCheckConstraint("CK_ReceivedCalls_Received", """
            [LocationId] <> '00000000-0000-0000-0000-000000000000' AND LEN([CapturingRep]) > 0
            AND DATEPART(TZOFFSET, [ReceivedUtc]) = 0
            """.ReplaceLineEndings("\n")));
        calls.HasKey(item => item.Id);
        calls.Property(item => item.Id).ValueGeneratedNever();
        calls.Property(item => item.CapturingRep).HasMaxLength(450).UseCollation(SubjectCollation);
        calls.Property(item => item.Channel).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        calls.HasOne<ReceivedWork>().WithOne().HasForeignKey<ReceivedCall>(item => item.Id).OnDelete(DeleteBehavior.Restrict);
        calls.HasMany(item => item.StockEntries).WithOne().HasForeignKey(entry => entry.CallId).OnDelete(DeleteBehavior.Cascade);
        calls.HasMany(item => item.CompetitorNotes).WithOne().HasForeignKey(note => note.CallId).OnDelete(DeleteBehavior.Cascade);
        // A Location's last Stock Check is its newest In-person Call with stock entries (T-5.4.1).
        calls.HasIndex(item => new { item.LocationId, item.Channel, item.SavedAt });
        // Follow-up stock checks link back via FollowUpOf (WI-056); LatestStockChecks walks these chains outward, and filtering
        // to non-null rows keeps the index small and covering.
        calls.HasIndex(item => item.FollowUpOf)
            .HasFilter("[FollowUpOf] IS NOT NULL")
            .IncludeProperties(item => item.LocationId);

        var entries = modelBuilder.Entity<ReceivedCallStockEntry>();
        entries.ToTable("ReceivedCallStockEntries", table => table.HasCheckConstraint("CK_ReceivedCallStockEntries_Entry",
            "[ProductId] <> '00000000-0000-0000-0000-000000000000' AND LEN([Unit]) > 0 AND ([Count] IS NULL OR [Count] >= 0)"));
        entries.HasKey(entry => new { entry.CallId, entry.ProductId });
        entries.Property(entry => entry.Unit).HasMaxLength(20).IsUnicode(false);
        entries.Property(entry => entry.Count).HasPrecision(18, 6);
        // Product retirement impact finds candidate locations that ever recorded a positive count for a product.
        entries.HasIndex(entry => new { entry.ProductId, entry.Count });

        // T-5.8.1: one link type per note; a Range or Category note names exactly that, None and Products name neither.
        var notes = modelBuilder.Entity<ReceivedCallCompetitorNote>();
        notes.ToTable("ReceivedCallCompetitorNotes", table => table.HasCheckConstraint("CK_ReceivedCallCompetitorNotes_Link", """
            LEN([Text]) > 0 AND (
                ([LinkTo] = 'Range' AND [RangeId] IS NOT NULL AND [CategoryId] IS NULL)
                OR ([LinkTo] = 'Category' AND [CategoryId] IS NOT NULL AND [RangeId] IS NULL)
                OR ([LinkTo] IN ('None', 'Products') AND [RangeId] IS NULL AND [CategoryId] IS NULL))
            """.ReplaceLineEndings("\n")));
        notes.HasKey(note => new { note.CallId, note.Id });
        notes.Property(note => note.Text).HasMaxLength(FieldSales.Calls.Contracts.CallCompetitorNote.MaximumTextLength);
        notes.Property(note => note.LinkTo).HasConversion<string>().HasMaxLength(20).IsUnicode(false);
        notes.HasMany(note => note.Products).WithOne().HasForeignKey(product => new { product.CallId, product.NoteId })
            .OnDelete(DeleteBehavior.Cascade);

        var linked = modelBuilder.Entity<ReceivedCallCompetitorNoteProduct>();
        linked.ToTable("ReceivedCallCompetitorNoteProducts", table => table.HasCheckConstraint(
            "CK_ReceivedCallCompetitorNoteProducts_Product", "[ProductId] <> '00000000-0000-0000-0000-000000000000'"));
        linked.HasKey(product => new { product.CallId, product.NoteId, product.ProductId });

        // Upload snapshot check: each snapshot served to a rep, so the work they capture with it is judged against what it
        // held.
        var served = modelBuilder.Entity<ServedSnapshot>();
        served.ToTable("ServedSnapshots", table => table.HasCheckConstraint("CK_ServedSnapshots_Snapshot",
            "LEN([RepSubject]) > 0 AND DATEPART(TZOFFSET, [BuiltUtc]) = 0 AND DATALENGTH([Facts]) > 0"));
        served.HasKey(item => new { item.RepSubject, item.BuiltUtc });
        served.Property(item => item.RepSubject).HasMaxLength(450).UseCollation(SubjectCollation);
    }
}

public sealed class OrderingDbContextFactory : IDesignTimeDbContextFactory<OrderingDbContext>
{
    public OrderingDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<OrderingDbContext>()
        .UseSqlServer("Server=(localdb)\\mssqllocaldb;Database=OrderingDb_DesignTime;Trusted_Connection=True")
        .Options);
}
