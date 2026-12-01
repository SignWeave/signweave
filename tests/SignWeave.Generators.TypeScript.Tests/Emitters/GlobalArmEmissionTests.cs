using SignWeave.Generators.TypeScript.Tests.Integration;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #194, ADR 0032: the TypeScript client of a backend that declares its error body once, as a
/// global response type filter. The backend is the source the .NET generator's tests host
/// (GlobalResponsesBackend.cs).
/// </summary>
public sealed class GlobalArmEmissionTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate("GlobalResponsesBackend.cs", validationArm: true));

    private static string Client => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    private const string CatchAll = " | { status: number; body: string; json?: unknown; unexpected: true }>;";

    [Fact]
    public void An_Operation_That_Declares_Nothing_Returns_A_Result_With_The_Global_Arms()
    {
        Assert.Contains(
            "get(id: number, options?: RequestOptions): Promise<{ status: 200; body: Order; unexpected?: false } | { status: 400; body?: ErrorInfo; unexpected?: false } | { status: 500; body?: ErrorInfo; unexpected?: false }" + CatchAll,
            Client);
    }

    [Fact]
    public void Derived_401_And_403_Arms_Have_The_Global_Body()
    {
        Assert.Contains(
            "delete(id: number, options?: RequestOptions): Promise<{ status: 204; unexpected?: false } | { status: 400; body?: ErrorInfo; unexpected?: false } | { status: 401; body?: ErrorInfo; unexpected?: false } | { status: 403; body?: ErrorInfo; unexpected?: false } | { status: 500; body?: ErrorInfo; unexpected?: false }" + CatchAll,
            Client);
        Assert.Contains("case 403: { const __body = await tryReadJson<ErrorInfo>(response);", Client);
    }

    [Fact]
    public void An_Arm_The_Action_Declares_Itself_Joins_The_Global_One()
    {
        // OwnError and the global ErrorInfo (#261); with a body to validate it shares the status
        // with the automatic 400 of [ApiController] as well (ADR 0035).
        var replace = Client.Split('\n').First(line => line.TrimStart().StartsWith("replace(", StringComparison.Ordinal)).Trim();

        Assert.Equal(
            "replace(id: number, body: Order, options?: RequestOptions): Promise<{ status: 200; body: Order; unexpected?: false } | { status: 400; kind: \"ValidationProblemDetails\"; body: ValidationProblemDetails; unexpected?: false } | { status: 400; kind: \"OwnError\"; body: OwnError; unexpected?: false } | { status: 400; kind: \"ErrorInfo\"; body: ErrorInfo; unexpected?: false } | { status: 400; kind?: undefined; body?: undefined; unexpected?: false } | { status: 500; body?: ErrorInfo; unexpected?: false }" + CatchAll,
            replace);
    }

    [Fact]
    public void The_Type_Is_In_The_Schema()
    {
        var schema = Files.Value.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface ErrorInfo {", schema);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks_And_Narrows_To_The_Global_Body()
    {
        const string Usage = """
            import { createGlobalOrdersClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";
            import type { ErrorInfo } from "./schema";

            export async function show(adapter: HttpAdapter): Promise<string> {
                const r = await createGlobalOrdersClient(adapter).delete(1);
                if (r.unexpected) return r.body;
                if (r.status === 204) return "gone";
                // Every error arm has the one body.
                const error: ErrorInfo | undefined = r.body;
                return error?.code ?? `HTTP ${r.status}`;
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("usage.ts", Usage)]);
    }
}
