using SignWeave.Tests.Backends;
using Xunit;
using NoContent = SignWeave.Generators.DotNet.Tests.Integration.NullResponsePremiseTests.NoContent;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #246 for the .NET client, against the hosted <see cref="InlineBackends.NullResponses"/>,
/// whose answers <see cref="NullResponsePremiseTests"/> pins: where the action's return type
/// may be null, a 204, an empty 200 and the JSON <c>null</c> are all <c>null</c>; where it may
/// not, a response without the declared body is an error that says what arrived.
/// </summary>
public sealed class NullResponseRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.NullResponses));

    private static async Task<object?> CallAsync(InlineBackend backend, string? accept, string client, string method, params object?[] arguments)
    {
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        if (accept is not null)
            http.DefaultRequestHeaders.Add("Accept", accept);
        return await Client.Value.ResultAsync(http, client, method, arguments);
    }

    [Fact]
    public void The_Methods_Say_Which_Results_May_Be_Null()
    {
        var source = Client.Value.RestClients;

        Assert.Equal("Item?", Client.Value.Success("MaybePlainResult"));
        Assert.Equal("Item?", Client.Value.Success("MaybeAwaitedWrappedResult"));
        Assert.Equal("Item?", Client.Value.Success("MaybeTypedResult"));
        Assert.Equal("int?", Client.Value.Success("MaybeNumberResult"));
        Assert.Equal("string?", Client.Value.Success("MaybeTextResult"));
        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Item? Value) : MaybeUnionResult(200);", source);
        Assert.Equal("Item?", Client.Value.Success("ObliviousItemResult"));
        // Not nullable.
        Assert.Equal("Item", Client.Value.Success("MaybeNeverResult"));
        Assert.Equal("Item", Client.Value.Success("MaybeAnnotatedResult"));
        Assert.Equal("string", Client.Value.Success("MaybeNeverTextResult"));
        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Item Value) : MaybeNeverUnionResult(200);", source);
        Assert.Equal("int", Client.Value.Success("ObliviousNumberResult"));
    }

    public static TheoryData<NoContent, string?> Settings()
    {
        var data = new TheoryData<NoContent, string?>();
        foreach (var formatter in Enum.GetValues<NoContent>())
        {
            data.Add(formatter, null);
            data.Add(formatter, "application/json");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task Null_Arrives_As_Null_Where_The_Return_Type_May_Be_Null(NoContent formatter, string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, NullResponsePremiseTests.Configure(formatter));

        foreach (var method in new[] { "PlainAsync", "AwaitedAsync", "ValueTaskedAsync", "WrappedAsync", "AwaitedWrappedAsync", "TypedAsync", "NumberAsync", "TypedNumberAsync", "TypedTextAsync", "ListAsync" })
            Assert.True(await CallAsync(backend, accept, "MaybeClient", method, 0) is null, method);
        Assert.Null(await CallAsync(backend, accept, "ObliviousClient", "ItemAsync", 0));
        Assert.Equal("Ok { Value =  }", (await CallAsync(backend, accept, "MaybeClient", "UnionAsync", 0))!.ToString());

        // A null string is null, except where the server writes it like the empty string:
        // as text, without the no-content formatter.
        var nullText = formatter != NoContent.Default && accept is null ? "" : null;
        Assert.Equal(nullText, await CallAsync(backend, accept, "MaybeClient", "TextAsync", 0));
        Assert.Equal(nullText, await CallAsync(backend, accept, "ObliviousClient", "TextAsync", 0));
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task A_Value_Arrives_As_Before(NoContent formatter, string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, NullResponsePremiseTests.Configure(formatter));

        foreach (var method in new[] { "PlainAsync", "AwaitedAsync", "WrappedAsync", "TypedAsync", "NeverAsync", "AnnotatedAsync" })
            Assert.StartsWith("Item {", (await CallAsync(backend, accept, "MaybeClient", method, 7))!.ToString());
        Assert.Equal(7, await CallAsync(backend, accept, "MaybeClient", "NumberAsync", 7));
        Assert.Equal(7, await CallAsync(backend, accept, "MaybeClient", "TypedNumberAsync", 7));
        Assert.Equal("text", await CallAsync(backend, accept, "MaybeClient", "TextAsync", 7));
        Assert.Equal("text", await CallAsync(backend, accept, "MaybeClient", "TypedTextAsync", 7));
        Assert.StartsWith("Ok { Value = Item {", (await CallAsync(backend, accept, "MaybeClient", "UnionAsync", 7))!.ToString());
        Assert.Equal("NotFound { }", (await CallAsync(backend, accept, "MaybeClient", "UnionAsync", -1))!.ToString());
        // The empty string is the empty string, nullable or not.
        Assert.Equal("", await CallAsync(backend, accept, "MaybeClient", "TextAsync", -1));
        Assert.Equal("", await CallAsync(backend, accept, "MaybeClient", "TypedTextAsync", -1));
        Assert.Equal("", await CallAsync(backend, accept, "MaybeClient", "NeverTextAsync", -1));
    }

    [Theory]
    [MemberData(nameof(Settings))]
    public async Task Null_Where_The_Return_Type_Is_Not_Nullable_Is_An_Error_That_Says_What_Arrived(NoContent formatter, string? accept)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullResponses, NullResponsePremiseTests.Configure(formatter));

        async Task<string> ErrorAsync(string method)
        {
            var error = await Assert.ThrowsAnyAsync<Exception>(() => CallAsync(backend, accept, "MaybeClient", method, 0));
            // A body that breaks the declared shape is an error of the reader. A 204 the operation
            // does not declare is its Unexpected arm, which EnsureSuccess() throws for (#297).
            Assert.True(error is System.Text.Json.JsonException or InvalidOperationException or HttpRequestException, error.ToString());
            return error.Message;
        }

        // What MVC writes: 204, or the JSON null without the formatter.
        var fromMvc = formatter == NoContent.Default
            ? "The response has status 204 (arm Unexpected). It is not the success of the operation."
            : "The response is the JSON null, where the operation declares a body that is not nullable.";
        Assert.Equal(fromMvc, await ErrorAsync("NeverAsync"));
        Assert.Equal(fromMvc, await ErrorAsync("AnnotatedAsync"));
        // A typed result's empty 200, in a result with several arms.
        Assert.Equal("The response has status 200 and no body, where the operation declares one.", await ErrorAsync("NeverUnionAsync"));

        // A string: the 204 is an error; without the formatter null is written like "", or as the JSON null.
        if (formatter == NoContent.Default)
            Assert.Equal(fromMvc, await ErrorAsync("NeverTextAsync"));
        else if (accept is null)
            Assert.Equal("", await CallAsync(backend, accept, "MaybeClient", "NeverTextAsync", 0));
        else
            Assert.Equal(fromMvc, await ErrorAsync("NeverTextAsync"));
    }
}
