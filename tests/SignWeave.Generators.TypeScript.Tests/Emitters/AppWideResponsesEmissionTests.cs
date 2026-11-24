using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #53, ADR 0032: the TypeScript client of a backend whose <c>Program.cs</c> requires
/// authorization through <c>MapControllers().RequireAuthorization()</c> and fills empty error
/// responses with ProblemDetails.
/// </summary>
public sealed class AppWideResponsesEmissionTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp;

            public sealed record Order(int Id);

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    services.AddProblemDetails();
                    services.AddAuthorization();
                    app.UseStatusCodePages();
                    app.MapControllers().RequireAuthorization("staff");
                }
            }

            [ApiController, Route("orders")]
            public sealed class OrdersController : ControllerBase
            {
                [HttpGet("{id:int}")] public Results<Ok<Order>, NotFound> Get(int id) => default!;
                [HttpGet("open"), AllowAnonymous] public ActionResult<Order> Open() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Client => Files.Value.Single(f => f.RelativePath == "rest-client.ts").Contents;

    [Fact]
    public void Every_Error_Arm_Has_An_Optional_ProblemDetails_Body_Derived_Arms_Included()
    {
        Assert.Contains(
            "get(id: number, options?: RequestOptions): Promise<{ status: 200; body: Order; unexpected?: false } | { status: 401; body?: ProblemDetails; unexpected?: false } "
            + "| { status: 403; body?: ProblemDetails; unexpected?: false } | { status: 404; body?: ProblemDetails; unexpected?: false } "
            + "| { status: number; body: string; json?: unknown; unexpected: true }>;",
            Client);
        Assert.Contains("case 401: { const __body = await tryReadJson<ProblemDetails>(response);", Client);
    }

    [Fact]
    public void An_Anonymous_Operation_Is_Not_Under_The_Convention()
    {
        Assert.Contains("open(options?: RequestOptions): Promise<Order>;", Client);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks_And_Reads_The_Problem_Of_A_Derived_Arm()
    {
        const string Usage = """
            import { createOrdersClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            export async function show(adapter: HttpAdapter): Promise<string> {
                const r = await createOrdersClient(adapter).get(1);
                if (r.unexpected) return r.body;
                if (r.status === 200) return String(r.body.id);
                // 401, 403 and 404 alike: a ProblemDetails when the server wrote one.
                return r.body?.title ?? `HTTP ${r.status}`;
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("usage.ts", Usage)]);
    }
}
