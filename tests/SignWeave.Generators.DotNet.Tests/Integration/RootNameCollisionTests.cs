using System.Diagnostics;
using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #313: where a name of the façade (<c>&lt;Root&gt;Client</c>, <c>I&lt;Root&gt;Client</c>, …) is
/// already a controller's or a hub's client, <c>Api</c> is appended to the façade's root until no
/// name is shared, as for the TypeScript family's entry point (ADR 0037). A project <c>Shop</c>
/// with a <c>ShopController</c> gets <c>ShopApiClient</c>; <c>Orders</c> with an
/// <c>OrdersApiController</c> too gets <c>OrdersApiApiClient</c>; <c>Basket</c> with an
/// <c>IBasketController</c> (client <c>IBasketClient</c>) gets <c>BasketApiClient</c>; a project
/// <c>ChatHub</c> with a hub <c>ChatHub</c> gets <c>ChatHubApiClient</c>. A controller's client and
/// a hub's client of one name (<c>ChatHubController</c>, hub <c>ChatHub</c>) are written with their
/// namespaces in the façade's file. Before, none of these compiled (CS1729, CS0144, CS1503,
/// CS0104). The backend is <see cref="InlineBackends.RootNames"/>.
/// </summary>
public sealed class RootNameCollisionTests : IDisposable
{
    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-rootname-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outputDir))
                Directory.Delete(_outputDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort; a failure to clean up must not replace the test's own result.
        }
    }

    [Theory]
    [InlineData("Shop", null, "ShopApi")]
    [InlineData("Orders", null, "OrdersApiApi")]
    [InlineData("Basket", null, "BasketApi")]
    [InlineData("IShop", null, "IShopApi")]
    [InlineData("ChatHub", null, "ChatHubApi")]
    [InlineData("Backend", "Shop", "ShopApi")]
    [InlineData("Other", null, "Other")]
    [InlineData("Backend", "Store", "Store")]
    public void The_Facade_Gets_Api_Where_A_Client_Has_Its_Name_And_Only_There(string project, string? clientName, string root)
    {
        var files = Generate(project, clientName);

        Assert.Empty(GeneratedCodeCompiler.Problems(files));
        var paths = files.Select(f => f.RelativePath).ToList();
        Assert.Contains($"{root}Client.cs", paths);
        Assert.Contains($"Extensions/{root}ClientServiceCollectionExtensions.cs", paths);
        var facade = files.Single(f => f.RelativePath == $"{root}Client.cs").Contents;
        Assert.Contains($"public sealed class {root}Client : I{root}Client", facade, StringComparison.Ordinal);
        Assert.Contains($"public sealed class {root}RestClients", facade, StringComparison.Ordinal);
        Assert.Contains($"public sealed class {root}HubClients", facade, StringComparison.Ordinal);
        Assert.Contains($"public sealed class {root}ClientOptions", files.Single(f => f.RelativePath == $"Options/{root}ClientOptions.cs").Contents, StringComparison.Ordinal);

        // The clients of the controllers and the hub keep their names.
        var rest = files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents;
        Assert.Contains("public sealed class ShopClient : IShopClient", rest, StringComparison.Ordinal);
        Assert.Contains("public sealed class OrdersClient : IOrdersClient", rest, StringComparison.Ordinal);
        Assert.Contains("public sealed class OrdersApiClient : IOrdersApiClient", rest, StringComparison.Ordinal);
        Assert.Contains("public sealed class IBasketClient : IIBasketClient", rest, StringComparison.Ordinal);
        Assert.Contains("public sealed class ChatHubClient : IChatHubClient", rest, StringComparison.Ordinal);
        Assert.Contains("public sealed class ChatHubClient : IChatHubClient", files.Single(f => f.RelativePath == "Hubs/HubClients.cs").Contents, StringComparison.Ordinal);

        // The client of ChatHubController and the hub's have one name: the façade's file says which.
        Assert.Contains($"public global::{project}.Client.Rest.IChatHubClient ChatHub => _chatHub.Value;", facade, StringComparison.Ordinal);
        Assert.Contains($"public global::{project}.Client.Hubs.IChatHubClient Chat => _chatHub.Value;", facade, StringComparison.Ordinal);
        // Any other client is written as before, without its namespace.
        Assert.Contains("public IShopClient Shop => _shop.Value;", facade, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Shop", "ShopApi")]
    [InlineData("Orders", "OrdersApiApi")]
    [InlineData("Basket", "BasketApi")]
    [InlineData("IShop", "IShopApi")]
    [InlineData("ChatHub", "ChatHubApi")]
    [InlineData("Other", "Other")]
    public async Task The_Facade_Reaches_Every_Controller_And_The_Hub(string project, string root)
    {
        var assembly = GeneratedCodeCompiler.CompileWholeClient(Generate(project, clientName: null));
        await using var backend = await InlineBackend.HostAsync(InlineBackends.RootNames, listen: true);
        var options = Activator.CreateInstance(Type(assembly, $"{root}ClientOptions"))!;
        ((dynamic)options).BaseAddress = new Uri(backend.BaseUrl!);
        await using var facade = (IAsyncDisposable)Activator.CreateInstance(Type(assembly, $"{root}Client"), options)!;

        dynamic rest = facade.GetType().GetProperty("Rest")!.GetValue(facade)!;
        Assert.Equal(["Shop.List"], (string[])(await rest.Shop.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["Orders.List"], (string[])(await rest.Orders.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["OrdersApi.List"], (string[])(await rest.OrdersApi.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["IBasket.List"], (string[])(await rest.IBasket.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["ChatHub.List"], (string[])(await rest.ChatHub.ListAsync(CancellationToken.None)).EnsureSuccess());
        dynamic hubs = facade.GetType().GetProperty("Hubs")!.GetValue(facade)!;
        Assert.Equal("pong", (string)await hubs.Chat.PingAsync(CancellationToken.None));
    }

    /// <summary>
    /// Every name the façade declares is checked against every client's, interfaces included,
    /// not only <c>&lt;Root&gt;Client</c>.
    /// </summary>
    [Theory]
    [InlineData("Shop", "Shop", null, "ShopApi")] // ShopClient
    [InlineData("Shop", "IShop", null, "ShopApi")] // IShopClient
    [InlineData("IShop", "Shop", null, "IShopApi")] // the façade IShopClient is ShopClient's interface
    [InlineData("IShopHub", null, "Shop", "IShopHubApi")] // the façade IShopHubClient is ShopHubClient's interface
    [InlineData("Shop", null, "Shop", "Shop")] // the hub's ShopHubClient is not the façade's ShopHubClients
    [InlineData("ShopHub", null, "Shop", "ShopHubApi")] // ShopHubClient
    [InlineData("ShopHub", null, "IShop", "ShopHubApi")] // IShopHubClient
    [InlineData("Shop", "ShopRest", null, "Shop")] // ShopRestClient is not ShopRestClients
    public void The_Root_Moves_Aside_For_Every_Name_The_Facade_Shares(string project, string? controller, string? hub, string root)
    {
        var model = new Core.IR.Model
        {
            Header = new Core.IR.ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = project },
            Types = [],
            Rest = controller is null ? [] : [new Core.IR.RestResource { Name = controller, RoutePrefix = "x", Operations = [], Filter = Core.IR.FilterMetadata.Empty }],
            Hubs = hub is null ? [] : [new Core.IR.HubContract { Name = hub, RoutePath = "/x", ServerMethods = [], ReceiverMethods = [], Filter = Core.IR.FilterMetadata.Empty }],
            Serialization = new Core.IR.SerializationContext
            {
                Rest = new Core.IR.JsonContext { PropertyNaming = Core.IR.NamingConvention.CamelCase, DefaultEnumNaming = Core.IR.NamingConvention.CamelCase },
                SignalR = new Core.IR.JsonContext { PropertyNaming = Core.IR.NamingConvention.CamelCase, DefaultEnumNaming = Core.IR.NamingConvention.CamelCase },
            },
        };

        Assert.Equal(root, Naming.ClientPrefix(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "X" }));
    }

    [Fact(Timeout = 300_000)]
    public async Task The_Generated_Project_Builds_For_Every_Target_Framework()
    {
        await Task.Yield(); // make this genuinely async so xUnit Timeout is honoured
        foreach (var file in Generate("Shop", clientName: null))
        {
            var path = Path.Combine(_outputDir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }

        // Without --framework: every framework of the project, netstandard2.0 included.
        var start = new ProcessStartInfo("dotnet", $"build \"{Path.Combine(_outputDir, "Shop.Client.csproj")}\" --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == 0, $"dotnet build failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{await stderr}");
    }

    /// <summary>
    /// The class of <c>IChatHubController</c>'s client is <c>IChatHubClient</c>, the name of the
    /// hub client's interface. The façade's file writes both clients with their namespace, and the
    /// façade reaches the controller and the hub.
    /// </summary>
    [Fact]
    public async Task A_Controller_Client_Named_Like_A_Hub_Client_Interface_Is_Reached()
    {
        var files = Generate("Other", clientName: null, InlineBackends.InterfaceClash);
        Assert.Empty(GeneratedCodeCompiler.Problems(files));
        var facade = files.Single(f => f.RelativePath == "OtherClient.cs").Contents;
        Assert.Contains("public global::Other.Client.Rest.IIChatHubClient IChatHub => _iChatHub.Value;", facade, StringComparison.Ordinal);
        Assert.Contains("public global::Other.Client.Hubs.IChatHubClient Chat => _chatHub.Value;", facade, StringComparison.Ordinal);

        var assembly = GeneratedCodeCompiler.CompileWholeClient(files);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.InterfaceClash, listen: true);
        var options = Activator.CreateInstance(Type(assembly, "OtherClientOptions"))!;
        ((dynamic)options).BaseAddress = new Uri(backend.BaseUrl!);
        await using var client = (IAsyncDisposable)Activator.CreateInstance(Type(assembly, "OtherClient"), options)!;

        dynamic rest = client.GetType().GetProperty("Rest")!.GetValue(client)!;
        Assert.Equal(["IChatHub.List"], (string[])(await rest.IChatHub.ListAsync(CancellationToken.None)).EnsureSuccess());
        dynamic hubs = client.GetType().GetProperty("Hubs")!.GetValue(client)!;
        Assert.Equal("pong", (string)await hubs.Chat.PingAsync(CancellationToken.None));
    }

    private static IReadOnlyList<EmittedFile> Generate(string project, string? clientName, string backend = InlineBackends.RootNames)
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(backend), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = project,
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        return DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = project + ".Client",
            ClientName = clientName,
            EmitBanner = false,
        });
    }

    private static Type Type(Assembly assembly, string name) => assembly.GetTypes().Single(t => t.Name == name);
}
