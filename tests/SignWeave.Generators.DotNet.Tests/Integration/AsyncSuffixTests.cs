using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #228: the .NET client method of an action whose name ends with <c>Async</c> has one suffix,
/// not two.
/// </summary>
public sealed class AsyncSuffixTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("api/items")]
        public class ItemsController : ControllerBase
        {
            [HttpGet("{id}")] public Task<string[]> GetAsync(int id) => Task.FromResult<string[]>([$"GetAsync {id}"]);
            [HttpGet] public string[] List() => ["List"];
            [HttpGet("find")] public Task<Results<Ok<string[]>, NotFound>> FindAsync() => Task.FromResult<Results<Ok<string[]>, NotFound>>(TypedResults.Ok<string[]>(["FindAsync"]));
            // "Async" inside a name, or in another case, is no suffix.
            [HttpGet("sync")] public string[] AsyncStatus() => ["AsyncStatus"];
            [HttpGet("lower")] public string[] Getasync() => ["Getasync"];
        }
        """;

    [Fact]
    public async Task A_Method_Has_One_Async_Suffix()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(["AsyncStatusAsync", "FindAsync", "GetAsync", "GetasyncAsync", "ListAsync"], client.Methods("ItemsClient"));
        Assert.Equal("GET /api/items/5 → GetAsync 5", await client.CallAsync(backend, "ItemsClient", "GetAsync", 5));
        Assert.Equal("GET /api/items → List", await client.CallAsync(backend, "ItemsClient", "ListAsync"));
        // The interface declares the same names.
        Assert.Contains(" GetAsync(int id, global::System.Threading.CancellationToken ct = default);", client.RestClients);
        Assert.DoesNotContain("AsyncAsync", client.RestClients);
    }

    [Fact]
    public void The_Types_Named_After_An_Operation_Keep_Its_Name()
        // Only the method loses the doubled suffix: the result type is named after the action.
        => Assert.Contains("public abstract record ItemsFindAsyncResult", InlineDotNetClient.Generate(Backend).RestClients);

    [Fact]
    public void Two_Actions_That_Differ_Only_In_The_Suffix_Are_One_Method_Name_In_DotNet()
    {
        const string Source = """
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("api/items")]
            public class ItemsController : ControllerBase
            {
                [HttpGet] public string[] Get() => [];
                [HttpGet("async")] public Task<string[]> GetAsync() => Task.FromResult<string[]>([]);
            }
            """;

        var ex = Assert.Throws<ExtractionException>(() => InlineDotNetClient.Generate(Source));
        Assert.Equal(
            "Operation name collision for target 'dotnet': the actions of 'Backend.ItemsController' for 'GET api/items' and 'GET api/items/async' "
            + "would both be emitted as 'GetAsync'. Give one of them another name with [ClientRename(\"…\")] (optionally scoped with Targets = …).",
            ex.Message);
    }
}
