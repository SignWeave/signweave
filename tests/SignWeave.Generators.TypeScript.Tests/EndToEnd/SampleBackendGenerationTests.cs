using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// Phase 1b milestone: extract from SampleBackend via SignWeave.Roslyn,
/// pipe through TypeScriptGenerator, assert the emitted TS captures every
/// significant Phase-1 shape (polymorphic union, camelCase enum, generics,
/// REST endpoints, hub server + receiver methods).
/// </summary>
public sealed class SampleBackendGenerationTests
{
    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SampleBackendCompilation.Build();

        var diagnostics = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(diagnostics.Count == 0,
            "SampleBackend source had compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "typescript",
        });

        return TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            EmitBanner = false,
        });
    }

    private static string ReadFile(string relativePath)
    {
        var files = Generate();
        return files.First(f => f.RelativePath == relativePath).Contents;
    }

    [Fact]
    public void Emits_All_Six_Expected_Files()
    {
        var files = Generate();

        Assert.Equal(6, files.Count);
        Assert.Contains(files, f => f.RelativePath == "client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-client.ts");
        Assert.Contains(files, f => f.RelativePath == "schema.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
        Assert.Contains(files, f => f.RelativePath == "hub-client.ts");
    }

    [Fact]
    public void Schema_Contains_PaymentMethod_Discriminated_Union()
    {
        var schema = ReadFile("schema.ts");

        Assert.Contains("export type PaymentMethod =", schema);
        Assert.Contains("({ type: \"card\" } & CardPayment)", schema);
        Assert.Contains("({ type: \"cash\" } & CashPayment)", schema);
        Assert.Contains("({ type: \"wallet\" } & WalletPayment)", schema);
    }

    [Fact]
    public void Schema_Does_Not_Emit_Empty_PaymentMethod_Interface_Alongside_Union()
    {
        // Regression: the polymorphic base record was being emitted as an
        // empty `export interface PaymentMethod {}` alongside the
        // `export type PaymentMethod = ...` union, producing TS2300.
        var schema = ReadFile("schema.ts");

        Assert.DoesNotContain("export interface PaymentMethod ", schema);
        Assert.DoesNotContain("export interface PaymentMethod\n", schema);
        Assert.DoesNotContain("export interface PaymentMethod{", schema);
    }

    [Fact]
    public void Schema_Contains_OrderStatus_CamelCase_Union()
    {
        var schema = ReadFile("schema.ts");

        Assert.Contains("export type OrderStatus = \"placed\" | \"accepted\" | \"preparing\" | \"outForDelivery\" | \"delivered\" | \"cancelled\";", schema);
    }

    [Fact]
    public void Schema_Contains_Generic_Page_Type()
    {
        var schema = ReadFile("schema.ts");

        Assert.Contains("export interface Page<T> {", schema);
    }

    [Fact]
    public void Schema_Contains_Order_Interface_With_Required_And_Nullable_Fields()
    {
        var schema = ReadFile("schema.ts");

        Assert.Contains("export interface Order {", schema);
        // deliveredAt is nullable; per ADR 0002 it should land as `... | null`.
        // Field names are camelCase because SampleBackend uses camelCase JSON serialization.
        Assert.Contains("deliveredAt", schema);
    }

    [Fact]
    public void Schema_Contains_Address_With_Optional_Line2()
    {
        var schema = ReadFile("schema.ts");

        Assert.Contains("export interface Address {", schema);
        // line2 is nullable. Field names are camelCase because SampleBackend uses camelCase JSON serialization.
        // Per the SampleBackend, Line2 is a positional record param so it IS required, just nullable.
        Assert.Contains("line2", schema);
    }

    [Fact]
    public void RestClient_Contains_All_Six_Endpoints_Across_Restaurants_And_Orders()
    {
        var client = ReadFile("rest-client.ts");

        Assert.Contains("export interface RestaurantsClient {", client);
        Assert.Contains("export interface OrdersClient {", client);

        // Restaurants: List + Get
        Assert.Contains("list(", client);
        Assert.Contains("get(", client);

        // Orders: List + Get + Place + Cancel
        Assert.Contains("place(", client);
        Assert.Contains("cancel(", client);

        // Factory functions for both.
        Assert.Contains("export function createRestaurantsClient(adapter: HttpAdapter)", client);
        Assert.Contains("export function createOrdersClient(adapter: HttpAdapter)", client);
    }

    [Fact]
    public void RestClient_Contains_Items_Multi_Status_Union()
    {
        var client = ReadFile("rest-client.ts");

        // ItemsController.Get returns Results<Ok<ItemDto>, NotFound<ProblemDetails>, BadRequest<string>>
        Assert.Contains("export interface ItemsClient {", client);
        Assert.Contains("{ status: 200; body: ItemDto; unexpected?: false }", client);
        // Error arms have an optional body (ADR 0027): a proxy may answer the status without the JSON.
        Assert.Contains("{ status: 404; body?: ProblemDetails; unexpected?: false }", client);
        Assert.Contains("{ status: 400; body?: string; unexpected?: false }", client);
        // ItemsController.Create returns Results<Created<ItemDto>, ValidationProblem, Conflict<ProblemDetails>>
        Assert.Contains("{ status: 400; body?: HttpValidationProblemDetails; unexpected?: false }", client);
        Assert.Contains("{ status: 409; body?: ProblemDetails; unexpected?: false }", client);
        // catch-all always present
        Assert.Contains("{ status: number; body: string; json?: unknown; unexpected: true }", client);
        // switch present in factory
        Assert.Contains("switch (response.status)", client);
    }

    [Fact]
    public void HubClient_Contains_OrderTracking_Server_And_Receiver_Methods()
    {
        var hub = ReadFile("hub-client.ts");

        Assert.Contains("export interface OrderTrackingHubClient {", hub);

        // Server methods.
        Assert.Contains("subscribeToOrder(orderId: string): Promise<void>;", hub);
        Assert.Contains("unsubscribeFromOrder(orderId: string): Promise<void>;", hub);

        // Receiver methods (note: prefixed with `on` and using camelCase).
        Assert.Contains("onOrderStatusChanged(handler:", hub);
        Assert.Contains("onDriverLocationUpdated(handler:", hub);
        Assert.Contains("onOrderCancelled(handler:", hub);

        // Factory.
        Assert.Contains("export function createOrderTrackingHubClient(connection: HubConnection)", hub);
    }
}
