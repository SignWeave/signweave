using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #172: where <c>[ApiController]</c> reads a parameter from that names no source. The framework
/// decides in this order: a complex type from the body, a name that is in the route from the
/// route, anything else from the query. What it does with each case is pinned by
/// <c>InferredBindingSourceRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class InferredBindingSourceTests
{
    private static ExtractionResult ExtractResult(string action, bool apiController = true, string target = "typescript")
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            public record Item(int Id);
            public enum Kind { One, Two }
            public class Parsed
            {
                public static bool TryParse(string text, out Parsed result) { result = new Parsed(); return true; }
            }
            public class Provided
            {
                public static bool TryParse(string? text, IFormatProvider? provider, out Provided result) { result = new Provided(); return true; }
            }
            public class Explicit : IParsable<Explicit>
            {
                static Explicit IParsable<Explicit>.Parse(string s, IFormatProvider? provider) => new();
                static bool IParsable<Explicit>.TryParse(string? s, IFormatProvider? provider, out Explicit result) { result = new(); return true; }
            }
            [System.ComponentModel.TypeConverter(typeof(System.ComponentModel.StringConverter))]
            public class Converted { }
            public class ConvertedByBase : Converted { }
            public class ItemBinder : IModelBinder
            {
                public System.Threading.Tasks.Task BindModelAsync(ModelBindingContext context) => System.Threading.Tasks.Task.CompletedTask;
            }
            [ModelBinder(typeof(ItemBinder))]
            public class Bound { }
            public class BoundByBase : Bound { }
            {{(apiController ? "[ApiController]" : "")}}
            [Route("api")] public sealed class ThingsController : ControllerBase
            {
                {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });
    }

    /// <summary>Each parameter as <c>Location:name</c>, and <c>Body</c> when the operation has one; <c>none</c> without an operation.</summary>
    private static string Describe(ExtractionResult result)
    {
        var operation = result.Model.Rest.SelectMany(r => r.Operations).SingleOrDefault();
        return operation is null
            ? "none"
            : string.Join(" ", operation.Parameters.Select(p => $"{p.Location}:{p.Name}").Concat(operation.Body is null ? [] : ["Body"]));
    }

    private static string[] Codes(ExtractionResult result)
        => result.Diagnostics.Select(d => d.Code).Where(code => code is "SW2012" or "SW2013").ToArray();

    [Theory]
    // A complex type is read from the body, also when its name is in the route.
    [InlineData("[HttpPut(\"{data}\")] public void Put(byte[] data) { }", "Body", "SW2012")]
    [InlineData("[HttpPost(\"{item}\")] public void Post(Item item) { }", "Body", "SW2012")]
    [InlineData("[HttpPost(\"{id}\")] public void Post(Item id) { }", "Body", "SW2012")]
    [InlineData("[HttpPost(\"{ITEM}\")] public void Post(Item item) { }", "Body", "SW2012")]
    // Whatever the HTTP method.
    [InlineData("[HttpDelete] public void Delete(Item item) { }", "Body")]
    [InlineData("[HttpDelete] public void Delete(List<string> names) { }", "Body")]
    [InlineData("[HttpPost] public void Post(Dictionary<string, int> map) { }", "Body")]
    [InlineData("[HttpPost] public void Post(object anything) { }", "Body")]
    [InlineData("[HttpPost] public void Post((int, int) pair) { }", "Body")]
    [InlineData("[HttpPost] public void Post(Item? item = null) { }", "Body")]
    // With other parameters.
    [InlineData("[HttpPost(\"{id}\")] public void Post(int id, Item item) { }", "Path:id Body")]
    public void Under_ApiController_A_Complex_Type_Is_Read_From_The_Body(string action, string expected, params string[] warnings)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Describe(result));
        Assert.Equal(warnings, Codes(result));
    }

    [Theory]
    // Inferred, on GET and on HEAD.
    [InlineData("[HttpGet] public void Get(Item item) { }")]
    [InlineData("[HttpGet(\"{item}\")] public void Get(Item item) { }")]
    [InlineData("[HttpHead] public void Head(Item item) { }")]
    [InlineData("[HttpGet] public void Get(int[] ids) { }")]
    // And where the action says it itself.
    [InlineData("[HttpGet] public void Get([FromBody] Item item) { }")]
    public void A_Body_On_Get_Is_An_Operation_In_DotNet_Only(string action)
    {
        // fetch cannot send it, so the TypeScript family has no method that could work.
        foreach (var target in new[] { "typescript", "vue", "react" })
        {
            var result = ExtractResult(action, target: target);
            Assert.Equal("none", Describe(result));
            Assert.Equal(["SW2013"], Codes(result));
        }

        // HttpClient can. The placeholder a body leaves without a value is reported there.
        var dotnet = ExtractResult(action, target: "dotnet");
        Assert.Equal("Body", Describe(dotnet));
        Assert.Equal(action.Contains("{item}", StringComparison.Ordinal) ? ["SW2013", "SW2012"] : ["SW2013"], Codes(dotnet));
    }

    [Fact]
    public void The_Warning_For_A_Body_On_Get_Says_What_The_Server_Expects_And_What_The_Client_Does()
    {
        const string Action = "[HttpGet(\"search\")] public void Search(Item filter) { }";
        const string Start = "The action reads 'filter' from the body of a GET request: [ApiController] reads a parameter of a complex type (Item) from the body, "
            + "whatever the HTTP method. The server answers a request without that body with an error, and a browser cannot send one: fetch refuses a body on GET and HEAD. ";
        const string Fix = "Read the parameter from the query or the route ([FromQuery], [FromRoute]), or use another HTTP method.";

        var typescript = Assert.Single(ExtractResult(Action).Diagnostics, d => d.Code == "SW2013");
        Assert.Equal("Things.Search", typescript.Subject);
        Assert.Equal(Start + "The operation is left out of the client. " + Fix, typescript.Message);

        var dotnet = Assert.Single(ExtractResult(Action, target: "dotnet").Diagnostics, d => d.Code == "SW2013");
        Assert.Equal(Start + "The .NET client sends the body; on .NET Framework HttpClient refuses it too, so there the method throws. " + Fix, dotnet.Message);

        var explicitBody = Assert.Single(ExtractResult("[HttpGet] public void Get([FromBody] Item item) { }").Diagnostics, d => d.Code == "SW2013");
        Assert.StartsWith("The action reads 'item' from the body of a GET request: [FromBody] says so. ", explicitBody.Message);
    }

    [Theory]
    // A type the framework converts from a string is read from the route when its name is there.
    [InlineData("[HttpGet(\"{id}\")] public void Get(int id) { }", "Path:id")]
    [InlineData("[HttpGet(\"{kind}\")] public void Get(Kind kind) { }", "Path:kind")]
    [InlineData("[HttpGet(\"{id}\")] public void Get(Guid? id) { }", "Path:id")]
    [InlineData("[HttpGet(\"{p}\")] public void Get(Parsed p) { }", "Path:p")]
    [InlineData("[HttpGet(\"{p}\")] public void Get(Provided p) { }", "Path:p")]
    [InlineData("[HttpGet(\"{p}\")] public void Get(Explicit p) { }", "Path:p")]
    [InlineData("[HttpGet(\"{c}\")] public void Get(Converted c) { }", "Path:c")]
    [InlineData("[HttpGet(\"{c}\")] public void Get(ConvertedByBase c) { }", "Path:c")]
    [InlineData("[HttpGet(\"{u}\")] public void Get(Uri u) { }", "Path:u")]
    // And from the query otherwise, on every HTTP method: never from the body.
    [InlineData("[HttpPost] public void Post(Kind kind) { }", "Query:kind")]
    [InlineData("[HttpPost] public void Post(Guid? g, Version v, DateOnly d, TimeSpan t, decimal m) { }", "Query:g Query:v Query:d Query:t Query:m")]
    [InlineData("[HttpPost] public void Post(Parsed p, Explicit e, Converted c, Uri u) { }", "Query:p Query:e Query:c Query:u")]
    public void Under_ApiController_Another_Type_Is_Read_From_The_Route_Or_The_Query(string action, string expected)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Describe(result));
        Assert.Empty(Codes(result));
    }

    [Theory]
    // The backend's own code parses the text, so for a client the value is that text.
    [InlineData("[HttpGet(\"{p}\")] public void Get(Parsed p) { }")]
    [InlineData("[HttpGet(\"{p}\")] public void Get(Provided? p) { }")]
    [InlineData("[HttpGet] public void Get(Explicit p) { }")]
    [InlineData("[HttpGet] public void Get(Converted p) { }")]
    [InlineData("[HttpGet] public void Get(ConvertedByBase p) { }")]
    [InlineData("[HttpGet] public void Get([FromQuery] Parsed p) { }")]
    [InlineData("[HttpGet] public void Get([FromHeader] Parsed p) { }")]
    // A type of the base class library the model has no primitive for.
    [InlineData("[HttpGet] public void Get(Version p) { }")]
    [InlineData("[HttpGet] public void Get(System.Net.IPAddress p) { }")]
    public void A_Type_The_Backend_Parses_From_Text_Is_A_String_For_The_Client(string action)
    {
        foreach (var apiController in new[] { true, false })
        {
            var result = ExtractResult(action, apiController);
            var parameter = Assert.Single(result.Model.Rest.Single().Operations.Single().Parameters);

            Assert.Equal(new PrimitiveRef(PrimitiveKind.String), parameter.Type);
            // One value, not an object that is sent member by member.
            Assert.Null(parameter.QueryMembers);
            // And no type of the client's for it.
            Assert.DoesNotContain(result.Model.Types, t => t.Name is "Parsed" or "Provided" or "Explicit" or "Converted" or "ConvertedByBase");
        }
    }

    [Theory]
    // What the model has a type for keeps it.
    [InlineData("[HttpGet] public void Get(int p) { }", PrimitiveKind.Int32)]
    [InlineData("[HttpGet] public void Get(Guid? p) { }", PrimitiveKind.Guid)]
    [InlineData("[HttpGet] public void Get(DateOnly p) { }", PrimitiveKind.DateOnly)]
    [InlineData("[HttpGet] public void Get(Uri p) { }", PrimitiveKind.Uri)]
    public void A_Type_The_Model_Has_A_Primitive_For_Keeps_It(string action, PrimitiveKind kind)
        => Assert.Equal(new PrimitiveRef(kind), Assert.Single(ExtractResult(action).Model.Rest.Single().Operations.Single().Parameters).Type);

    [Fact]
    public void An_Enum_Keeps_Its_Type()
        => Assert.IsType<NamedTypeRef>(Assert.Single(ExtractResult("[HttpGet] public void Get(Kind p) { }").Model.Rest.Single().Operations.Single().Parameters).Type);

    [Theory]
    // A model binder of its own is the parameter's source: the binder reads the route and the
    // query, and nothing is inferred. On the parameter, or on its type or a base of it.
    [InlineData("[HttpPost] public void Post([ModelBinder(typeof(ItemBinder))] Item item) { }", "Query:item")]
    [InlineData("[HttpPost] public void Post([ModelBinder(BinderType = typeof(ItemBinder))] Item item) { }", "Query:item")]
    [InlineData("[HttpPost(\"{item}\")] public void Post([ModelBinder(typeof(ItemBinder))] Item item) { }", "Path:item")]
    [InlineData("[HttpPost] public void Post(Bound bound) { }", "Query:bound")]
    [InlineData("[HttpPost(\"{bound}\")] public void Post(BoundByBase bound) { }", "Path:bound")]
    [InlineData("[HttpGet] public void Get(Bound bound) { }", "Query:bound")]
    public void A_Parameter_With_A_Model_Binder_Of_Its_Own_Is_Never_An_Inferred_Body(string action, string expected)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Describe(result));
        Assert.Empty(Codes(result));
    }

    [Fact]
    public void A_Model_Binder_Attribute_That_Only_Names_The_Value_Infers_As_Before()
        // [ModelBinder(Name = …)] names the key, not a binder: the type still decides.
        => Assert.Equal("Body", Describe(ExtractResult("[HttpPost] public void Post([ModelBinder(Name = \"x\")] Item item) { }")));

    [Theory]
    [InlineData("[HttpPost(\"{item}\")] public void Post([FromRoute] Item item) { }", "Path:item")]
    [InlineData("[HttpGet] public void Get([FromQuery] Item item) { }", "Query:item")]
    [InlineData("[HttpGet(\"{ids}\")] public void Get([FromRoute] int[] ids) { }", "Path:ids")]
    [InlineData("[HttpPut] public void Put([FromBody] byte[] data) { }", "Body")]
    public void An_Attribute_That_Names_The_Source_Decides(string action, string expected)
    {
        var result = ExtractResult(action);

        Assert.Equal(expected, Describe(result));
        Assert.Empty(Codes(result));
    }

    [Fact]
    public void The_Warning_Names_The_Parameter_Its_Type_And_The_Placeholder()
    {
        var result = ExtractResult("[HttpPut(\"blobs/{Data}\")] public void Put(byte[] data) { }");

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2012");
        Assert.Equal("Things.Put", warning.Subject);
        Assert.Equal(
            "'data' is read from the request body, not from the route: [ApiController] reads a parameter of a complex type (byte[]) from the body, whatever its name. "
            + "Nothing fills the placeholder '{Data}', so it is sent as written. "
            + "Add [FromRoute] to read the parameter from the route, or take the placeholder out of the template.",
            warning.Message);
    }

    [Theory]
    // Without [ApiController] the framework infers no source and reads no body (#230): an
    // object is bound member by member, which is a query object on every HTTP method, and
    // never one route value. A value is read from the route when its name is there.
    [InlineData("[HttpPut(\"{data}\")] public void Put(byte[] data) { }", "Path:data")]
    [InlineData("[HttpGet] public void Get(Item item) { }", "Query:item")]
    [InlineData("[HttpPost] public void Post(Item item) { }", "Query:item")]
    [InlineData("[HttpPost] public void Post(int[] ids) { }", "Query:ids")]
    [InlineData("[HttpPost] public void Post([FromBody] Item item) { }", "Body")]
    public void A_Controller_Without_ApiController_Reads_No_Body_Without_FromBody(string action, string expected)
    {
        var result = ExtractResult(action, apiController: false);

        Assert.Equal(expected, Describe(result));
        Assert.Empty(Codes(result));
    }
}
