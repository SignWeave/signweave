using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #234: enums of every underlying type, <c>byte</c> to <c>ulong</c>. The first tests pin what
/// System.Text.Json writes and what model binding reads for the largest members; the others
/// hold the generated .NET client to it for <see cref="InlineBackends.WideEnums"/>.
/// </summary>
public sealed class WideEnumRoundTripTests
{
    private const string MaxJson =
        """{"tiny":255,"signed":127,"small":32767,"word":65535,"plain":2147483647,"wide":4294967295,"big":9223372036854775807,"huge":18446744073709551615,"exact":9007199254740991,"fallback":18446744073709551615}""";

    private const string MinJson =
        """{"tiny":0,"signed":-128,"small":-32768,"word":0,"plain":-2147483648,"wide":0,"big":-9223372036854775808,"huge":9223372036854775808,"exact":-9007199254740991,"fallback":0}""";

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.WideEnums));

    [Fact]
    public async Task The_Serializer_Writes_Every_Member_As_A_Json_Number_With_All_Its_Digits()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        Assert.Equal("200 " + MaxJson, await backend.GetAsync("/api/sizes/max"));
        Assert.Equal("200 " + MinJson, await backend.GetAsync("/api/sizes/min"));
        // And reads them back; a key that is left out has the constructor's default.
        Assert.Equal("200 " + MaxJson, await backend.SendAsync("POST", "/api/sizes", MaxJson.Replace(""","fallback":18446744073709551615""", "", StringComparison.Ordinal)));
    }

    [Theory]
    // A power of two is written with all its digits like any other number …
    [InlineData("""{"bits":1152921504606846977,"power":1152921504606846976,"asNumber":9223372036854775807}""", """200 {"bits":1152921504606846977,"power":1152921504606846976,"asNumber":9223372036854775807}""")]
    // … and what JavaScript writes for it (17 significant digits) is another number: a value without a member.
    [InlineData("""{"bits":0,"power":1152921504606847000,"asNumber":1}""", """200 {"bits":0,"power":1152921504606847000,"asNumber":1}""")]
    public async Task The_Serializer_Reads_The_Digits_It_Is_Sent(string sent, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        Assert.Equal(answer, await backend.SendAsync("POST", "/api/sizes/more", sent));
    }

    [Theory]
    [InlineData("/api/sizes/huge/18446744073709551615", "200 [\"ByHuge Max\"]")]
    [InlineData("/api/sizes/huge/Max", "200 [\"ByHuge Max\"]")]
    [InlineData("/api/sizes/big?big=-9223372036854775808", "200 [\"ByBig Min\"]")]
    [InlineData("/api/sizes/big?big=Odd", "200 [\"ByBig Odd\"]")]
    // Behind a constraint only the number passes.
    [InlineData("/api/sizes/named/9223372036854775807", "200 [\"ByNamed Top\"]")]
    [InlineData("/api/sizes/named/Top", "404")]
    public async Task Model_Binding_Reads_Such_A_Member_By_Its_Number_And_By_Its_Name(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        Assert.Equal(expected, await backend.GetAsync(url));
    }

    [Theory]
    [InlineData("Tiny", typeof(byte))]
    [InlineData("Signed", typeof(sbyte))]
    [InlineData("Small", typeof(short))]
    [InlineData("Word", typeof(ushort))]
    [InlineData("Plain", typeof(int))]
    [InlineData("Wide", typeof(uint))]
    [InlineData("Big", typeof(long))]
    [InlineData("Huge", typeof(ulong))]
    [InlineData("Exact", typeof(long))]
    public void The_Generated_Enum_Keeps_Its_Underlying_Type(string name, Type underlying)
        => Assert.Equal(underlying, Enum.GetUnderlyingType(Client.Value.Type(name)));

    [Fact]
    public void Only_An_Enum_That_Is_No_Int_Names_Its_Underlying_Type()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

        Assert.Contains("public enum Plain\n", contracts, StringComparison.Ordinal);
        Assert.Contains("public enum Huge : ulong\n", contracts, StringComparison.Ordinal);
        Assert.Contains("    Max = 18446744073709551615,", contracts, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Client_Reads_And_Writes_The_Largest_And_Smallest_Members()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        var max = await client.ValueAsync(backend, "SizesClient", "MaxAsync");
        var min = await client.ValueAsync(backend, "SizesClient", "MinAsync");

        Assert.Equal(
            "Sizes { Tiny = Max, Signed = Max, Small = Max, Word = Max, Plain = Max, Wide = Max, Big = Max, Huge = Max, Exact = Highest, Fallback = Max }",
            max!.ToString());
        Assert.Equal(
            "Sizes { Tiny = None, Signed = Min, Small = Min, Word = None, Plain = Min, Wide = None, Big = Min, Huge = Middle, Exact = Lowest, Fallback = None }",
            min!.ToString());
        Assert.Equal(max, await client.ValueAsync(backend, "SizesClient", "EchoAsync", max));
        Assert.Equal(min, await client.ValueAsync(backend, "SizesClient", "EchoAsync", min));
    }

    [Fact]
    public async Task A_Member_Above_Long_MaxValue_Is_A_Default_And_A_Url_Value()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        // The record's last parameter has the server's default, a member above long.MaxValue.
        var fallback = client.Type("Sizes").GetConstructors().Single().GetParameters()[^1];
        Assert.True(fallback.HasDefaultValue);
        Assert.Equal(ulong.MaxValue, Convert.ToUInt64(fallback.DefaultValue, System.Globalization.CultureInfo.InvariantCulture));

        Assert.Equal(
            "GET /api/sizes/huge/Max → ByHuge Max",
            await client.CallAsync(backend, "SizesClient", "ByHugeAsync", Enum.Parse(client.Type("Huge"), "Max")));
        Assert.Equal(
            "GET /api/sizes/big?big=Min → ByBig Min",
            await client.CallAsync(backend, "SizesClient", "ByBigAsync", Enum.Parse(client.Type("Big"), "Min")));
        Assert.Equal(
            "GET /api/sizes/named/9223372036854775807 → ByNamed Top",
            await client.CallAsync(backend, "SizesClient", "ByNamedAsync", Enum.Parse(client.Type("Named"), "Top")));
    }

    [Fact]
    public void The_Warning_For_TypeScript_Names_The_Enums_With_A_Member_JavaScript_Has_No_Number_For()
    {
        var subjects = Client.Value.Diagnostics.Where(d => d.Descriptor.Code == "SW4006").Select(d => d.Subject).Order(StringComparer.Ordinal);

        Assert.Equal(["Backend.Big", "Backend.Bits", "Backend.Huge", "Backend.More.AsNumber", "Backend.Power"], subjects);
    }
}
