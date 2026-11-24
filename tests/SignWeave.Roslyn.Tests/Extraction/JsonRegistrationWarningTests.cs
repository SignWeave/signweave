using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #191: SW1001 (no JSON registration found) is about a surface, REST or SignalR. It is reported
/// only for a surface the project has: a backend without hubs has no SignalR payloads whose
/// naming could be wrong.
/// </summary>
public sealed class JsonRegistrationWarningTests
{
    private const string Controller = """
        [ApiController, Route("items")]
        public sealed class ItemsController : ControllerBase
        {
            [HttpGet] public ActionResult<Item> Get() => new Item(1);
        }
        """;

    private const string Hub = """
        public interface IFeedClient { Task Tick(Item item); }
        public sealed class FeedHub : Hub<IFeedClient>
        {
            public Task Send(Item item) => Task.CompletedTask;
        }
        """;

    [Fact]
    public void Controllers_Without_Hubs_Warn_For_Rest_Only()
    {
        var subjects = RegistrationWarnings(Controller);

        Assert.Equal(["serialization.rest"], subjects);
    }

    [Fact]
    public void Hubs_Without_Controllers_Warn_For_SignalR_Only()
    {
        var subjects = RegistrationWarnings(Hub);

        Assert.Equal(["serialization.signalR"], subjects);
    }

    [Fact]
    public void Both_Surfaces_Warn_For_Both()
    {
        var subjects = RegistrationWarnings(Controller + Hub);

        Assert.Equal(["serialization.rest", "serialization.signalR"], subjects);
    }

    [Fact]
    public void A_Project_Without_Controllers_And_Hubs_Does_Not_Warn()
    {
        Assert.Empty(RegistrationWarnings(""));
    }

    private static List<string> RegistrationWarnings(string types)
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;

            namespace Test;

            public sealed record Item(int Id);

            {{types}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });

        return result.Diagnostics.Where(d => d.Code == "SW1001").Select(d => d.Subject).Order().ToList();
    }
}
