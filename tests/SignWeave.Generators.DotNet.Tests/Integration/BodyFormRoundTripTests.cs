using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #269: success bodies a client tells apart, called against a hosted backend: each in the
/// member of its form, by the JSON kind and by a member one form always writes.
/// </summary>
public sealed class BodyFormRoundTripTests
{
    public const string Backend = """
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Shelf(string Label);
        public sealed record Crate(int Count);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        [ApiController, Route("api/forms")]
        public class FormsController : ControllerBase
        {
            [HttpGet("{id:int}")]
            public Results<Ok<Shelf>, Ok<Crate>, Ok<int[]>, NotFound> Get(int id) => id switch
            {
                1 => TypedResults.Ok(new Shelf("top")),
                2 => TypedResults.Ok(new Crate(3)),
                3 => TypedResults.Ok(new[] { 4, 5 }),
                _ => TypedResults.NotFound(),
            };

            // By values: 0, the default of either enum, is in neither set.
            [HttpGet("values/{id:int}")]
            public Results<Ok<Alert>, Ok<Step>, NotFound> Values(int id) => id switch
            {
                1 => TypedResults.Ok(new Alert(Severity.High, "high")),
                2 => TypedResults.Ok(new Step(Phase.End, "end")),
                3 => TypedResults.Ok(new Alert(default, "zero")),
                _ => TypedResults.NotFound(),
            };

            // A default form: Loose has no member it always writes.
            [HttpGet("default/{id:int}")]
            public Results<Ok<Marked>, Ok<Loose>, NotFound, JsonHttpResult<Dictionary<string, int>>> Default(int id) => id switch
            {
                1 => TypedResults.Ok(new Marked("m")),
                2 => TypedResults.Ok(new Loose("n")),
                3 => TypedResults.Json(new Dictionary<string, int> { ["detail"] = 1 }, statusCode: 200),
                _ => TypedResults.NotFound(),
            };

            // Types with derived types: the server writes the run-time type, a BinPlus with a label.
            [HttpGet("derived/{id:int}")]
            public Results<Ok<Rack>, Ok<Bin>, NotFound> Derived(int id) => id switch
            {
                1 => TypedResults.Ok(new Rack("top")),
                2 => TypedResults.Ok<Bin>(new BinPlus(3, "top")),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("plain/{id:int}")]
            public Results<Ok<Tray>, Ok<Pallet>, NotFound> Plain(int id) => id switch
            {
                1 => TypedResults.Ok(new Tray("top")),
                2 => TypedResults.Ok(new Pallet(3)),
                _ => TypedResults.NotFound(),
            };

            [HttpGet("mixed/{id:int}")]
            public Results<Ok<Bin>, Ok<Tray>, NotFound> Mixed(int id) => id switch
            {
                1 => TypedResults.Ok(new Tray("top")),
                2 => TypedResults.Ok<Bin>(new BinPlus(3, "top")),
                _ => TypedResults.NotFound(),
            };
        }

        public enum Severity { Low = 1, High = 2 }
        public enum Phase { Start = 10, End = 11 }
        public sealed record Alert(Severity Level, string Text);
        public sealed record Step(Phase Level, string Name);
        public sealed record Marked(string Code);
        public sealed record Loose(string? Note);
        public record Rack(string Label);
        public record Bin(int Count);
        public sealed record BinPlus(int Count, string Label) : Bin(Count);
        public sealed record RackPlus(string Label, int Count) : Rack(Label);
        public record Tray(string Label);
        public record Pallet(int Count);
        """;

