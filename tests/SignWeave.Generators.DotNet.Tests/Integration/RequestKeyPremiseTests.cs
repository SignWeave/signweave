using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #200, the premise of ADR 0033's rule for request keys: a member the server leaves out when it
/// writes (a <c>null</c> under <c>WhenWritingNull</c>, a default under <c>WhenWritingDefault</c>)
/// may also be left out of a request, and is then read as that same value. No generated client
/// is involved: JSON is posted by hand to a real <c>[ApiController]</c>
/// (<c>ShapeEcho.ShapesController</c>), which answers what it read. The ignore condition is about
/// writing only, so the answers are the same under each.
/// </summary>
public sealed class RequestKeyPremiseTests
{
    [Theory]
    // A nullable member, as a property and as a parameter of a positional record: read as null.
    [InlineData("tally", "{}", """{"count":0,"flag":false,"limit":null,"token":"00000000-0000-0000-0000-000000000000","note":null,"size":20}""")]
    [InlineData("memo", """{"name":"n"}""", """{"name":"n","text":null}""")]
    // A value type: read as its default. With an initializer: as the initializer's value, not the
    // default the server leaves out.
    [InlineData("tally", """{"size":0}""", """{"count":0,"flag":false,"limit":null,"token":"00000000-0000-0000-0000-000000000000","note":null,"size":0}""")]
    // Nullable reference types switched off: read as null, and not validated.
    [InlineData("legacy", "{}", """{"name":null,"next":null,"number":0}""")]
    // A member whose type is a type parameter: read as the default of the type argument.
    [InlineData("number", """{"payload":1}""", """{"payload":1,"extra":0}""")]
    [InlineData("wrapped", """{"payload":{"name":"n","text":null}}""", """{"payload":{"name":"n","text":null},"extra":null}""")]
    [InlineData("text", """{"payload":"p"}""", """{"payload":"p","extra":null}""")]
    // A member with its own condition.
    [InlineData("conditional", "{}", """{"whenNull":null,"whenDefault":0,"never":null,"notRead":"initial","plain":null}""")]
    public async Task A_Request_Without_The_Key_Is_Accepted_And_Read_As_Null_Or_The_Default(string route, string request, string read)
    {
        foreach (var condition in new[] { JsonIgnoreCondition.Never, JsonIgnoreCondition.WhenWritingNull, JsonIgnoreCondition.WhenWritingDefault })
        {
            var (status, body) = await Post(condition, route, request);
            Assert.True(status == HttpStatusCode.OK, $"{route} {request} under {condition}: {(int)status} {body}");
            AssertReadAs(JsonNode.Parse(read)!.AsObject(), JsonNode.Parse(body)!.AsObject(), $"{route} under {condition}");
        }
    }

    [Theory]
    // The required modifier and [JsonRequired]: the serializer refuses the payload.
    [InlineData("strict", """{"code":null,"mark":"m"}""")]
    [InlineData("strict", """{"key":null,"mark":"m"}""")]
    // [Required]: read as null, and refused by validation.
    [InlineData("strict", """{"key":null,"code":null}""")]
    // A reference type that is not nullable, with nullable reference types on: refused by validation.
    [InlineData("memo", """{"text":"t"}""")]
    public async Task A_Request_Without_A_Key_The_Backend_Requires_Is_Refused(string route, string request)
    {
        foreach (var condition in new[] { JsonIgnoreCondition.Never, JsonIgnoreCondition.WhenWritingNull, JsonIgnoreCondition.WhenWritingDefault })
        {
            var (status, _) = await Post(condition, route, request);
            Assert.Equal(HttpStatusCode.BadRequest, status);
        }
    }

    [Fact]
    public async Task A_Required_Key_Needs_To_Be_There_And_May_Be_Null()
    {
        var (status, body) = await Post(JsonIgnoreCondition.Never, "strict", """{"key":null,"code":null,"mark":"m"}""");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("""{"key":null,"code":null,"mark":"m","free":null}""", body);
    }

    /// <summary>
    /// The answer is written with the backend's ignore condition, so a member it read as null or
    /// as a default may be missing there: a key of <paramref name="read"/> is either in
    /// <paramref name="answer"/> with the same value, or left out and null or a default.
    /// </summary>
    private static void AssertReadAs(JsonObject read, JsonObject answer, string what)
    {
        Assert.All(answer, pair => Assert.True(read.ContainsKey(pair.Key), $"{what}: unexpected key {pair.Key}"));
        foreach (var (key, expected) in read)
        {
            if (!answer.TryGetPropertyValue(key, out var actual))
            {
                Assert.True(
                    expected is null || expected.ToJsonString() is "0" or "false" or "\"00000000-0000-0000-0000-000000000000\"",
                    $"{what}: {key} is missing although it was read as {expected?.ToJsonString()}");
            }
            else if (expected is JsonObject nested && actual is JsonObject actualNested)
            {
                AssertReadAs(nested, actualNested, what + "." + key);
            }
            else
            {
                Assert.Equal(expected?.ToJsonString() ?? "null", actual?.ToJsonString() ?? "null");
            }
        }
    }

    private static async Task<(HttpStatusCode Status, string Body)> Post(JsonIgnoreCondition condition, string route, string json)
    {
        await using var host = await ShapeEchoHost.StartAsync(condition);
        var response = await host.Client.PostAsync("/shapes/" + route, new StringContent(json, Encoding.UTF8, "application/json"));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
