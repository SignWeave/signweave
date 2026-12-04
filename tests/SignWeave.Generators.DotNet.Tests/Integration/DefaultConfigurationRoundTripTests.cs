using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// The tests of form uploads, query objects, URL values and enum route constraints generate
/// their clients with <c>responses.invalidModelState: none</c>, because they are about what a
/// client sends. These round trips run the same features with the default configuration, where
/// an operation whose request is validated has the 400 arm (ADR 0035), against a hosted
/// <see cref="InlineBackends.DefaultShapes"/>.
/// </summary>
public sealed class DefaultConfigurationRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.DefaultShapes, validationArm: true));

    [Fact]
    public void The_Validated_Operations_Have_The_400_Arm_And_The_Others_Only_Their_Value()
    {
        var client = Client.Value;

        Assert.Contains("record BadRequest(", client.Result("MixedUploadResult"));
        Assert.Contains("record BadRequest(", client.Result("MixedSearchResult"));
        Assert.DoesNotContain("record BadRequest(", client.Result("MixedValuesResult"));
        Assert.DoesNotContain("record BadRequest(", client.Result("MixedByColourResult"));
        Assert.Equal("string[]", client.Success("MixedValuesResult"));
        Assert.Equal("string[]", client.Success("MixedByColourResult"));
    }

    [Fact]
    public async Task A_Form_Upload_Arrives_And_Is_Answered_In_The_Ok_Arm()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.DefaultShapes);
        var client = Client.Value;
        using var content = new MemoryStream("hello"u8.ToArray());
        var form = client.Create("MixedUploadForm", client.Create("FileUpload", content, "a.txt", null), "T");

        Assert.Equal("POST /d/upload {file=@a.txt&title=T} → MixedUploadResult.Ok Upload a.txt 5 T", await client.CallAsync(backend, "MixedClient", "UploadAsync", form));
    }

    [Fact]
    public async Task A_Query_Object_Arrives_And_Is_Answered_In_The_Ok_Arm()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.DefaultShapes);
        var client = Client.Value;

        Assert.Equal(
            "GET /d/search?Page=2&Text=x → MixedSearchResult.Ok Search 2 x",
            await client.CallAsync(backend, "MixedClient", "SearchAsync", client.Create("Paging", 2, "x")));
    }

    [Fact]
    public async Task Url_Values_Arrive_And_The_Method_Returns_Its_Value()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.DefaultShapes);
        var key = Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff");

        Assert.Equal(
            "GET /d/values/5/2024-01-02?key=6f9619ff-8b86-d011-b42d-00c04fc964ff&flag=True → Values 5 2024-01-02 6f9619ff-8b86-d011-b42d-00c04fc964ff True",
            await Client.Value.CallAsync(backend, "MixedClient", "ValuesAsync", 5, new DateOnly(2024, 1, 2), key, true));
    }

    [Fact]
    public async Task An_Enum_Behind_A_Route_Constraint_Arrives_And_The_Method_Returns_Its_Value()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.DefaultShapes);
        var client = Client.Value;

        Assert.Equal(
            "GET /d/colour/Green → ByColour Green",
            await client.CallAsync(backend, "MixedClient", "ByColourAsync", client.Value("Colour", "Green")));
    }
}