    [Fact]
    public async Task Each_Success_Body_Arrives_In_The_Member_Of_Its_Form()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004" && d.Subject == "Forms.Get");
        Assert.Contains("public sealed record Ok(int[]? Int32List = null, global::Backend.Client.Contracts.Shelf? Shelf = null, global::Backend.Client.Contracts.Crate? Crate = null) : FormsGetResult(200);", client.RestClients);
        Assert.Equal("GET /api/forms/1 → Ok { Int32List = , Shelf = Shelf { Label = top }, Crate =  }", await client.CallAsync(backend, "FormsClient", "GetAsync", 1));
        Assert.Equal("GET /api/forms/2 → Ok { Int32List = , Shelf = , Crate = Crate { Count = 3 } }", await client.CallAsync(backend, "FormsClient", "GetAsync", 2));
        var (_, list) = await client.ResultAsync(backend, "FormsClient", "GetAsync", 3);
        Assert.Equal([4, 5], (IEnumerable<int>)list!.GetType().GetProperty("Int32List")!.GetValue(list)!);
        Assert.Equal("GET /api/forms/9 → NotFound { }", await client.CallAsync(backend, "FormsClient", "GetAsync", 9));
    }

    [Fact]
    public async Task Values_Separate_And_A_Value_In_No_Set_Is_Unexpected()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal("GET /api/forms/values/1 → Ok { Alert = Alert { Level = High, Text = high }, Step =  }", await client.CallAsync(backend, "FormsClient", "ValuesAsync", 1));
        Assert.Equal("GET /api/forms/values/2 → Ok { Alert = , Step = Step { Level = End, Name = end } }", await client.CallAsync(backend, "FormsClient", "ValuesAsync", 2));
        Assert.StartsWith("""GET /api/forms/values/3 → Unexpected { Status = 200, Body = {"level":0,"text":"zero"}, Json = """, await client.CallAsync(backend, "FormsClient", "ValuesAsync", 3));
    }

    [Fact]
    public async Task The_Default_Form_Takes_What_No_Test_Takes()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.Equal("GET /api/forms/default/1 → Ok { Marked = Marked { Code = m }, Loose =  }", await client.CallAsync(backend, "FormsClient", "DefaultAsync", 1));
        Assert.Equal("GET /api/forms/default/2 → Ok { Marked = , Loose = Loose { Note = n } }", await client.CallAsync(backend, "FormsClient", "DefaultAsync", 2));
        Assert.Equal("GET /api/forms/default/3 → Ok { Marked = , Loose = Loose { Note =  } }", await client.CallAsync(backend, "FormsClient", "DefaultAsync", 3));
    }

    [Fact]
    public async Task Types_With_Derived_Types_Are_Not_Told_Apart()
    {
        // The derived BinPlus has a label, as a Rack: a member test would read it as a Rack.
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.EndsWith(
            "Rack has the derived type RackPlus, which may carry any member. Bin has the derived type BinPlus, which may carry any member.",
            Assert.Single(client.Diagnostics, d => d.Code == "SW2004" && d.Subject == "Forms.Derived").Message, StringComparison.Ordinal);
        Assert.Contains("public sealed record Ok(global::System.Text.Json.JsonElement Value) : FormsDerivedResult(200);", client.RestClients);
        var (_, result) = await client.ResultAsync(backend, "FormsClient", "DerivedAsync", 2);
        Assert.Equal("""{"label":"top","count":3}""", ((System.Text.Json.JsonElement)result!.GetType().GetProperty("Value")!.GetValue(result)!).GetRawText());
    }

    [Fact]
    public async Task Records_That_Are_Not_Sealed_Without_Derived_Types_Are_Told_Apart()
    {
        var client = InlineDotNetClient.Generate(Backend);
        await using var backend = await InlineBackend.HostAsync(Backend);

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004" && d.Subject is "Forms.Plain" or "Forms.Mixed");
        Assert.Equal("GET /api/forms/plain/1 → Ok { Tray = Tray { Label = top }, Pallet =  }", await client.CallAsync(backend, "FormsClient", "PlainAsync", 1));
        Assert.Equal("GET /api/forms/plain/2 → Ok { Tray = , Pallet = Pallet { Count = 3 } }", await client.CallAsync(backend, "FormsClient", "PlainAsync", 2));
        // A Bin, which has a derived type, next to a Tray, which has none: the derived BinPlus has
        // the count no Tray has, and arrives as a Bin.
        Assert.Equal("GET /api/forms/mixed/1 → Ok { Bin = , Tray = Tray { Label = top } }", await client.CallAsync(backend, "FormsClient", "MixedAsync", 1));
        Assert.Equal("GET /api/forms/mixed/2 → Ok { Bin = Bin { Count = 3 }, Tray =  }", await client.CallAsync(backend, "FormsClient", "MixedAsync", 2));
    }
}
