using System.Text.Json;
using System.Text.Json.Serialization;
using SampleBackend.Orders;
using Xunit;

namespace SampleBackend.Tests.Common;

public sealed class PaymentMethodSerializationTests
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    [Fact]
    public void Card_Roundtrips_Through_Discriminator()
    {
        PaymentMethod input = new CardPayment("VISA", "4242");

        var json = JsonSerializer.Serialize(input, Options);
        Assert.Contains("\"type\":\"card\"", json);
        Assert.Contains("\"brand\":\"VISA\"", json);
        Assert.Contains("\"last4\":\"4242\"", json);

        var roundtrip = JsonSerializer.Deserialize<PaymentMethod>(json, Options);
        var card = Assert.IsType<CardPayment>(roundtrip);
        Assert.Equal("VISA", card.Brand);
        Assert.Equal("4242", card.Last4);
    }

    [Fact]
    public void Cash_Roundtrips_With_Empty_Body()
    {
        PaymentMethod input = new CashPayment();

        var json = JsonSerializer.Serialize(input, Options);
        Assert.Contains("\"type\":\"cash\"", json);

        var roundtrip = JsonSerializer.Deserialize<PaymentMethod>(json, Options);
        Assert.IsType<CashPayment>(roundtrip);
    }

    [Fact]
    public void Wallet_Roundtrips_With_Provider()
    {
        PaymentMethod input = new WalletPayment("ApplePay");

        var json = JsonSerializer.Serialize(input, Options);
        Assert.Contains("\"type\":\"wallet\"", json);
        Assert.Contains("\"provider\":\"ApplePay\"", json);

        var roundtrip = JsonSerializer.Deserialize<PaymentMethod>(json, Options);
        var wallet = Assert.IsType<WalletPayment>(roundtrip);
        Assert.Equal("ApplePay", wallet.Provider);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var o = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return o;
    }
}
