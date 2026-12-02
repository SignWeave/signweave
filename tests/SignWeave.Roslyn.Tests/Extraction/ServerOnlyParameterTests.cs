using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #132 §2, ADR 0026: only an explicit list of parameters is server-only. Any other framework type
/// is an ordinary parameter instead of silently vanishing.
/// </summary>
public sealed class ServerOnlyParameterTests
{
    private static ExtractionResult Extract(string action)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Security.Claims;
            using System.Threading;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            namespace Test;
            public interface IClock { }
            public abstract class ClockBase { }
            public sealed class Clock { }
            public sealed record Item(int Id);
            [System.Text.Json.Serialization.JsonPolymorphic]
            [System.Text.Json.Serialization.JsonDerivedType(typeof(Circle), "circle")]
            public abstract record Shape;
            public sealed record Circle(int Radius) : Shape;
            [System.Text.Json.Serialization.JsonDerivedType(typeof(Cat), "cat")]
            public interface IAnimal { }
            public sealed record Cat(string Name) : IAnimal;
            [ApiController, Route("t")] public sealed class TController : ControllerBase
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
            Target = "typescript",
        });
    }

    [Fact]
    public void Server_Only_Parameters_Are_Stripped()
    {
        var operation = Extract("""
            [HttpGet("{id}")]
            public int Get(int id, CancellationToken ct, HttpContext context, HttpRequest request, HttpResponse response,
                ClaimsPrincipal user, [FromServices] IClock clock, [FromKeyedServices("utc")] IClock keyed) => 1;
            """).Model.Rest.Single().Operations.Single();

        Assert.Equal(["id"], operation.Parameters.Select(p => p.Name));
    }

    [Theory]
    // #229: since .NET 7 a registered service is injected without [FromServices]. An interface
    // or an abstract class cannot come from a request, so it is a service.
    [InlineData("[HttpGet] public int Get(IClock clock, int n) => 1;", "n", false)]
    [InlineData("[HttpPost] public int Post(IClock clock, Item item) => 1;", "", true)]
    [InlineData("[HttpPost] public int Post(Item item, ClockBase clock) => 1;", "", true)]
    [InlineData("[HttpGet(\"{clock}\")] public int Get(IClock? clock, int n) => 1;", "n", false)]
    // An interface of Microsoft.AspNetCore.Http that is no form type is a service like any other.
    [InlineData("[HttpPost] public int Post(IHttpContextAccessor accessor, Item item) => 1;", "", true)]
    [InlineData("[HttpGet] public int Get(IHttpContextAccessor accessor, int n) => 1;", "n", false)]
    // A type the serializer can create is a parameter: a collection interface, a polymorphic base.
    [InlineData("[HttpPost] public int Post(System.Collections.Generic.IReadOnlyList<int> ids) => 1;", "", true)]
    [InlineData("[HttpPost] public int Post(System.Collections.Generic.IDictionary<string, int> map) => 1;", "", true)]
    [InlineData("[HttpPost] public int Post(Shape shape) => 1;", "", true)]
    [InlineData("[HttpPost] public int Post(IAnimal animal) => 1;", "", true)]
    // An attribute that names a source says the value comes from the request. A query cannot
    // carry an interface, though: it is left out with SW2007 (#290), not taken for a service.
    [InlineData("[HttpGet] public int Get([FromQuery] IClock clock) => 1;", "", false)]
    [InlineData("[HttpPost] public int Post([FromBody] IClock clock) => 1;", "", true)]
    // No service either, but an object no header carries (#240, SW2050).
    [InlineData("[HttpGet] public int Get([FromHeader(Name = \"X-Clock\")] IClock clock, int n) => 1;", "n", false)]
    // A concrete class that nothing registers is the body (RegisteredServiceTests has the registered ones).
    [InlineData("[HttpPost] public int Post(Clock clock) => 1;", "", true)]
    public void An_Interface_Or_Abstract_Class_Without_A_Source_Is_A_Service(string action, string parameters, bool hasBody)
    {
        var operation = Extract(action).Model.Rest.Single().Operations.Single();

        Assert.Equal(parameters, string.Join(",", operation.Parameters.Select(p => p.Name)));
        Assert.Equal(hasBody, operation.Body is not null);
    }

    [Fact]
    public void A_Service_Is_Not_The_Body_Next_To_The_Real_One()
    {
        // The first complex parameter used to win: "body: unknown" for the service.
        var operation = Extract("[HttpPost] public int Post(IClock clock, Item item) => 1;").Model.Rest.Single().Operations.Single();

        Assert.Equal(new SignWeave.Core.IR.TypeId("Test.Item"), Assert.IsType<SignWeave.Core.IR.NamedTypeRef>(operation.Body!.Type).Target);
    }

    [Fact]
    public void Other_Framework_Types_Are_Not_Services()
    {
        var result = Extract("""[HttpGet] public int Get([FromQuery] HostString host) => 1;""");

        // Not a service, but a type without a known text, which a query cannot carry (#290).
        Assert.Empty(result.Model.Rest.Single().Operations.Single().Parameters);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2007" && d.Message.StartsWith("'host' (HostString) has a type without a known text", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW2052");
    }

    [Fact]
    public void A_Framework_Type_With_A_Type_Converter_Is_Its_Text()
    {
        // #172: PathString has a type converter, so the framework reads it from one string.
        var result = Extract("""[HttpGet] public int Get([FromQuery] PathString path) => 1;""");

        var parameter = Assert.Single(result.Model.Rest.Single().Operations.Single().Parameters);
        Assert.Equal(new SignWeave.Core.IR.PrimitiveRef(SignWeave.Core.IR.PrimitiveKind.String), parameter.Type);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }
}
