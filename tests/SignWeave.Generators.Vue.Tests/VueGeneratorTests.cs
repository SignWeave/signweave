using SignWeave.Core.IR;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.Vue.Tests;

public sealed class VueGeneratorTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        EmitBanner = false,
    };

    private static Model BuildMinimalModel()
    {
        return new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Test.Foo"),
                    Name = "Foo",
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Record,
                    Fields = [new FieldShape { Name = "Bar", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty }],
                },
            ],
            Hubs =
            [
                new HubContract { Name = "Order", RoutePath = "/hubs/order", ServerMethods = [], ReceiverMethods = [], Filter = FilterMetadata.Empty },
            ],
            Rest =
            [
                new RestResource { Name = "Restaurants", RoutePrefix = "restaurants", Operations = [], Filter = FilterMetadata.Empty },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };
    }

    [Fact]
    public void Schema_Emits_Defaulted_Member_As_Optional()
    {
        // Contract-additive convention (#30): a DTO member with a C# default
        // (IsRequired = false) must emit as `member?: T` in schema.ts, in what a client sends (ADR 0033).
        var model = BuildMinimalModel() with
        {
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Test.MessageSentEvent"),
                    Name = "MessageSentEvent",
                    Directions = TypeDirections.Sent,
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Record,
                    Fields =
                    [
                        new FieldShape { Name = "MessageId", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true, Filter = FilterMetadata.Empty },
                        new FieldShape { Name = "SenderName", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = false, IsNullable = true, Filter = FilterMetadata.Empty },
                    ],
                },
            ],
        };

        var files = VueGenerator.Generate(model, DefaultOptions);
        var schema = files.First(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("messageId: string;", schema);
        Assert.Contains("senderName?: string | null;", schema);
    }

    [Fact]
    public void Emits_Typescript_Files_Plus_Vue_Composables()
    {
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);

        // TS base files present.
        Assert.Contains(files, f => f.RelativePath == "schema.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
        Assert.Contains(files, f => f.RelativePath == "hub-client.ts");

        // Vue composables present.
        Assert.Contains(files, f => f.RelativePath == "composables/useRestaurantsClient.ts");
        Assert.Contains(files, f => f.RelativePath == "composables/useOrderHub.ts");
    }

    [Fact]
    public void Rest_Composable_Wraps_Create_Client_In_A_Ref()
    {
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var composable = files.First(f => f.RelativePath == "composables/useRestaurantsClient.ts").Contents;

        Assert.Contains("import { ref, hasInjectionContext, inject, type Ref } from \"vue\";", composable);
        Assert.Contains("import { createRestaurantsClient, type RestaurantsClientWithUrls } from \"../rest-client\";", composable);
        Assert.Contains("export function useRestaurantsClient(options: UseRestaurantsClientOptions): { client: Ref<RestaurantsClientWithUrls> };", composable);
        Assert.Contains("const client: Ref<RestaurantsClientWithUrls> = ref(createRestaurantsClient(options.adapter));", composable);
    }

    [Fact]
    public void Hub_Composable_Manages_Connection_State_And_Client()
    {
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var composable = files.First(f => f.RelativePath == "composables/useOrderHub.ts").Contents;

        Assert.Contains("import { ref, shallowRef, onScopeDispose, hasInjectionContext, inject, type Ref, type ShallowRef } from \"vue\";", composable);
        Assert.Contains("import { HubConnectionBuilder, HubConnectionState, type HubConnection } from \"@microsoft/signalr\";", composable);
        Assert.Contains("import { createOrderHubClient, type OrderHubClient } from \"../hub-client\";", composable);
        Assert.Contains("export function useOrderHub(options: UseOrderHubOptions): UseOrderHubResult<OrderHubClient | null>;", composable);
        Assert.Contains("onScopeDispose(() => void stop());", composable);
        Assert.Contains("client.value = createOrderHubClient(connection);", composable);
    }

    [Fact]
    public void Hub_Composable_Builds_Its_Connection_With_Automatic_Reconnect()
    {
        // Otherwise the onreconnecting/onreconnected handlers never fire, the state ref can
        // never reach Reconnecting, and a dropped connection stays closed (#68).
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var composable = files.First(f => f.RelativePath == "composables/useOrderHub.ts").Contents;

        HubConnectionChain.AssertReconnectsAutomatically(composable);
    }

    [Fact]
    public void Banner_Respects_EmitBanner_Option()
    {
        var withBanner = VueGenerator.Generate(
            BuildMinimalModel(),
            new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = true });
        var composable = withBanner.First(f => f.RelativePath == "composables/useRestaurantsClient.ts").Contents;

        Assert.Contains("Generated by SignWeave 0.1.0-test", composable);
    }

    // P2 — type the onclose callback param
    [Fact]
    public void Hub_Composable_OnClose_Callback_Is_Typed()
    {
        // connection.onclose(err => ...) must be typed as (err?: Error) to satisfy tsc --strict.
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var composable = files.First(f => f.RelativePath == "composables/useOrderHub.ts").Contents;

        Assert.Contains("connection.onclose((err?: Error) => {", composable);
    }

    [Fact]
    public void Hub_Composable_Leaves_An_Absent_AccessTokenFactory_Out()
    {
        // `{ accessTokenFactory: options.accessTokenFactory }` passes undefined explicitly, which
        // exactOptionalPropertyTypes rejects for SignalR's connection options (TS2769).
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var composable = files.First(f => f.RelativePath == "composables/useOrderHub.ts").Contents;

        Assert.Contains("options.accessTokenFactory ? { accessTokenFactory: options.accessTokenFactory } : {},", composable);
    }

    [Fact]
    public void A_Rest_Only_Model_Emits_No_Hub_Client_And_No_SignalR_Import()
    {
        // #71, ADR 0024 decision 2.
        var files = VueGenerator.Generate(BuildMinimalModel() with { Hubs = [] }, DefaultOptions);

        Assert.DoesNotContain(files, f => f.RelativePath == "hub-client.ts");
        Assert.Contains(files, f => f.RelativePath == "composables/useRestaurantsClient.ts");
        Assert.All(files, f => Assert.DoesNotContain("@microsoft/signalr", f.Contents));
        Assert.All(files, f => Assert.DoesNotContain("hub-client", f.Contents));
    }

    [Fact]
    public void Without_Rest_Wrappers_The_Rest_Composables_Are_Left_Out_And_The_Hub_Ones_Stay()
    {
        // #201: a project that keeps its clients elsewhere has no use for a wrapper around createXClient(adapter).
        var files = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions with { RestWrappers = false });

        Assert.DoesNotContain(files, f => f.RelativePath == "composables/useRestaurantsClient.ts");
        Assert.Contains(files, f => f.RelativePath == "composables/useOrderHub.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.All(files, f => Assert.DoesNotContain("useRestaurantsClient", f.Contents));
    }

    [Fact]
    public void Without_Rest_Wrappers_The_Remaining_Files_Are_Unchanged()
    {
        var with = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions);
        var without = VueGenerator.Generate(BuildMinimalModel(), DefaultOptions with { RestWrappers = false });

        Assert.Equal(with.Where(f => f.RelativePath != "composables/useRestaurantsClient.ts"), without);
    }

    [Fact]
    public void Without_Rest_Wrappers_And_Without_Hubs_Only_The_TypeScript_Files_And_The_Entry_Point_Remain()
    {
        var files = VueGenerator.Generate(BuildMinimalModel() with { Hubs = [] }, DefaultOptions with { RestWrappers = false });

        // The provide/inject of the entry point (#88) is no REST wrapper.
        Assert.Equal(["composables/useTestClient.ts"], files.Select(f => f.RelativePath).Where(p => p.StartsWith("composables/", StringComparison.Ordinal)));
    }

    [Fact]
    public void Without_A_Rest_Client_There_Is_No_Rest_File_And_The_Hub_Wrappers_Stay()
    {
        // #224: a target with hubs only has no rest-client.ts and no HTTP runtime.
        var files = VueGenerator.Generate(BuildMinimalModel() with { Rest = [] }, DefaultOptions);

        Assert.Equal(
            ["client.ts", "composables/useOrderHub.ts", "composables/useTestClient.ts", "hub-client.ts", "schema.ts"],
            files.Select(f => f.RelativePath).Order(StringComparer.Ordinal));
        Assert.All(files, f => Assert.DoesNotContain("rest-client", f.Contents));
        Assert.All(files, f => Assert.DoesNotContain("runtime/", f.Contents));
    }
}
