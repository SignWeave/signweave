using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class SymbolExtractorTests
{
    [Fact]
    public void ExtractFromCompilation_Produces_A_Populated_Model()
    {
        var compilation = CompilationFixture.Build([
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using System.Text.Json;
            using System.Text.Json.Serialization;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers().AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            builder.Services.AddSignalR().AddJsonProtocol(o =>
            {
                o.PayloadSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            });
            var app = builder.Build();
            app.MapControllers();
            app.MapHub<Test.PingHub>("/hubs/ping");
            app.Run();
            """,
            """
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;

            public sealed record Foo(string Name, int? Count);

            [ApiController]
            [Route("foos")]
            public sealed class FoosController : ControllerBase
            {
                [HttpGet("{id:guid}")]
                public ActionResult<Foo> Get(System.Guid id) => default!;
            }

            public interface IPingClient
            {
                Task Pong(string message);
            }

            public sealed class PingHub : Hub<IPingClient>
            {
                public Task Ping(string message) => Task.CompletedTask;
            }
            """,
        ]);

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "TestAssembly",
            Target = "typescript",
        });

        var model = result.Model;

        Assert.Equal("0.1.0", model.Header.IrVersion);
        Assert.Equal("TestAssembly", model.Header.SourceProjectName);
        Assert.Equal(NamingConvention.CamelCase, model.Serialization.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, model.Serialization.SignalR.PropertyNaming);

        // REST
        var foosResource = Assert.Single(model.Rest);
        Assert.Equal("Foos", foosResource.Name);
        Assert.Equal("foos", foosResource.RoutePrefix);
        var op = Assert.Single(foosResource.Operations);
        Assert.Equal("Get", op.Name);
        Assert.Equal(RestMethod.Get, op.Method);

        // Hub
        var hub = Assert.Single(model.Hubs);
        Assert.Equal("Ping", hub.Name);
        Assert.Equal("/hubs/ping", hub.RoutePath);
        Assert.NotNull(hub.ReceiverInterface);
        var ping = Assert.Single(hub.ServerMethods);
        Assert.Equal("Ping", ping.Name);
        var pong = Assert.Single(hub.ReceiverMethods);
        Assert.Equal("Pong", pong.Name);

        // Types — Foo and IPingClient should be present.
        Assert.Contains(model.Types, t => t.Name == "Foo");
    }

    /// <summary>
    /// Verifies that cross-project DTOs (from referenced projects) land in the
    /// extracted IR when pointing the CLI at the project of a real backend.
    /// Requires a local checkout of such a backend; skipped in CI.
    /// </summary>
    [Fact(Skip = "requires a local backend checkout — run locally with REAL_BACKEND_PATH set")]
    public async Task ExtractFromProjectAsync_Emits_CrossProject_Types()
    {
        var backendPath = Environment.GetEnvironmentVariable("REAL_BACKEND_PATH");
        if (string.IsNullOrWhiteSpace(backendPath))
            throw new InvalidOperationException(
                "Set REAL_BACKEND_PATH to the directory of its project before running this test.");

        var projectFile = Path.Combine(backendPath, "Backend.csproj");
        var result = await SymbolExtractor.ExtractFromProjectAsync(
            projectFile,
            new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "ShopBackend",
                Target = "typescript",
            });

        // AccountDto lives in a referenced project. It must appear when the
        // identity-bridge correctly recognises the PEAssemblySymbol as an owned assembly.
        Assert.Contains(result.Model.Types, t => t.Name == "AccountDto");
    }
}
