using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.EndToEnd;

/// <summary>
/// Phase 1a milestone test: extract an IR Model from the SampleBackend project
/// and assert the result reflects the SampleBackend's actual REST + SignalR
/// surface. Per the spec, the SampleBackend exercises every Phase-1 happy-path
/// pitfall (#2 polymorphism, #3 enum casing, #5 nullable semantics, #8
/// SignalR-only types).
/// </summary>
public sealed class SampleBackendExtractionTests
{
    private static ExtractionResult ExtractSampleBackend()
    {
        var sampleBackendFolder = LocateSampleBackendFolder();
        var modelsFolder = LocateSampleModelsFolder();
        var compilation = CompilationFixture.BuildFromFolderWithDependency(
            sampleBackendFolder, "SampleBackend",
            modelsFolder, "SampleBackend.Models");

        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "SampleBackend source had compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "typescript",
        });
    }

    private static string LocateSampleBackendFolder()
    {
        // The test runs from <worktree>/tests/SignWeave.Roslyn.Tests/bin/Debug/net8.0.
        // Walk up to find the worktree root, then descend to samples/SampleBackend.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend by walking up from " + AppContext.BaseDirectory);
    }

    private static string LocateSampleModelsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend.Models");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.Models.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend.Models by walking up from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Extracts_Both_REST_Controllers_With_Expected_Operations()
    {
        var result = ExtractSampleBackend();
        var rest = result.Model.Rest;

        // SampleBackend has five controllers: Orders, Restaurants, Items, Ping (cross-project fixture), Files (downloads, ADR 0026).
        Assert.Equal(5, rest.Count);

        var orders = Assert.Single(rest, r => r.Name == "Orders");
        Assert.Equal("orders", orders.RoutePrefix);
        Assert.Equal(5, orders.Operations.Count);
        Assert.Contains(orders.Operations, o => o.Name == "List" && o.Method == RestMethod.Get);
        Assert.Contains(orders.Operations, o => o.Name == "Get" && o.Method == RestMethod.Get);
        Assert.Contains(orders.Operations, o => o.Name == "Place" && o.Method == RestMethod.Post);
        Assert.Contains(orders.Operations, o => o.Name == "Cancel" && o.Method == RestMethod.Post);
        // A stream keeps its URL only (#272).
        Assert.Contains(orders.Operations, o => o.Name == "Events" && o.IsStreaming && o.Responses.Count == 0);

        var restaurants = Assert.Single(rest, r => r.Name == "Restaurants");
        Assert.Equal("restaurants", restaurants.RoutePrefix);
        Assert.Equal(2, restaurants.Operations.Count);
        Assert.Contains(restaurants.Operations, o => o.Name == "List" && o.Method == RestMethod.Get);
        Assert.Contains(restaurants.Operations, o => o.Name == "Get" && o.Method == RestMethod.Get);

        // An absolute action template keeps its leading "/" so the clients skip the "ping" prefix (#123).
        var ping = Assert.Single(rest, r => r.Name == "Ping");
        Assert.Equal("ping", ping.RoutePrefix);
        Assert.Contains(ping.Operations, o => o.Name == "Ping" && o.Path == string.Empty);
        Assert.Contains(ping.Operations, o => o.Name == "PingRoot" && o.Path == "/ping-root");

        var items = Assert.Single(rest, r => r.Name == "Items");
        Assert.Equal("items", items.RoutePrefix);
        Assert.Equal(2, items.Operations.Count);
        var itemsGet = Assert.Single(items.Operations, o => o.Name == "Get");
        Assert.Equal(RestMethod.Get, itemsGet.Method);
        var itemsCreate = Assert.Single(items.Operations, o => o.Name == "Create");
        Assert.Equal(RestMethod.Post, itemsCreate.Method);

        // ProblemDetails error bodies (#43): well-known types synthesized because they're referenced.
        Assert.Equal(new TypeId("Microsoft.AspNetCore.Mvc.ProblemDetails"),
            Assert.IsType<NamedTypeRef>(itemsGet.Responses.Single(r => r.StatusCode == 404).Type).Target);
        Assert.Equal(new TypeId("Microsoft.AspNetCore.Http.HttpValidationProblemDetails"),
            Assert.IsType<NamedTypeRef>(itemsCreate.Responses.Single(r => r.StatusCode == 400).Type).Target);
        Assert.Contains(result.Model.Types, t => t.Name == "ProblemDetails");
        Assert.Contains(result.Model.Types, t => t.Name == "HttpValidationProblemDetails");
    }

    [Fact]
    public void Extracts_OrderTracking_Hub_With_Server_And_Receiver_Methods()
    {
        var result = ExtractSampleBackend();

        var hub = Assert.Single(result.Model.Hubs);
        Assert.Equal("OrderTracking", hub.Name);
        Assert.Equal("/hubs/order-tracking", hub.RoutePath);

        Assert.Equal(3, hub.ServerMethods.Count);
        Assert.Contains(hub.ServerMethods, m => m.Name == "SubscribeToOrder");
        Assert.Contains(hub.ServerMethods, m => m.Name == "UnsubscribeFromOrder");
        Assert.Contains(hub.ServerMethods, m => m.Name == "GetSnapshot");

        Assert.NotNull(hub.ReceiverInterface);
        Assert.Equal(3, hub.ReceiverMethods.Count);
        Assert.Contains(hub.ReceiverMethods, m => m.Name == "OrderStatusChanged");
        Assert.Contains(hub.ReceiverMethods, m => m.Name == "DriverLocationUpdated");
        Assert.Contains(hub.ReceiverMethods, m => m.Name == "OrderCancelled");

        // All receiver methods are fire-and-forget Task on the wire.
        Assert.All(hub.ReceiverMethods, m => Assert.Null(m.ReturnType));
    }

    [Fact]
    public void Extracts_PaymentMethod_As_Polymorphic_UnionType()
    {
        var result = ExtractSampleBackend();

        var union = Assert.Single(result.Model.Types.OfType<UnionType>());
        Assert.Equal("PaymentMethod", union.Name);
        Assert.Equal("type", union.Discriminator.PropertyName);
        Assert.Equal(3, union.Variants.Count);
        Assert.Contains(union.Variants, v => v.Discriminator == "card");
        Assert.Contains(union.Variants, v => v.Discriminator == "cash");
        Assert.Contains(union.Variants, v => v.Discriminator == "wallet");

        // The base record + each variant should also be in Types.
        Assert.Contains(result.Model.Types, t => t is RecordType && t.Name == "PaymentMethod");
        Assert.Contains(result.Model.Types, t => t is RecordType && t.Name == "CardPayment");
        Assert.Contains(result.Model.Types, t => t is RecordType && t.Name == "CashPayment");
        Assert.Contains(result.Model.Types, t => t is RecordType && t.Name == "WalletPayment");
    }

    [Fact]
    public void Extracts_OrderStatus_Enum_With_CamelCase_Wire_Format()
    {
        var result = ExtractSampleBackend();

        // SampleBackend now has two enums: OrderStatus and ItemCategory (ItemCategory added in C5).
        var status = Assert.Single(result.Model.Types.OfType<EnumType>(), e => e.Name == "OrderStatus");
        Assert.IsType<StringEnumWireFormat>(status.WireFormat);
        Assert.Equal(NamingConvention.CamelCase, ((StringEnumWireFormat)status.WireFormat).Naming);
        Assert.Equal(6, status.Members.Count);

        // Verify wire-name camelCasing on the multi-word value.
        var outForDelivery = Assert.Single(status.Members, m => m.Name == "OutForDelivery");
        Assert.Equal("outForDelivery", outForDelivery.WireName);
    }

    [Fact]
    public void Detects_CamelCase_Json_Configuration_For_Both_REST_And_SignalR()
    {
        var result = ExtractSampleBackend();

        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.Rest.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.Rest.DefaultEnumNaming);
        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.SignalR.PropertyNaming);
        Assert.Equal(NamingConvention.CamelCase, result.Model.Serialization.SignalR.DefaultEnumNaming);
    }

    [Fact]
    public void Includes_All_Major_DTO_Records_From_SampleBackend()
    {
        var result = ExtractSampleBackend();
        var recordNames = result.Model.Types.OfType<RecordType>().Select(r => r.Name).ToHashSet();

        // The SampleBackend's wire DTOs from docs/superpowers/specs/2026-04-18-samplebackend-domain-design.md §3.1:
        var expected = new[]
        {
            "Address", "Page", "MenuItem", "RestaurantSummary", "RestaurantDetails",
            "Order", "OrderItem", "PaymentMethod", "CardPayment", "CashPayment", "WalletPayment",
            "PlaceOrderRequest", "OrderItemDraft", "CancelOrderRequest",
            "DriverLocation",
            "OrderTrackingSnapshot", "DriverPosition",
        };

        var missing = expected.Where(name => !recordNames.Contains(name)).ToList();
        Assert.True(missing.Count == 0,
            "Missing expected record types in extracted Model: " + string.Join(", ", missing));
    }

    [Fact]
    public void Extracts_Generic_Page_With_TypeParameter_And_Concrete_Use_Sites()
    {
        var result = ExtractSampleBackend();

        var page = Assert.Single(result.Model.Types.OfType<RecordType>(), r => r.Name == "Page");
        Assert.Single(page.TypeParameters);
        Assert.Equal("T", page.TypeParameters[0].Name);

        // The list operation on Restaurants returns Page<RestaurantSummary>; the list operation on Orders returns Page<Order>.
        // Both use sites should produce NamedTypeRef with one TypeArgument each.
        var restaurantsList = Assert.Single(
            result.Model.Rest.Single(r => r.Name == "Restaurants").Operations,
            o => o.Name == "List");
        var listResp = Assert.Single(restaurantsList.Responses, r => r.StatusCode == 200);
        Assert.NotNull(listResp.Type);
        var pageRef = Assert.IsType<NamedTypeRef>(listResp.Type);
        Assert.Single(pageRef.TypeArguments);
    }

    [Fact]
    public void Hub_Server_Method_Task_Of_T_Is_Extracted_With_NonNull_ReturnType()
    {
        var result = ExtractSampleBackend();

        var hub = Assert.Single(result.Model.Hubs, h => h.Name == "OrderTracking");
        var snapshotMethod = Assert.Single(hub.ServerMethods, m => m.Name == "GetSnapshot");
        Assert.NotNull(snapshotMethod.ReturnType);

        // The Task<OrderTrackingSnapshot> unwraps to a NamedTypeRef pointing at the snapshot record.
        var returnRef = Assert.IsType<NamedTypeRef>(snapshotMethod.ReturnType);
        Assert.EndsWith("OrderTrackingSnapshot", returnRef.Target.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Strips_CancellationToken_From_Controller_Action_Parameters()
    {
        var result = ExtractSampleBackend();

        // Every controller action accepts a CancellationToken; none should appear in parameters.
        foreach (var resource in result.Model.Rest)
        {
            foreach (var op in resource.Operations)
            {
                foreach (var p in op.Parameters)
                {
                    Assert.NotEqual("ct", p.Name);
                    Assert.False(p.Type is NamedTypeRef named && named.Target.Value.EndsWith("CancellationToken", StringComparison.Ordinal));
                }
            }
        }
    }
}
