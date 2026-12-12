using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Ordering")]
public sealed class ProductRetirementImpactTests(SqlServerFixture sql)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private readonly Guid _product = Guid.NewGuid();

    [Fact]
    public async Task Should_CountEachLocationAndOrderOnce_When_PreviewingRetirement()
    {
        await using var db = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        for (int i = 0; i < 87; i++)
            Check(db, Guid.NewGuid(), Now, 1);
        for (int i = 1; i <= 13; i++)
            Order(db, _product).Accept(Now.AddDays(-i));
        Order(db, _product).Accept(Now.AddDays(-30));
        Order(db, _product).Accept(Now.AddDays(-30).AddSeconds(-1));
        Order(db, _product);
        Order(db, _product).Hold("Review", "office", Now);
        Order(db, _product).Reject("Duplicate", "office", Now);
        Order(db, Guid.NewGuid());
        Order(db, Guid.NewGuid()).Accept(Now);
        await db.SaveChangesAsync();

        Assert.Equal(new ProductRetirementImpact(87, 14, 2, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));
        Assert.Equal(new ProductRetirementImpact(87, 7, 2, 7),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 7, CancellationToken.None));
    }

    [Fact]
    public async Task Should_CountOnlyPositiveReadingsInTheLatestCheck_When_StockChanges()
    {
        await using var db = await OrderingTestSupport.MigratedAsync(sql, nameof(ProductRetirementImpactTests));
        Guid soldOut = Guid.NewGuid(), uncheckedShop = Guid.NewGuid(), corrected = Guid.NewGuid();
        Check(db, soldOut, Now.AddDays(-1), 5);
        Check(db, soldOut, Now, 0);
        Check(db, uncheckedShop, Now.AddDays(-1), 2);
        Check(db, uncheckedShop, Now, null);
        Guid original = Check(db, corrected, Now.AddHours(-2), 3);
        Guid followUp = Check(db, corrected, Now.AddHours(-1), 0, original);
        await db.SaveChangesAsync();

        Assert.Equal(new ProductRetirementImpact(0, 0, 0, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));

        Check(db, corrected, Now, 1, followUp);
        await db.SaveChangesAsync();
        Assert.Equal(new ProductRetirementImpact(1, 0, 0, 30),
            await ProductRetirementImpact.ReadAsync(db, _product, Now, 30, CancellationToken.None));
    }

    private Guid Check(OrderingDbContext db, Guid shop, DateTimeOffset saved, decimal? count, Guid? parent = null)
    {
        TabletCall call = new(CallContract.Schema, CallContract.CurrentVersion, Guid.NewGuid(), shop, "colm",
            DateOnly.FromDateTime(saved.UtcDateTime), saved, CallChannel.InPerson, new("1.2", saved),
            StockEntries: [new(_product, "SPF30", "SPF30 Sun Lotion 200ml", "Each", count)], FollowUpOf: parent);
        db.ReceivedWork.Add(ReceivedWork.Create(call.Id, ReceivedWorkKind.Call, "colm", Now, new string('a', 64),
            JsonSerializer.Serialize(call, CallJsonContext.Default.TabletCall)));
        db.Calls.Add(ReceivedCall.From(call, Now));
        return call.Id;
    }

    private static ReceivedOrder Order(OrderingDbContext db, Guid product)
    {
        TabletOrder order = OrderingTestSupport.Order(Guid.NewGuid(), (1m, "Each"), (2m, "Each"));
        order = order with { Lines = [.. order.Lines.Select(line => line with { ProductId = product })] };
        DateTimeOffset received = Now.AddDays(-32);
        db.ReceivedWork.Add(ReceivedWork.Create(order.Id, ReceivedWorkKind.Order, "colm", received, new string('b', 64),
            JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)));
        ReceivedOrder row = ReceivedOrder.Pending(order, received, Now.AddDays(-31));
        db.Orders.Add(row);
        return row;
    }
}
