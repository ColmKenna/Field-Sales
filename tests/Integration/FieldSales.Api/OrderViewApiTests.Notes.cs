using System.Text.Json;
using FieldSales.Api.Ordering;
using FieldSales.Ordering.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace FieldSales.Api.Tests;

/// <summary>WI-073 (T-7.4.1): the notes recorded at acceptance, as the order record returns them for H-02 (H2.7). How they are
/// recorded is covered by OrderAnnotationRulesTests and OrderAnnotationTests.</summary>
public sealed partial class OrderViewApiTests
{
    [Fact]
    public async Task Should_ReturnNotesMostConsequentialFirst_When_TheRecordIsRead()
    {
        Day day = await SeedDayAsync();
        await using (AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope())
        {
            OrderingDbContext db = scope.ServiceProvider.GetRequiredService<OrderingDbContext>();
            ReceivedOrder order = await db.Orders.AsNoTracking().SingleAsync(item => item.Id == day.Accepted);
            string body = await db.ReceivedWork.Where(work => work.Id == day.Accepted).Select(work => work.Body).SingleAsync();
            OrderAnnotations annotations = new(
                [
                    new FixedNote(new OrderNote(NewLocationAnnotator.Kind, OrderAnnotationRank.NewLocation, "New location — 2nd order")),
                    new FixedNote(new OrderNote("Large", OrderAnnotationRank.Large, "Large — 3.2× target for October"))
                ], NullLogger<OrderAnnotations>.Instance);
            db.OrderAnnotations.AddRange(await annotations.AnnotateAsync(
                new OrderAnnotationContext(order, JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder)!), ThursdayCutOff, default));
            await db.SaveChangesAsync();
        }

        Assert.Equal(["Large — 3.2× target for October", "New location — 2nd order"], (await RecordAsync(day.Accepted)).Notes);
        Assert.Empty((await RecordAsync(day.Pending)).Notes);
    }

    private sealed class FixedNote(OrderNote note) : IOrderAnnotator
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([note]);
    }
}
