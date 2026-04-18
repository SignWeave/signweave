using SampleBackend.Orders;
using Xunit;

namespace SampleBackend.Tests.Orders;

public sealed class OrderTransitionsTests
{
    [Theory]
    [InlineData(OrderStatus.Placed, OrderStatus.Accepted)]
    [InlineData(OrderStatus.Accepted, OrderStatus.Preparing)]
    [InlineData(OrderStatus.Preparing, OrderStatus.OutForDelivery)]
    [InlineData(OrderStatus.OutForDelivery, OrderStatus.Delivered)]
    public void Next_Returns_Expected_Successor(OrderStatus current, OrderStatus expected)
    {
        Assert.Equal(expected, OrderTransitions.Next(current));
    }

    [Theory]
    [InlineData(OrderStatus.Delivered)]
    [InlineData(OrderStatus.Cancelled)]
    public void Next_Returns_Null_For_Terminal_States(OrderStatus current)
    {
        Assert.Null(OrderTransitions.Next(current));
    }

    [Theory]
    [InlineData(OrderStatus.Placed, true)]
    [InlineData(OrderStatus.Accepted, true)]
    [InlineData(OrderStatus.Preparing, true)]
    [InlineData(OrderStatus.OutForDelivery, false)]
    [InlineData(OrderStatus.Delivered, false)]
    [InlineData(OrderStatus.Cancelled, false)]
    public void CanCancel_Reflects_Lifecycle_Stage(OrderStatus current, bool expected)
    {
        Assert.Equal(expected, OrderTransitions.CanCancel(current));
    }
}
