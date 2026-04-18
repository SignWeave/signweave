using System.Text.Json;
using System.Text.Json.Serialization;
using SampleBackend.Orders;
using Xunit;

namespace SampleBackend.Tests.Common;

public sealed class EnumWireFormatTests
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    [Theory]
    [InlineData(OrderStatus.Placed, "placed")]
    [InlineData(OrderStatus.Accepted, "accepted")]
    [InlineData(OrderStatus.Preparing, "preparing")]
    [InlineData(OrderStatus.OutForDelivery, "outForDelivery")]
    [InlineData(OrderStatus.Delivered, "delivered")]
    [InlineData(OrderStatus.Cancelled, "cancelled")]
    public void OrderStatus_Serialises_As_CamelCase(OrderStatus value, string expected)
    {
        var json = JsonSerializer.Serialize(value, Options);
        Assert.Equal($"\"{expected}\"", json);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}
