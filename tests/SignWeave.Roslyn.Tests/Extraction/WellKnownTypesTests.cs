using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #43 / ADR 0016: ProblemDetails and its validation subtypes are well-known types — synthesized
/// by the extractor whenever the API references them, independent of include/exclude.
/// </summary>
public sealed class WellKnownTypesTests
{
    private const string ProblemDetailsId = "Microsoft.AspNetCore.Mvc.ProblemDetails";
    private const string HttpValidationProblemDetailsId = "Microsoft.AspNetCore.Http.HttpValidationProblemDetails";
    private const string ValidationProblemDetailsId = "Microsoft.AspNetCore.Mvc.ValidationProblemDetails";

    private static ExtractionResult Extract(string controllerBody, SignWeaveConfig? config = null, string extraTypes = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;

            namespace MyApp.Api;

            public sealed record ItemDto(int Id);
            {{extraTypes}}

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                {{controllerBody}}
            }
            """);

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = config,
        });
    }

    private static RecordType Definition(Model model, string id)
        => Assert.Single(model.Types.OfType<RecordType>(), r => r.Id.Value == id);

    [Fact]
    public void NotFound_Of_ProblemDetails_Synthesizes_The_ProblemDetails_Definition()
    {
        var model = Extract("""[HttpGet("{id}")] public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Get(int id) => default!;""").Model;

        var response = Assert.Single(model.Rest.Single().Operations.Single().Responses, r => r.StatusCode == 404);
        Assert.Equal(new TypeId(ProblemDetailsId), Assert.IsType<NamedTypeRef>(response.Type).Target);

        var pd = Definition(model, ProblemDetailsId);
        Assert.Equal("ProblemDetails", pd.Name);
        Assert.Null(pd.BaseType);
        Assert.Equal(["type", "title", "status", "detail", "instance"], pd.Fields.Select(f => f.WireName));
        Assert.All(pd.Fields, f =>
        {
            Assert.False(f.IsRequired);
            Assert.True(f.IsNullable);
        });
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Int32), pd.Fields.Single(f => f.WireName == "status").Type);
        Assert.Equal("Extensions", pd.AdditionalProperties!.MemberName);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), pd.AdditionalProperties.ValueType);
        var decision = Assert.Single(pd.Filter.PerTarget).Value;
        Assert.True(decision.IsIncluded);
        Assert.Equal("WellKnown:ProblemDetails", decision.Reason);
    }

    [Fact]
    public void Well_Known_Types_Are_Only_Synthesized_When_Referenced()
    {
        var model = Extract("""[HttpGet] public Ok<ItemDto> Get() => default!;""").Model;

        Assert.DoesNotContain(model.Types, t => t.Id.Value.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void Include_List_Does_Not_Filter_Out_Well_Known_Types()
    {
        var config = ConfigLoader.Parse("""
            targets:
              - name: typescript
                include:
                  - "MyApp.**"
            """);

        var model = Extract("""[HttpGet("{id}")] public Results<Ok<ItemDto>, NotFound<ProblemDetails>> Get(int id) => default!;""", config).Model;

        Definition(model, ProblemDetailsId);
    }

    [Fact]
    public void ValidationProblem_Maps_To_400_With_HttpValidationProblemDetails_And_Its_Base()
    {
        var model = Extract("""[HttpPost] public Results<Created<ItemDto>, ValidationProblem> Create(ItemDto dto) => default!;""").Model;

        var response = Assert.Single(model.Rest.Single().Operations.Single().Responses, r => r.StatusCode == 400);
        Assert.Equal(new TypeId(HttpValidationProblemDetailsId), Assert.IsType<NamedTypeRef>(response.Type).Target);

        var validation = Definition(model, HttpValidationProblemDetailsId);
        Assert.Equal(new TypeId(ProblemDetailsId), validation.BaseType);
        Assert.Null(validation.AdditionalProperties); // inherited from ProblemDetails, declared once
        var errors = Assert.Single(validation.Fields);
        Assert.Equal("errors", errors.WireName);
        Assert.True(errors.IsRequired);
        Assert.False(errors.IsNullable);
        var map = Assert.IsType<MapTypeRef>(errors.Type);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.String), map.Key);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.String), Assert.IsType<ArrayTypeRef>(map.Value).Element);

        Definition(model, ProblemDetailsId);
    }

    [Fact]
    public void Mvc_ValidationProblemDetails_Is_An_Empty_Subtype_Of_HttpValidationProblemDetails()
    {
        var model = Extract("""[HttpPost] public Results<Ok, BadRequest<ValidationProblemDetails>> Create(ItemDto dto) => default!;""").Model;

        var mvc = Definition(model, ValidationProblemDetailsId);
        Assert.Equal("ValidationProblemDetails", mvc.Name);
        Assert.Empty(mvc.Fields);
        Assert.Equal(new TypeId(HttpValidationProblemDetailsId), mvc.BaseType);
        Definition(model, HttpValidationProblemDetailsId);
        Definition(model, ProblemDetailsId);
    }

    [Fact]
    public void User_Subclass_Of_ProblemDetails_Inherits_From_The_Well_Known_Definition()
    {
        var model = Extract(
            """[HttpGet("{id}")] public Results<Ok<ItemDto>, Conflict<OutOfStockProblem>> Get(int id) => default!;""",
            extraTypes: "public sealed class OutOfStockProblem : ProblemDetails { public int Sku { get; set; } }").Model;

        var sub = Assert.Single(model.Types.OfType<RecordType>(), r => r.Name == "OutOfStockProblem");
        Assert.Equal(new TypeId(ProblemDetailsId), sub.BaseType);
        Assert.Equal("Sku", Assert.Single(sub.Fields).Name);
        Definition(model, ProblemDetailsId);
    }

    [Fact]
    public void Subclass_Redeclaring_Extension_Data_Keeps_The_Base_Member_And_Warns()
    {
        var result = Extract(
            """[HttpGet("{id}")] public Results<Ok<ItemDto>, Conflict<ChattyProblem>> Get(int id) => default!;""",
            extraTypes: """
                public sealed class ChattyProblem : ProblemDetails
                {
                    [System.Text.Json.Serialization.JsonExtensionData]
                    public System.Collections.Generic.Dictionary<string, object>? More { get; set; }
                }
                """);

        var sub = Assert.Single(result.Model.Types.OfType<RecordType>(), r => r.Name == "ChattyProblem");
        Assert.Null(sub.AdditionalProperties);
        Assert.Empty(sub.Fields);
        var warning = Assert.Single(result.Warnings, w => w.Contains("JsonExtensionData", StringComparison.Ordinal));
        Assert.Contains("MyApp.Api.ChattyProblem.More", warning);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW4001" && d.Subject.StartsWith("MyApp.Api.ChattyProblem", StringComparison.Ordinal));
    }

    [Fact]
    public void ProblemHttpResult_Is_Dropped_With_A_Warning_Pointing_To_Status_Typed_Results()
    {
        var result = Extract("""[HttpGet("{id:int}")] public Results<Ok<ItemDto>, ProblemHttpResult> Get(int id) => default!;""");

        Assert.DoesNotContain(result.Model.Rest.Single().Operations.Single().Responses, r => r.StatusCode != 200);
        var warning = Assert.Single(result.Warnings, w => w.Contains("ProblemHttpResult", StringComparison.Ordinal));
        Assert.Contains("Items.Get", warning);
        Assert.Contains("NotFound<ProblemDetails>", warning);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2001" && d.Subject == "Items.Get");
    }

    [Fact]
    public void User_Type_Named_ProblemDetails_Collides_With_The_Well_Known_Type()
    {
        // Inside MyApp.Api the user's own ProblemDetails wins over the using directive.
        var ex = Assert.Throws<ExtractionException>(() => Extract(
            """
            [HttpGet("{id}")] public Results<Ok<ProblemDetails>, NotFound<Microsoft.AspNetCore.Mvc.ProblemDetails>> Get(int id) => default!;
            """,
            extraTypes: "public sealed record ProblemDetails(string Code);"));

        Assert.Contains("MyApp.Api.ProblemDetails", ex.Message);
        Assert.Contains(ProblemDetailsId, ex.Message);
    }
}
