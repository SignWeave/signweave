using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #270: the names TypeScript reads otherwise in an interface (<c>new</c>, <c>constructor</c>)
/// are ordinary method names in .NET, where every method has <c>Async</c> behind its name, and a
/// controller of such a name is an ordinary property of the client.
/// </summary>
public sealed class MethodNameCompileTests
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public record Item(int A);

        [ApiController, Route("api/new")]
        public class NewController : ControllerBase
        {
            [HttpGet("{id}")] public Item New(int id) => new(id);
            [HttpPost("c")] public Item Constructor(Item item) => item;
            [HttpPost("p")] public Item Prototype(Item item) => item;
        }

        [ApiController, Route("api/constructor")]
        public class ConstructorController : ControllerBase
        {
            [HttpGet] public Item Get() => new(1);
        }

        public interface IEvents { Task New(Item item); Task Constructor(int a); }

        public class NewHub : Hub<IEvents>
        {
            public Task<Item> New(Item item) => Task.FromResult(item);
            public Task Constructor(int a) => Task.CompletedTask;
        }
        """;

    [Fact]
    public void The_Whole_Client_Compiles()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
        });

        var assembly = GeneratedCodeCompiler.CompileWholeClient(files);

        var rest = assembly.GetTypes().Single(t => t.Name == "INewClient");
        Assert.Equal(["ConstructorAsync", "NewAsync", "PrototypeAsync"], rest.GetMethods().Select(m => m.Name).Order(StringComparer.Ordinal));
        var hub = assembly.GetTypes().Single(t => t.Name == "INewHubClient");
        Assert.Contains("NewAsync", hub.GetMethods().Select(m => m.Name));
        Assert.Contains("OnNew", hub.GetMethods().Select(m => m.Name));
        Assert.Contains("Constructor", assembly.GetTypes().Single(t => t.Name == "BackendRestClients").GetProperties().Select(p => p.Name));
    }
}
