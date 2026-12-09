using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Tests;

// WI-070 (T-7.2.1) agreed scenario W1: what the rep and customer read for each status. The hold note is never an input.
[Trait("Category", "Unit")]
public sealed class OrderStatusWordingTests
{
    [Theory]
    [InlineData(OrderViewContract.Pending, null, "Pending")]
    [InlineData(OrderViewContract.Accepted, null, "Accepted")]
    [InlineData(OrderViewContract.Held, null, "On hold — we'll be in touch")]
    [InlineData(OrderViewContract.Rejected, " Account on hold ", "Rejected — Account on hold")]
    [InlineData(OrderViewContract.Rejected, null, "Rejected")]
    public void Should_ReadTheAgreedWording_When_TheRepOrCustomerSeesTheStatus(string status, string? reason, string expected) =>
        Assert.Equal(expected, OrderStatusWording.ForRepAndCustomer(status, reason));

    [Fact]
    public void Should_RefuseAnUnknownStatus_When_AskedForItsWording() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => OrderStatusWording.ForRepAndCustomer("Shipped"));
}