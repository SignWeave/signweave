using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #253: SignalR refuses a hub with a generic method or a method with a parameter passed by
/// reference (<c>out</c>, <c>ref</c>, <c>in</c>, <c>ref readonly</c>) when <c>MapHub</c> runs, so
/// the application does not start (<c>RefusedHubMethodPremiseTests</c> asks a hosted hub). Such a
/// method is left out of the client with <c>SW3004</c>, as two methods of one name are.
/// </summary>
public sealed class RefusedHubMethodTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;

        namespace Test;

        """;

    [Theory]
    [InlineData("public Task<T> Echo<T>(T value) => Task.FromResult(value);", "OddHub.Echo", "is generic")]
    [InlineData("public bool TryGet(string key, out string value) { value = key; return true; }", "OddHub.TryGet", "the out parameter 'value'")]
    [InlineData("public void Bump(ref int n) { n++; }", "OddHub.Bump", "the ref parameter 'n'")]
    [InlineData("public int Read(in int n) => n;", "OddHub.Read", "the in parameter 'n'")]
    [InlineData("[HubMethodName(\"peek\")] public int Look(ref readonly int n) => n;", "OddHub.peek", "the ref readonly parameter 'n'")]
    public void A_Method_SignalR_Refuses_Is_Left_Out_With_SW3004(string method, string subject, string why)
    {
        var result = Extract($$"""
            public class OddHub : Hub
            {
                public Task Ping() => Task.CompletedTask;
                {{method}}
            }
            """);

        Assert.Equal(["Ping"], Assert.Single(result.Model.Hubs).ServerMethods.Select(m => m.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3004");
        Assert.Equal(subject, warning.Subject);
        Assert.Contains(why, warning.Message, StringComparison.Ordinal);
        Assert.Contains("SignalR refuses to start such a hub", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Params_Array_Is_A_Parameter_Like_Any_Other()
    {
        var result = Extract("""
            public class OddHub : Hub
            {
                public int Sum(params int[] n) => n.Length;
            }
            """);

        Assert.Equal(["n"], Assert.Single(Assert.Single(result.Model.Hubs).ServerMethods).Parameters.Select(p => p.Name));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW3004");
    }

    [Fact]
    public void A_Generic_Method_Of_A_Base_Hub_Is_Left_Out_As_Well()
    {
        var result = Extract("""
            public abstract class BaseHub : Hub
            {
                public Task<T> Echo<T>(T value) => Task.FromResult(value);
            }
            public class ChildHub : BaseHub
            {
                public Task Ping() => Task.CompletedTask;
            }
            """);

        Assert.Equal(["Ping"], Assert.Single(result.Model.Hubs).ServerMethods.Select(m => m.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3004");
        Assert.Equal("ChildHub.Echo", warning.Subject);
        Assert.Contains("(declared in BaseHub)", warning.Message, StringComparison.Ordinal);
    }

    private static ExtractionResult Extract(string source)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }
}
