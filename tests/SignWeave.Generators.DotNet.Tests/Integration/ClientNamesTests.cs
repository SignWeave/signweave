using System.Reflection;
using SignWeave.Config;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Names of a backend that gave a .NET client that did not compile: a project named like one of
/// the client's own namespaces (#480), a project whose name is no identifier (#319), and a
/// controller or a hub named like the interface of another one's client (#318).
/// </summary>
public sealed class ClientNamesTests
{
    [Theory]
    // The client's own namespaces.
    [InlineData("Contracts")]
    [InlineData("Extensions")]
    [InlineData("Hubs")]
    [InlineData("Options")]
    [InlineData("Rest")]
    // Types of the root namespace, and of the clients.
    [InlineData("ApiResult")]
    [InlineData("ShopClient")]
    // No identifier.
    [InlineData("my-shop")]
    [InlineData("My Shop.Api")]
    [InlineData("2nd.Shop")]
    [InlineData("new")]
    [InlineData("Shop..Api")]
    // A namespace around the client that has the name of a framework's.
    [InlineData("Acme.Microsoft.Api")]
    [InlineData("Acme.System")]
    public void A_Client_Compiles_For_A_Project_Of_Any_Name(string project)
        => Assert.Empty(GeneratedCodeCompiler.Problems(Generate(project, InlineBackends.RootNames)));

    private const string Interfaces = """
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app)
            {
                app.MapHub<ChatHub>("/hubs/chat");
                app.MapHub<IChatHub>("/hubs/ichat");
            }
        }

        [ApiController, Route("api/[controller]")]
        public class ShopController : ControllerBase
        {
            [HttpGet] public string[] List() => ["Shop.List"];
        }

        [ApiController, Route("api/[controller]")]
        public class IShopController : ControllerBase
        {
            [HttpGet] public string[] List() => ["IShop.List"];
        }

        // No controller of the name it has without the I.
        [ApiController, Route("api/[controller]")]
        public class IOrderController : ControllerBase
        {
            [HttpGet] public string[] List() => ["IOrder.List"];
        }

        public class ChatHub : Hub
        {
            public string Ping() => "chat";
        }

        public class IChatHub : Hub
        {
            public string Ping() => "ichat";
        }
        """;

    [Fact]
    public async Task A_Controller_And_A_Hub_Named_Like_The_Interface_Of_Another_Client_Are_Reached()
    {
        var files = Generate("App", Interfaces);
        Assert.Empty(GeneratedCodeCompiler.Problems(files));
        var source = files.Single(f => f.RelativePath == "Rest/RestClients.cs").Contents;
        Assert.Contains("public sealed class ShopClient : IShopClient", source, StringComparison.Ordinal);
        Assert.Contains("public sealed class IShopApiClient : IIShopApiClient", source, StringComparison.Ordinal);
        Assert.Contains("public sealed class IOrderClient : IIOrderClient", source, StringComparison.Ordinal);

        var assembly = GeneratedCodeCompiler.CompileWholeClient(files);
        await using var backend = await InlineBackend.HostAsync(Interfaces, listen: true);
        var options = Activator.CreateInstance(Type(assembly, "AppClientOptions"))!;
        ((dynamic)options).BaseAddress = new Uri(backend.BaseUrl!);
        await using var client = (IAsyncDisposable)Activator.CreateInstance(Type(assembly, "AppClient"), options)!;

        dynamic rest = client.GetType().GetProperty("Rest")!.GetValue(client)!;
        Assert.Equal(["Shop.List"], (string[])(await rest.Shop.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["IShop.List"], (string[])(await rest.IShopApi.ListAsync(CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["IOrder.List"], (string[])(await rest.IOrder.ListAsync(CancellationToken.None)).EnsureSuccess());
        dynamic hubs = client.GetType().GetProperty("Hubs")!.GetValue(client)!;
        Assert.Equal("chat", (string)await hubs.Chat.PingAsync(CancellationToken.None));
        Assert.Equal("ichat", (string)await hubs.IChatApi.PingAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData("Shop,IShop", "Shop,IShopApi")]
    [InlineData("IShop,Shop", "IShopApi,Shop")]
    // The names the new one could clash with are taken.
    [InlineData("Shop,IShop,IShopApi", "Shop,IShopApiApi,IShopApi")]
    [InlineData("Shop,IShop,ShopApi", "Shop,IShopApiApi,ShopApi")]
    [InlineData("Shop,IShop,IIShopApi", "Shop,IShopApiApi,IIShopApi")]
    // IShop has moved, so IIShop has no one to clash with.
    [InlineData("Shop,IShop,IIShop", "Shop,IShopApi,IIShop")]
    // C# compares names with their case, and nothing else is touched.
    [InlineData("shop,IShop", "shop,IShop")]
    [InlineData("Item,Invoice,IBasket", "Item,Invoice,IBasket")]
    public void Api_Is_Added_Until_The_Name_Is_Free(string names, string expected)
    {
        var model = new Core.IR.Model
        {
            Header = new Core.IR.ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "App" },
            Types = [],
            Rest = [.. names.Split(',').Select(n => new Core.IR.RestResource { Name = n, RoutePrefix = "x", Operations = [], Filter = Core.IR.FilterMetadata.Empty })],
            Hubs = [.. names.Split(',').Select(n => new Core.IR.HubContract { Name = n, RoutePath = "/x", ServerMethods = [], ReceiverMethods = [], Filter = Core.IR.FilterMetadata.Empty })],
            Serialization = new Core.IR.SerializationContext
            {
                Rest = new Core.IR.JsonContext { PropertyNaming = Core.IR.NamingConvention.CamelCase, DefaultEnumNaming = Core.IR.NamingConvention.CamelCase },
                SignalR = new Core.IR.JsonContext { PropertyNaming = Core.IR.NamingConvention.CamelCase, DefaultEnumNaming = Core.IR.NamingConvention.CamelCase },
            },
        };

        var distinct = ClientNames.Distinct(model);

        Assert.Equal(expected, string.Join(',', distinct.Rest.Select(r => r.Name)));
        Assert.Equal(expected, string.Join(',', distinct.Hubs.Select(h => h.Name)));
    }

    private static IReadOnlyList<EmittedFile> Generate(string project, string backend)
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(backend), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = project,
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        return DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            GeneratorVersion = "0.1.0-test",
            RootNamespace = DotNetTargetOptions.DefaultRootNamespace(project),
            EmitBanner = false,
        });
    }

    private static Type Type(Assembly assembly, string name) => assembly.GetTypes().Single(t => t.Name == name);
}
