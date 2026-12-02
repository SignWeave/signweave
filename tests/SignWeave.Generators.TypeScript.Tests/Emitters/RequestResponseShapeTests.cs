using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #199, ADR 0033: a type that is sent and received, and whose request shape differs from its
/// response shape, is emitted twice: the response shape under its name, the request shape with
/// the suffix <c>Input</c>. A property the server never reads is not part of the request shape.
/// </summary>
public sealed class RequestResponseShapeTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(ShapesBackend.Source));

    private static IReadOnlyList<EmittedFile> Generate(string source)
    {
        var compilation = SourceCompilation.Build(source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Shapes",
            Target = "typescript",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Schema => Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

    private static string RestClient => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    private static string HubClient => Files.Value.Single(f => f.RelativePath == "hub-client.ts").Contents;

    /// <summary>The declaration of <paramref name="name"/> in the schema, up to the blank line after it.</summary>
    private static string Declaration(string name)
    {
        var schema = Schema;
        var start = new[] { $"export interface {name} ", $"export interface {name}<", $"export type {name} " }
            .Select(prefix => schema.IndexOf(prefix, StringComparison.Ordinal))
            .Where(index => index >= 0)
            .DefaultIfEmpty(-1)
            .First();
        Assert.True(start >= 0, $"schema.ts declares no {name}:\n{schema}");
        return schema[start..schema.IndexOf("\n\n", start, StringComparison.Ordinal)];
    }

    private static bool Declares(string name)
        => Schema.Contains($"export interface {name} ", StringComparison.Ordinal)
           || Schema.Contains($"export interface {name}<", StringComparison.Ordinal)
           || Schema.Contains($"export type {name} ", StringComparison.Ordinal);

    [Fact]
    public void A_Type_Used_In_Both_Directions_Gets_An_Input_Type_Without_What_The_Server_Never_Reads()
    {
        Assert.Equal(
            """
            export interface Customer {
                id: number;
                name: string;
                display: string;
                address: Address;
                contacts: Contact[];
            }
            """.ReplaceLineEndings("\n"),
            Declaration("Customer"));

        Assert.Equal(
            """
            export interface CustomerInput {
                id: number;
                name: string;
                address: AddressInput;
                contacts: Contact[];
            }
            """.ReplaceLineEndings("\n"),
            Declaration("CustomerInput"));
    }

    [Fact]
    public void The_Input_Type_Follows_The_Type_It_Belongs_To()
        => Assert.Contains("}\n\nexport interface CustomerInput {", Schema[Schema.IndexOf("export interface Customer {", StringComparison.Ordinal)..]);

    [Fact]
    public void A_Nested_Type_With_Two_Shapes_Is_Referenced_By_Its_Input_Type_And_One_Without_By_Its_Name()
    {
        Assert.Equal("export interface AddressInput {\n    city: string;\n}", Declaration("AddressInput"));
        Assert.Equal("export interface Address {\n    city: string;\n    label: string;\n}", Declaration("Address"));

        // Sent and received, but the same either way: one type.
        Assert.True(Declares("Contact"));
        Assert.False(Declares("ContactInput"));
    }

    [Fact]
    public void A_Type_That_Is_Only_Sent_Keeps_Its_Name_With_The_Request_Shape()
    {
        // A query object's optional member takes an explicit undefined (#262).
        Assert.Equal("export interface Paging {\n    page?: number | undefined;\n    size?: number | undefined;\n}", Declaration("Paging"));
        Assert.False(Declares("PagingInput"));
    }

    [Fact]
    public void A_Type_That_Is_Only_Sent_Has_The_Request_Shape_Of_Its_Base_Too()
    {
        Assert.Equal("export interface Relabel {\n    id?: string;\n    label: string;\n}", Declaration("Relabel"));
    }

    [Fact]
    public void A_Record_That_Is_Only_A_Base_Is_Not_Emitted_In_Any_Shape()
    {
        // Its fields are in the interfaces of the records derived from it; nothing names it.
        Assert.False(Declares("Command"));
        Assert.False(Declares("CommandInput"));
        Assert.False(Declares("Entity"));
        Assert.False(Declares("EntityInput"));
    }

    [Fact]
    public void A_Member_Of_A_Base_That_The_Derived_Constructor_Binds_Is_Part_Of_The_Input_Type()
    {
        Assert.Equal("export interface Product {\n    id: number;\n    version: string;\n    name: string;\n}", Declaration("Product"));
        Assert.Equal("export interface ProductInput {\n    id: number;\n    name: string;\n}", Declaration("ProductInput"));
    }

    [Fact]
    public void A_Type_That_Is_Only_Included_Explicitly_Is_Emitted_In_Both_Shapes()
    {
        Assert.Equal("export interface Audit {\n    who: string;\n    stamp: string;\n}", Declaration("Audit"));
        Assert.Equal("export interface AuditInput {\n    who: string;\n}", Declaration("AuditInput"));
    }

    [Fact]
    public void Every_Emitted_Type_Is_Named_By_A_Signature_Or_By_Another_Emitted_Type()
    {
        // No shape is emitted that nothing emitted references, an explicit include aside.
        var declared = System.Text.RegularExpressions.Regex.Matches(Schema, @"export (?:interface|type|const) (\w+)").Select(m => m.Groups[1].Value).ToList();
        var others = RestClient + HubClient;

        foreach (var name in declared.Where(n => n is not ("Audit" or "AuditInput")))
        {
            var uses = System.Text.RegularExpressions.Regex.Matches(Schema + others, $@"\b{name}\b").Count;
            Assert.True(uses > 1, $"{name} is declared and named nowhere else");
        }
    }

    [Fact]
    public void A_Type_That_Is_Only_Received_Keeps_Its_Name_With_The_Response_Shape()
    {
        // Without the member the server never writes.
        Assert.Equal("export interface Stats {\n    count: number;\n}", Declaration("Stats"));
        Assert.False(Declares("StatsInput"));
    }

    [Fact]
    public void A_Generic_Type_Without_A_Difference_Is_Emitted_Once_And_Takes_The_Input_Type_As_Argument()
    {
        Assert.True(Declares("Page"));
        Assert.False(Declares("PageInput"));
        Assert.Contains("load(body: Page<CustomerInput>, options?: RequestOptions): Promise<ApiResponse<200, Stats> | UnexpectedResponse>;", RestClient);
        Assert.Contains("list(paging: Paging, options?: RequestOptions): Promise<ApiResponse<200, Page<Customer>> | UnexpectedResponse>;", RestClient);
    }

    [Fact]
    public void A_Generic_Type_With_A_Difference_Of_Its_Own_Gets_A_Generic_Input_Type()
    {
        Assert.Equal("export interface Envelope<T> {\n    payload: T;\n    sealedAt: string;\n}", Declaration("Envelope"));
        Assert.Equal("export interface EnvelopeInput<T> {\n    payload: T;\n}", Declaration("EnvelopeInput"));
        Assert.Contains("wrap(body: EnvelopeInput<CustomerInput>, options?: RequestOptions): Promise<ApiResponse<200, Envelope<Customer>> | UnexpectedResponse>;", RestClient);
    }

    [Fact]
    public void A_Union_Whose_Variants_Have_Two_Shapes_Gets_An_Input_Union_Of_Their_Input_Types()
    {
        Assert.Equal(
            """
            export type Figure =
                ({ kind: "circle" } & Circle)
                | ({ kind: "square" } & Square);
            """.ReplaceLineEndings("\n"),
            Declaration("Figure"));

        // Square is the same either way, so both unions name it.
        Assert.Equal(
            """
            export type FigureInput =
                ({ kind: "circle" } & CircleInput)
                | ({ kind: "square" } & Square);
            """.ReplaceLineEndings("\n"),
            Declaration("FigureInput"));

        // A variant has the fields of its base, each in its shape.
        Assert.Equal("export interface Circle {\n    label: string;\n    radius: number;\n    area: number;\n}", Declaration("Circle"));
        Assert.Equal("export interface CircleInput {\n    label: string;\n    radius: number;\n}", Declaration("CircleInput"));
        Assert.False(Declares("SquareInput"));
    }

    [Fact]
    public void A_Renamed_Type_Is_Renamed_In_Both_Shapes()
    {
        Assert.Equal("export interface Client {\n    id: number;\n    initials: string;\n}", Declaration("Client"));
        Assert.Equal("export interface ClientInput {\n    id: number;\n}", Declaration("ClientInput"));
        Assert.DoesNotContain("Account", Schema);
        Assert.Contains("rename(body: ClientInput, options?: RequestOptions): Promise<ApiResponse<200, Client> | UnexpectedResponse>;", RestClient);
    }

    [Fact]
    public void A_Rest_Method_Takes_Input_Types_And_Returns_The_Types_Themselves()
    {
        Assert.Contains("replace(id: number, body: CustomerInput, options?: RequestOptions): Promise<ApiResponse<200, Customer> | UnexpectedResponse>;", RestClient);
        Assert.Contains("draw(body: FigureInput, options?: RequestOptions): Promise<ApiResponse<200, Figure> | UnexpectedResponse>;", RestClient);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<Customer>(response, await response.text()) };", RestClient);
        Assert.Contains(
            "import type { Client, ClientInput, Customer, CustomerInput, Envelope, EnvelopeInput, Figure, FigureInput, Page, Paging, Product, ProductInput, Relabel, Stats } from \"./schema\";",
            RestClient);
    }

    [Fact]
    public void A_Hub_Method_Takes_Input_Types_And_Returns_And_Receives_The_Types_Themselves()
    {
        Assert.Contains("update(customer: CustomerInput): Promise<Customer>;", HubClient);
        Assert.Contains("onChanged(handler: (customer: Customer) => void): Unsubscribe;", HubClient);
        Assert.Contains("return connection.invoke<Customer>(\"Update\", customer);", HubClient);
        Assert.Contains("import type { Customer, CustomerInput } from \"./schema\";", HubClient);
    }

    [TypeScriptFact]
    public void What_Was_Received_Can_Be_Sent_Back_Without_A_Cast()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)).Append(("usage.ts", """
            import type { Customer, CustomerInput, Figure, FigureInput, Envelope, EnvelopeInput, Page } from "./schema";
            import type { CustomersClient } from "./rest-client";
            import { ok } from "./runtime/http-adapter";
            import type { CustomersHubClient } from "./hub-client";

            export async function roundTrip(client: CustomersClient, hub: CustomersHubClient): Promise<void> {
                // Fetch, change a field, send it back.
                const customer = await ok(client.get(1));
                customer.name = "changed";
                const replaced: Customer = await ok(client.replace(customer.id, customer));
                await hub.update(replaced);

                // The response shape is assignable to the request shape, also inside other types.
                const input: CustomerInput = customer;
                const page: Page<Customer> = await ok(client.list({ page: 2 }));
                const batch: Page<CustomerInput> = page;
                await ok(client.load(batch));
                const envelope: Envelope<Customer> = await ok(client.wrap({ payload: customer }));
                const again: EnvelopeInput<CustomerInput> = envelope;

                // A union whose variants have two shapes.
                const figure: Figure = await ok(client.draw({ kind: "circle", label: "c", radius: 1 }));
                const figureInput: FigureInput = figure;
                await client.store(await ok(client.store({ id: 1, name: "n" })));
                await ok(client.draw(figure));
                if (figure.kind === "circle") console.log(figure.area);

                console.log(input, again, figureInput);
            }

            // What a client builds needs nothing the server never reads.
            export const built: CustomerInput = { id: 1, name: "n", address: { city: "c" }, contacts: [] };

            // @ts-expect-error The server computes `display`; it is not part of what a client sends.
            export const withComputed: CustomerInput = { id: 1, name: "n", address: { city: "c" }, contacts: [], display: "d" };

            // @ts-expect-error A response has `display`, so what a client built is no response.
            export const notReceived: Customer = built;

            // @ts-expect-error A circle that is sent has no area.
            export const withArea: FigureInput = { kind: "circle", label: "c", radius: 1, area: 3 };
            """)));

    [Fact]
    public void The_Output_Is_The_Same_On_Every_Run()
        => Assert.Equal(
            Files.Value.Select(f => (f.RelativePath, f.Contents)),
            Generate(ShapesBackend.Source).Select(f => (f.RelativePath, f.Contents)));
}
