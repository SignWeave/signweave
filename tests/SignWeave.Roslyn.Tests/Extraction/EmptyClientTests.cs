using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #118, ADR 0024: a controller left without operations, or a hub left without server and receiver
/// methods, is dropped from the model — no empty client, factory, façade property or hub connection.
/// </summary>
public sealed class EmptyClientTests
{
    private static ExtractionResult Extract(string target)
    {
        var compilation = CompilationFixture.Build("""
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using SignWeave;
            namespace Test;

            [ApiController, Route("internal")]
            public sealed class InternalController : ControllerBase
            {
                [HttpGet("a"), ClientExclude(Targets = new[] { "typescript", "dotnet" })] public ActionResult<int> A() => 1;
                [HttpPost("b"), ClientExclude] public ActionResult<int> B() => 2;
            }

            [ApiController, Route("public")]
            public sealed class PublicController : ControllerBase
            {
                [HttpGet] public ActionResult<int> Get() => 1;
            }

            public interface IAdminClient { [ClientExclude] Task Kicked(string reason); }
            public sealed class AdminHub : Hub<IAdminClient>
            {
                [ClientExclude] public Task Kick(string user) => Task.CompletedTask;
            }

            public interface INewsClient { Task Published(string headline); }
            public sealed class NewsHub : Hub<INewsClient> { }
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

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void Controller_Without_Operations_Is_Dropped(string target)
    {
        var result = Extract(target);

        Assert.Equal(["Public"], result.Model.Rest.Select(r => r.Name));
    }

    [Fact]
    public void Controller_Keeps_Its_Client_For_A_Target_That_Still_Has_An_Operation()
    {
        // A is excluded only for typescript/dotnet, so vue keeps InternalController with one operation.
        var result = Extract("vue");

        Assert.Contains(result.Model.Rest, r => r.Name == "Internal" && r.Operations.Count == 1);
    }

    [Fact]
    public void Hub_Without_Server_And_Receiver_Methods_Is_Dropped_But_A_Receive_Only_Hub_Stays()
    {
        var result = Extract("typescript");

        Assert.DoesNotContain(result.Model.Hubs, h => h.Name == "Admin");
        var news = Assert.Single(result.Model.Hubs, h => h.Name == "News");
        Assert.Empty(news.ServerMethods);
        Assert.Single(news.ReceiverMethods);
    }
}
