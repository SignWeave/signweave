using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #45, ADR 0021: a reference to a type that has no definition in the model is reported as SW4002
/// (naming the referencing member, the missing type and why it is missing) and falls back to the
/// any-type, so the client still compiles (TypeScript <c>unknown</c>, .NET <c>object</c>).
/// </summary>
public sealed class DanglingReferenceTests
{
    private const string Source = """
        using System.Collections.Generic;
        using Microsoft.AspNetCore.Mvc;
        namespace Test.Api
        {
            public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total);
            public sealed record Order(int Id, Test.Internal.Secret Secret, System.Version Version, System.Text.Json.JsonElement Payload);

            [ApiController, Route("items")]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<Test.Internal.Secret> Get(int id) => default!;
                [HttpGet("page")] public ActionResult<PagedResult<Test.Internal.Secret>> Page() => default!;
                [HttpGet("order")] public ActionResult<Order> GetOrder() => default!;
            }
        }
        namespace Test.Internal
        {
            public sealed record Secret(string Value);
        }
        """;

    private static ExtractionResult Extract()
    {
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var config = new SignWeaveConfig
        {
            Targets = [new TargetConfig { Name = "typescript", Include = ["Test.Api.**"] }],
        };
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = config,
        });
    }

    private static RestOperation Operation(ExtractionResult result, string name)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == name);

    [Fact]
    public void Response_Type_Outside_The_Include_Set_Falls_Back_And_Is_Reported()
    {
        var result = Extract();

        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), Assert.Single(Operation(result, "Get").Responses, r => r.StatusCode == 200).Type);
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW4002" && d.Subject == "Items.Get");
        Assert.Contains("Test.Internal.Secret", warning.Message);
        Assert.Contains("Config:NotInIncludeSet", warning.Message);
    }

    [Fact]
    public void Dangling_Type_Argument_Falls_Back_While_The_Generic_Type_Stays()
    {
        var result = Extract();

        var body = Assert.IsType<NamedTypeRef>(Assert.Single(Operation(result, "Page").Responses).Type);
        Assert.Equal("Test.Api.PagedResult<T>", body.Target.Value);
        Assert.Equal([new PrimitiveRef(PrimitiveKind.Object)], body.TypeArguments);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW4002" && d.Subject == "Items.Page");
    }

    [Fact]
    public void Fields_Typed_As_Excluded_Or_Framework_Types_Fall_Back_And_Are_Reported()
    {
        var result = Extract();

        var order = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Id.Value == "Test.Api.Order"));
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), order.Fields.Single(f => f.Name == "Secret").Type);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), order.Fields.Single(f => f.Name == "Version").Type);

        var version = Assert.Single(result.Diagnostics, d => d.Code == "SW4002" && d.Subject == "Test.Api.Order.Version");
        Assert.Contains("System.Version", version.Message);
        Assert.Contains("framework or package type", version.Message);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW4002" && d.Subject == "Test.Api.Order.Secret");
    }

    [Fact]
    public void JsonElement_Is_Any_Json_And_Not_Reported()
    {
        var result = Extract();

        var order = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Id.Value == "Test.Api.Order"));
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), order.Fields.Single(f => f.Name == "Payload").Type);
        Assert.DoesNotContain(result.Diagnostics, d => d.Subject == "Test.Api.Order.Payload");
    }

    [Fact]
    public void No_Reference_Points_At_A_Missing_Type_Afterwards()
    {
        var result = Extract();
        var defined = result.Model.Types.Select(t => t.Id.Value).ToHashSet();

        var references = result.Model.Rest.SelectMany(r => r.Operations)
            .SelectMany(o => o.Responses.SelectMany(r => r.BodyTypes).Concat(o.Parameters.Select(p => p.Type)))
            .Concat(result.Model.Types.OfType<RecordType>().SelectMany(t => t.Fields.Select(f => f.Type)));
        Assert.All(references.SelectMany(Named), n => Assert.Contains(n.Target.Value, defined));
    }

    private static IEnumerable<NamedTypeRef> Named(TypeRef type) => type switch
    {
        NamedTypeRef named => named.TypeArguments.SelectMany(Named).Prepend(named),
        ListTypeRef list => Named(list.Element),
        ArrayTypeRef array => Named(array.Element),
        MapTypeRef map => Named(map.Key).Concat(Named(map.Value)),
        _ => [],
    };
}
