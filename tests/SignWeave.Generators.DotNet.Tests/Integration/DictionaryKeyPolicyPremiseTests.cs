using System.Text.Json;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #164, the premise of why <c>DictionaryKeyPolicy</c> is not modelled: it changes the keys of a
/// dictionary the serializer writes, which are data, and nothing a client's types name. Asked of
/// the real System.Text.Json.
/// </summary>
public sealed class DictionaryKeyPolicyPremiseTests
{
    private sealed record Labels(Dictionary<string, int> Counts, string OrderId);

    [Fact]
    public void The_Web_Defaults_Have_No_Dictionary_Key_Policy()
    {
        var web = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        Assert.Null(web.DictionaryKeyPolicy);
        Assert.Equal("""{"counts":{"FirstKey":1},"orderId":"a"}""", JsonSerializer.Serialize(new Labels(new() { ["FirstKey"] = 1 }, "a"), web));
    }

    [Fact]
    public void A_Dictionary_Key_Policy_Changes_The_Keys_That_Are_Written_And_No_Property_Name()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseUpper };

        Assert.Equal("""{"counts":{"FIRST_KEY":1},"orderId":"a"}""", JsonSerializer.Serialize(new Labels(new() { ["FirstKey"] = 1 }, "a"), options));
    }

    [Fact]
    public void A_Dictionary_Key_Policy_Is_Not_Applied_To_The_Keys_That_Are_Read()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseUpper };

        var read = JsonSerializer.Deserialize<Labels>("""{"counts":{"FirstKey":1,"second_key":2},"orderId":"a"}""", options)!;

        Assert.Equal(["FirstKey", "second_key"], read.Counts.Keys);
    }
}
