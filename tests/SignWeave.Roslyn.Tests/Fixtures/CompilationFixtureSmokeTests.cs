using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Tests.Fixtures;

public sealed class CompilationFixtureSmokeTests
{
    [Fact]
    public void Builds_A_Compilation_That_Reports_No_Errors_On_Trivial_Source()
    {
        var compilation = CompilationFixture.Build(
            "namespace Foo; public sealed record Bar(string Name);");

        AssertNoErrors(compilation);
    }

    [Fact]
    public void Builds_A_Compilation_That_Reports_No_Errors_When_Source_References_AspNetCore_Types()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.Mvc;

            namespace Foo;

            [ApiController]
            [Route("widgets")]
            public sealed class WidgetsController : ControllerBase
            {
                [HttpGet("{id:guid}")]
                public ActionResult<string> Get(System.Guid id) => Ok(id.ToString());
            }
            """);

        AssertNoErrors(compilation);
    }

    [Fact]
    public void Builds_A_Compilation_That_Reports_No_Errors_When_Source_References_SignalR_Types()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;

            namespace Foo;

            public interface IClient
            {
                System.Threading.Tasks.Task Hello(string name);
            }

            public sealed class GreetHub : Hub<IClient>
            {
                public System.Threading.Tasks.Task Greet(string name)
                    => Clients.All.Hello(name);
            }
            """);

        AssertNoErrors(compilation);
    }

    [Fact]
    public void Builds_A_Compilation_That_Reports_No_Errors_When_Source_References_System_Text_Json_Polymorphism()
    {
        var compilation = CompilationFixture.Build("""
            using System.Text.Json.Serialization;

            namespace Foo;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(A), "a")]
            [JsonDerivedType(typeof(B), "b")]
            public abstract record Shape;

            public sealed record A(int X) : Shape;
            public sealed record B(int Y) : Shape;
            """);

        AssertNoErrors(compilation);
    }

    [Fact]
    public void Builds_A_Compilation_That_Reports_No_Errors_When_Source_References_SignWeave_Attributes()
    {
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using SignWeave;

            namespace Foo;

            public interface IClient
            {
                System.Threading.Tasks.Task Ping();
            }

            [HubReceiver(typeof(IClient))]
            public sealed class PingHub : Hub
            {
                public System.Threading.Tasks.Task DoPing() => Clients.All.SendAsync("Ping");
            }
            """);

        AssertNoErrors(compilation);
    }

    [Fact]
    public void BuildWithReference_Compiles_Entry_That_Sees_Models_Type()
    {
        var (models, entry) = CompilationFixture.BuildWithReference(
            modelsSource: "namespace Mdl; public sealed record Dto(string Name);",
            entrySource: """
                using Mdl;
                namespace Ent;
                public sealed class Holder { public Dto? Value { get; set; } }
                """);

        Assert.Empty(models.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Empty(entry.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.NotEqual(models.Assembly, entry.Assembly, SymbolEqualityComparer.Default);
    }

    private static void AssertNoErrors(Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation)
    {
        var diagnostics = compilation.GetDiagnostics();
        var errors = diagnostics
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(
            errors.Count == 0,
            "Expected no compilation errors. Got:\n" + string.Join("\n", errors.Select(e => e.ToString())));
    }
}
