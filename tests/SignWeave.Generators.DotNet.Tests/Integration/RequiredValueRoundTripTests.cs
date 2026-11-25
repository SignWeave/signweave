using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #242: a parameter or member the server requires is required in the generated .NET client,
/// whatever its C# default. The backend is <see cref="InlineBackends.Required"/>; what the
/// framework refuses is pinned by <see cref="RequiredValueBindingTests"/>.
/// </summary>
public sealed class RequiredValueRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Required));

    [Theory]
    [InlineData("BindAsync", "page")]
    [InlineData("BindTextAsync", "q")]
    [InlineData("ReqIntAsync", "page")]
    [InlineData("ReqNullableAsync", "page")]
    [InlineData("ReqTextAsync", "q")]
    [InlineData("ReqTextNullableAsync", "q")]
    [InlineData("HeaderAsync", "n")]
    [InlineData("RouteAsync", "page")]
    // Neither attribute: the default makes it optional, also under another validation attribute.
    [InlineData("TextAsync", "[q]")]
    [InlineData("IntAsync", "[page]")]
    [InlineData("RangedAsync", "[page]")]
    public void A_Parameter_The_Server_Requires_Has_No_Default_In_The_Client(string method, string parameter)
        => Assert.Equal([parameter], Client.Value.Parameters("NeedClient", method));

    [Fact]
    public void A_Plain_Controllers_Parameter_Is_Required_Alike()
    {
        // The action runs with an invalid model state there; the attribute says the same.
        Assert.Equal(["page"], Client.Value.Parameters("PlainNeedClient", "BindAsync"));
        Assert.Equal(["page"], Client.Value.Parameters("PlainNeedClient", "ReqNullableAsync"));
    }

    /// <summary>The parameters of the record's constructor: <c>Name</c>, <c>Name?</c> for a nullable value, in brackets with a default.</summary>
    private static string Members(string type)
        => string.Join(" ", Client.Value.Type(type).GetConstructors().Single().GetParameters().Select(p =>
        {
            var name = p.Name + (Nullable.GetUnderlyingType(p.ParameterType) is null ? "" : "?");
            return p.HasDefaultValue ? $"[{name}]" : name;
        }));

    [Theory]
    // A [BindRequired] member has no default, whatever its initializer, also at the end of the
    // record. A member that is explicitly required is no nullable value: null is not sent.
    [InlineData("Filter", "Tag Size Limit Depth Text Note Plain Page")]
    // The binder asks a record's constructor parameter, not its property.
    [InlineData("Rec", "A [B] [C] [D?]")]
    // [BindRequired] on the class is on its properties; a member that is never bound is no
    // member of a type that is only ever bound.
    [InlineData("Whole", "A")]
    [InlineData("Never", "B")]
    [InlineData("RecNever", "[B]")]
    // Not on the parameters of a record's constructor, which stand before the property.
    [InlineData("RecCls", "A B Extra")]
    // On every member of the type that is bound: the inherited ones, and from a base class down.
    [InlineData("BaseB", "A")]
    [InlineData("DerivedB", "A B")]
    [InlineData("DerivedQ", "A B")]
    // A nested object is left out as a whole.
    [InlineData("Outer", "[Inner] [N]")]
    // [BindRequired] means nothing in a JSON body, and [Required] there keeps the type.
    [InlineData("Body", "A B?")]
    public void A_Member_The_Server_Requires_Has_No_Default_In_The_Record(string type, string expected)
        => Assert.Equal(expected, Members(type));

    [Fact]
    public void A_Form_Member_The_Server_Requires_Has_No_Default_And_Is_Not_Nullable()
        => Assert.Equal("Count Title [Copies?]", Members("NeedFormForm"));

    [Theory]
    [InlineData("ReqNullableAsync", typeof(int))]
    [InlineData("HeaderAsync", typeof(int))]
    [InlineData("IntAsync", typeof(int?))]
    public void A_Parameter_That_Is_Explicitly_Required_Is_No_Nullable_Value(string method, Type type)
        => Assert.Equal(type, Client.Value.Type("NeedClient").GetMethod(method)!.GetParameters()[0].ParameterType);

    [Fact]
    public async Task The_Client_Sends_What_The_Server_Asks_For()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);
        var client = Client.Value;

        Assert.Equal("GET /api/r/bind?page=2 → Bind 2", await client.CallAsync(backend, "NeedClient", "BindAsync", 2));
        Assert.Equal("GET /api/r/req-int?page=2 → ReqInt 2", await client.CallAsync(backend, "NeedClient", "ReqIntAsync", 2));
        Assert.Equal("GET /api/r/req-nullable?page=2 → ReqNullable 2", await client.CallAsync(backend, "NeedClient", "ReqNullableAsync", 2));
        Assert.Equal("GET /api/r/req-text?q=a → ReqText a", await client.CallAsync(backend, "NeedClient", "ReqTextAsync", "a"));
        Assert.Equal("GET /api/r/header [n: 2] → Header 2", await client.CallAsync(backend, "NeedClient", "HeaderAsync", 2));
        Assert.Equal("GET /api/r/route/3 → Route 3", await client.CallAsync(backend, "NeedClient", "RouteAsync", 3));
        Assert.Equal("GET /api/r/int → Int 1", await client.CallAsync(backend, "NeedClient", "IntAsync", [null]));
        Assert.Equal(
            "GET /api/r/filter?Tag=t&Size=6&Limit=7&Depth=8&Text=y&Note=n&Plain=p&Page=5 → Filtered 5 t 6 7 8 y n p",
            await client.CallAsync(backend, "NeedClient", "FilteredAsync", client.Create("Filter", "t", 6, 7, 8, "y", "n", "p", 5)));
        Assert.Equal(
            "GET /api/r/rec?A=5&B=6&C=7 → Recorded 5 6 7 4",
            await client.CallAsync(backend, "NeedClient", "RecordedAsync", client.Create("Rec", 5, 6, 7, null)));
        Assert.Equal(
            "GET /api/r/whole?A=5 → Wholly 5 2",
            await client.CallAsync(backend, "NeedClient", "WhollyAsync", client.Create("Whole", 5)));
        Assert.Equal(
            "GET /api/r/derived-q?A=5&B=6 → DerivedRequired 5 6",
            await client.CallAsync(backend, "NeedClient", "DerivedRequiredAsync", client.Create("DerivedQ", 5, 6)));
        Assert.Equal(
            "GET /api/r/never?B=6 → NeverBound 1 6",
            await client.CallAsync(backend, "NeedClient", "NeverBoundAsync", client.Create("Never", 6)));
        Assert.Equal(
            "POST /api/r/form {count=2&title=t} → Form 2 t 1",
            await client.CallAsync(backend, "NeedClient", "FormAsync", client.Create("NeedFormForm", 2, "t", null)));
    }
}
