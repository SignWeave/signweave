using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #273: two <c>[ProducesResponseType]</c> annotations for one status declare two bodies the
/// server may write for it. The arm keeps both, and a client tells them apart (ADR 0038): for an
/// error status, an object and a text; for a success status, two objects. Called against a hosted
/// backend.
/// </summary>
public sealed class TwoAnnotationsRoundTripTests
{
    public const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);
        public sealed record Other(string Code);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/twice")]
        public class TwiceController : ControllerBase
        {
            [HttpGet("error/{id:int}")]
            [ProducesResponseType(typeof(Shelf), 200)]
            [ProducesResponseType(typeof(Other), 400)]
            [ProducesResponseType(typeof(string), 400)]
            public IActionResult Error(int id) => id switch
            {
                1 => Ok(new Shelf("top")),
                2 => BadRequest(new Other("bad")),
                _ => BadRequest("plain"),
            };

            [HttpGet("success/{id:int}")]
            [ProducesResponseType(typeof(Shelf), 200)]
            [ProducesResponseType(typeof(Crate), 200)]
            public IActionResult Success(int id) => id == 1 ? Ok(new Shelf("top")) : Ok(new Crate(3));

            // An annotation next to a result of the return type for one status.
            [HttpGet("own/{id:int}")]
            [ProducesResponseType(typeof(string), 400)]
            public Results<Ok<Shelf>, BadRequest<Other>> Own(int id) => id == 1 ? TypedResults.Ok(new Shelf("top")) : TypedResults.BadRequest(new Other("own"));
        }
        """;

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(Backend));

    private static string Responses(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(",", description.SupportedResponseTypes.OrderBy(r => r.StatusCode).Select(r => $"{r.StatusCode}:{r.Type?.Name}"));

    [Fact]
    public async Task ApiExplorer_Reports_What_The_Framework_Makes_Of_Them()
    {
        // What ApiExplorer, and an OpenAPI document built from it, reports: one type per status.
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(
            [
                "GET api/twice/error/{id} 200:Shelf,400:String",
                "GET api/twice/own/{id} 200:Shelf,400:String",
                "GET api/twice/success/{id} 200:Crate",
            ],
            backend.Describe(Responses).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Both_Bodies_Are_Forms_Of_The_Arm()
    {
        var client = Client.Value;

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.Other? Other = null, string? String = null) : TwiceErrorResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Shelf? Shelf = null, global::Backend.Client.Contracts.Crate? Crate = null) : TwiceSuccessResult(200);", client.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_Body_Arrives_In_The_Member_Of_Its_Form()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal(
            [
                "GET /api/twice/error/1 → Ok { Value = Shelf { Label = top } }",
                "GET /api/twice/error/2 → BadRequest { Other = Other { Code = bad }, String =  }",
                "GET /api/twice/error/3 → BadRequest { Other = , String = plain }",
                "GET /api/twice/success/1 → Ok { Shelf = Shelf { Label = top }, Crate =  }",
                "GET /api/twice/success/2 → Ok { Shelf = , Crate = Crate { Count = 3 } }",
            ],
            [
                await client.CallAsync(backend, "TwiceClient", "ErrorAsync", 1),
                await client.CallAsync(backend, "TwiceClient", "ErrorAsync", 2),
                await client.CallAsync(backend, "TwiceClient", "ErrorAsync", 3),
                await client.CallAsync(backend, "TwiceClient", "SuccessAsync", 1),
                await client.CallAsync(backend, "TwiceClient", "SuccessAsync", 2),
            ]);
    }

    [Fact]
    public async Task An_Annotation_Joins_The_Result_Of_Its_Status_That_The_Return_Type_Declares()
    {
        // ApiExplorer reports the annotation's text only, and the server writes the
        // BadRequest<Other> the action returns: both are forms of the arm. With the annotation
        // alone as the arm the client read the object as no body.
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.Other? Other = null, string? String = null) : TwiceOwnResult(400);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("GET /api/twice/own/2 → BadRequest { Other = Other { Code = own }, String =  }", await client.CallAsync(backend, "TwiceClient", "OwnAsync", 2));
    }
}
