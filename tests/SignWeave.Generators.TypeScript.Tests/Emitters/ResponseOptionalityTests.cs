using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #200, ADR 0033: in the response shape a field is optional only if the server can leave its
/// key out, through the serializer's <c>DefaultIgnoreCondition</c> or a
/// <c>[JsonIgnore(Condition = …)]</c> on the property. The request shape keeps its optionality,
/// so a type that is sent and received can differ in nothing but a <c>?</c>; but it never
/// demands a key the response shape may lack, unless the backend requires the key explicitly.
/// </summary>
public sealed class ResponseOptionalityTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Plain = new(() => Generate(""));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> IgnoringNull = new(()
        => Generate("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;"));

    private static readonly Lazy<IReadOnlyList<EmittedFile>> IgnoringDefault = new(()
        => Generate("o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault;"));

    private static IReadOnlyList<EmittedFile> Generate(string options)
    {
        var compilation = SourceCompilation.Build($$"""
            using System.Collections.Generic;
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Shapes;

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => { {{options}} });
            }

            // Sent and received.
            public sealed class Customer
            {
                public required string Name { get; init; }
                public string? Note { get; set; }
                public int Visits { get; set; } = 1;
                public Address? Address { get; set; }
            }

            public sealed class Address
            {
                public string City { get; set; } = "";
            }

            // Only received.
            public sealed record Receipt(string Text, string? Hint = null)
            {
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                public string? Warning { get; init; }

                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
                public int Retries { get; init; }

                [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
                public string? Always { get; init; }
            }

            // Only sent.
            public sealed class Search
            {
                public string? Text { get; set; }
                public int Limit { get; set; } = 10;
            }

            // Sent and received, a positional record: nothing says that a request needs its keys.
            public sealed record Memo(string Name, string? Text, int Count);

            // Sent and received; the backend says that a request needs the key, and the server
            // may leave it out.
            public sealed class Ticket
            {
                public required string? Code { get; set; }
            }

            [ApiController, Route("customers")]
            public sealed class CustomersController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<Customer> Get(int id) => throw null!;
                [HttpPut("{id}")] public ActionResult<Customer> Replace(int id, Customer customer) => throw null!;
                [HttpPost("search")] public ActionResult<Receipt> Find(Search search) => throw null!;
                [HttpPut("memo")] public ActionResult<Memo> Keep(Memo memo) => throw null!;
                [HttpPut("ticket")] public ActionResult<Ticket> Stamp(Ticket ticket) => throw null!;
                [HttpGet("problem"), ProducesResponseType(typeof(ProblemDetails), 404)] public ActionResult<Receipt> Problem() => throw null!;
            }
            """);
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

    private static string Schema(Lazy<IReadOnlyList<EmittedFile>> files) => files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

    private static string RestClient(Lazy<IReadOnlyList<EmittedFile>> files) => files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void A_Response_Field_The_Server_Always_Writes_Is_Not_Optional()
        => Assert.Contains(
            """
            export interface Customer {
                name: string;
                note: string | null;
                visits: number;
                address: Address | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(Plain));

    [Fact]
    public void The_Request_Shape_Keeps_Its_Optionality_In_An_Input_Type()
    {
        Assert.Contains(
            """
            export interface CustomerInput {
                name: string;
                note?: string | null;
                visits?: number;
                address?: AddressInput | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(Plain));

        Assert.Contains("export interface Address {\n    city: string;\n}", Schema(Plain));
        Assert.Contains("export interface AddressInput {\n    city?: string;\n}", Schema(Plain));
        Assert.Contains("replace(id: number, body: CustomerInput, options?: RequestOptions): Promise<ApiResponse<200, Customer> | UnexpectedResponse>;", RestClient(Plain));
    }

    [Fact]
    public void A_Type_That_Is_Only_Sent_Stays_As_It_Was()
    {
        Assert.Contains("export interface Search {\n    text?: string | null;\n    limit?: number;\n}", Schema(Plain));
        Assert.DoesNotContain("SearchInput", Schema(Plain));
    }

    [Fact]
    public void A_Condition_On_The_Property_Makes_Its_Response_Field_Optional()
        => Assert.Contains(
            """
            export interface Receipt {
                text: string;
                hint: string | null;
                warning?: string | null;
                retries?: number;
                always: string | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(Plain));

    [Fact]
    public void WhenWritingNull_In_The_Options_Makes_Every_Nullable_Response_Field_Optional()
    {
        Assert.Contains(
            """
            export interface Customer {
                name: string;
                note?: string | null;
                visits: number;
                address?: Address | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(IgnoringNull));

        // The request may leave `visits` out, the response never does: still two shapes.
        Assert.Contains(
            """
            export interface CustomerInput {
                name: string;
                note?: string | null;
                visits?: number;
                address?: AddressInput | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(IgnoringNull));

        Assert.Contains(
            """
            export interface Receipt {
                text: string;
                hint?: string | null;
                warning?: string | null;
                retries?: number;
                always: string | null;
            }
            """.ReplaceLineEndings("\n"),
            Schema(IgnoringNull));
    }

    [Fact]
    public void ProblemDetails_Keeps_Its_Optional_Members()
        => Assert.Contains(
            """
            export interface ProblemDetails {
                type?: string | null;
                title?: string | null;
                status?: number | null;
                detail?: string | null;
                instance?: string | null;
                [key: string]: unknown;
            }
            """.ReplaceLineEndings("\n"),
            Schema(Plain));

    [Fact]
    public void A_Key_The_Backend_Requires_Explicitly_And_A_Response_May_Lack_Makes_Two_Shapes()
    {
        // Without an ignore condition the ticket is the same either way.
        Assert.Contains("export interface Ticket {\n    code: string | null;\n}", Schema(Plain));
        Assert.DoesNotContain("TicketInput", Schema(Plain));

        Assert.Contains("export interface Ticket {\n    code?: string | null;\n}", Schema(IgnoringNull));
        Assert.Contains("export interface TicketInput {\n    code: string | null;\n}", Schema(IgnoringNull));
    }

    [TypeScriptFact]
    public void What_Was_Received_Can_Be_Sent_Back_Without_A_Cast()
        => TypeScriptCheck.AssertTypeChecks(Plain.Value.Select(f => (f.RelativePath, f.Contents)).Append(("usage.ts", """
            import type { Customer, CustomerInput, Receipt } from "./schema";
            import type { CustomersClient } from "./rest-client";
            import { ok } from "./runtime/http-adapter";

            export async function roundTrip(client: CustomersClient): Promise<void> {
                const customer = await ok(client.get(1));

                // The server always writes these keys: no `undefined` to handle.
                const note: string | null = customer.note;
                const visits: number = customer.visits;
                const city: string | undefined = customer.address?.city;

                customer.note = "changed";
                const replaced: Customer = await ok(client.replace(1, customer));
                const input: CustomerInput = replaced;

                // What a client builds may leave out what the server has a default for.
                await ok(client.replace(2, { name: "n" }));

                const receipt: Receipt = await ok(client.find({}));
                // @ts-expect-error The server leaves `warning` out when it is null.
                const warning: string | null = receipt.warning;

                console.log(note, visits, city, input, warning);
            }

            // @ts-expect-error A response always has `note`, so what a client built without it is no response.
            export const notReceived: Customer = { name: "n", visits: 1, address: null } satisfies CustomerInput;
            """)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_Type_Whose_Request_May_Leave_Out_What_Its_Response_May_Lack_Has_One_Shape(bool ignoringDefault)
    {
        // The server leaves out a null `text`, and reads a request without the key as null:
        // the request shape does not demand what the response shape may lack.
        var schema = Schema(ignoringDefault ? IgnoringDefault : IgnoringNull);

        Assert.Contains(
            ignoringDefault
                ? "export interface Memo {\n    name: string;\n    text?: string | null;\n    count?: number;\n}"
                : "export interface Memo {\n    name: string;\n    text?: string | null;\n    count: number;\n}",
            schema);
        Assert.DoesNotContain("MemoInput", schema);
        Assert.Contains("keep(body: Memo, options?: RequestOptions): Promise<ApiResponse<200, Memo> | UnexpectedResponse>;", RestClient(ignoringDefault ? IgnoringDefault : IgnoringNull));
    }

    [Fact]
    public void Without_An_Ignore_Condition_A_Positional_Record_Requires_Its_Keys_Both_Ways()
    {
        Assert.Contains("export interface Memo {\n    name: string;\n    text: string | null;\n    count: number;\n}", Schema(Plain));
        Assert.DoesNotContain("MemoInput", Schema(Plain));
    }

    [TypeScriptTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Under_An_Ignore_Condition_What_Was_Received_Can_Still_Be_Sent_Back(bool ignoringDefault)
        => TypeScriptCheck.AssertTypeChecks((ignoringDefault ? IgnoringDefault : IgnoringNull).Value.Select(f => (f.RelativePath, f.Contents)).Append(("usage.ts", """
            import type { Memo, TicketInput } from "./schema";
            import type { CustomersClient } from "./rest-client";
            import { ok } from "./runtime/http-adapter";

            export async function roundTrip(client: CustomersClient): Promise<void> {
                // Fetch, change, send back: every type goes back as it came.
                const memo: Memo = await ok(client.keep({ name: "n", count: 1 }));
                memo.text = "changed";
                await ok(client.keep(memo));

                const customer = await ok(client.get(1));
                customer.note = "changed";
                await ok(client.replace(1, customer));

                // The one exception: the backend requires `code` explicitly (the required
                // modifier), and leaves it out when it is null.
                const ticket = await ok(client.stamp({ code: null }));
                // @ts-expect-error `code` is required in a request, and the response may lack it.
                const input: TicketInput = ticket;
                await ok(client.stamp({ code: ticket.code ?? null }));

                console.log(input);
            }
            """)));
}
