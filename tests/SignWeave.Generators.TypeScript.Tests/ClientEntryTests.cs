#pragma warning disable IDE0005
using SignWeave.Core.IR;
using SignWeave.Tests.Shared;
using Xunit;
#pragma warning restore IDE0005

namespace SignWeave.Generators.TypeScript.Tests;

/// <summary>
/// #88: the names of the entry point, and what it does where the backend leaves something open.
/// What it does at run time is <c>Integration/ClientEntryRuntimeTests</c>.
/// </summary>
public sealed class ClientEntryTests
{
    private static Model Model(string project, IReadOnlyList<RestResource> rest, IReadOnlyList<HubContract> hubs) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = project },
        Types = [],
        Rest = rest,
        Hubs = hubs,
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    private static RestResource Resource(string name) => new() { Name = name, RoutePrefix = name.ToLowerInvariant(), Operations = [], Filter = FilterMetadata.Empty };

    private static HubContract Hub(string name, string? path) => new()
    {
        Name = name,
        RoutePath = path,
        ServerMethods = [],
        ReceiverMethods = [],
        Filter = FilterMetadata.Empty,
    };

    private static string Entry(Model model)
        => TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false })
            .Single(f => f.RelativePath == "client.ts").Contents;

    [Theory]
    [InlineData("Shop", "createShopClient")]
    [InlineData("My.Shop-Api", "createMyShopApiClient")]
    [InlineData("shop", "createShopClient")]
    [InlineData("1st", "create_1stClient")]
    public void The_Entry_Point_Is_Named_After_The_Backend_Project(string project, string factory)
        => Assert.Contains($"export function {factory}(", Entry(Model(project, [Resource("Orders")], [])), StringComparison.Ordinal);

    [Fact]
    public void A_Controller_Named_Like_The_Project_Moves_The_Entry_Point_Aside()
    {
        // createOrdersClient is the controller's, and composables/useOrdersClient.ts its composable.
        var entry = Entry(Model("Orders", [Resource("Orders")], [Hub("Orders", "/hubs/orders")]));

        Assert.Contains("export function createOrdersApiClient(options: OrdersApiClientOptions): OrdersApiClient {", entry, StringComparison.Ordinal);
        Assert.Contains("orders: restClients.createOrdersClient(adapter),", entry, StringComparison.Ordinal);

        // createChatHubClient is the hub's.
        Assert.Contains("export function createChatHubApiClient(", Entry(Model("ChatHub", [], [Hub("Chat", "/hubs/chat")])), StringComparison.Ordinal);
    }

    [Fact]
    public void A_Hub_Whose_Path_Could_Not_Be_Read_Has_None_And_Says_So_When_It_Is_Used()
    {
        var entry = Entry(Model("Shop", [], [Hub("Live", null), Hub("Feed", "/rt/feed")]));

        Assert.Contains("return hub(\"live\", undefined, hubClients.createLiveHubClient);", entry, StringComparison.Ordinal);
        Assert.Contains("return hub(\"feed\", \"/rt/feed\", hubClients.createFeedHubClient);", entry, StringComparison.Ordinal);
        Assert.Contains("could not be read from the backend's MapHub call (warning SW3007): set hubs.${name}.path or hubs.${name}.url in the options.", entry, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Hubs_The_Entry_Point_Imports_No_SignalR_And_Without_Rest_No_Http_Runtime()
    {
        var restOnly = Entry(Model("Shop", [Resource("Orders")], []));
        var hubsOnly = Entry(Model("Shop", [], [Hub("Live", "/hubs/live")]));

        Assert.DoesNotContain("@microsoft/signalr", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("hub-client", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("readonly hubs:", restOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("runtime/", hubsOnly, StringComparison.Ordinal);
        Assert.DoesNotContain("rest-client", hubsOnly, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Model_Without_Rest_And_Hubs_Has_No_Entry_Point()
        => Assert.DoesNotContain(
            TypeScriptGenerator.Generate(Model("Shop", [], []), new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test" }),
            f => f.RelativePath == "client.ts");

    [TypeScriptFact]
    public void Every_Variant_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            new[]
            {
                ("both", Model("Shop", [Resource("Orders"), Resource("Delete")], [Hub("Live", null), Hub("Class", "/hubs/class")])),
                ("rest", Model("Shop", [Resource("Orders")], [])),
                ("hubs", Model("Shop", [], [Hub("Live", "/hubs/live")])),
            }.SelectMany(variant => TypeScriptGenerator.Generate(variant.Item2, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test" })
                .Select(f => (variant.Item1 + "/" + f.RelativePath, f.Contents))),
            // A resource without operations and a hub without methods leave their factory's parameter unused.
            """{ "noUnusedParameters": false }""");
}
