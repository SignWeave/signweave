using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #269, ADR 0038 (addendum): through the composables and the entry point, a method whose success
/// side has several forms returns its result, narrowed by kind. The backend is
/// <see cref="InlineBackends.SuccessForms"/>; the round trip is in the TypeScript generator's tests.
/// </summary>
public sealed class SuccessFormsTests
{
    [TypeScriptFact]
    public void A_Consumer_Narrows_The_Forms_By_Kind()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.SuccessForms), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { createBackendClient } from "./client";
            import { useStockClient } from "./composables/useStockClient";
            import { createHttpAdapter } from "./runtime/http-client";

            export async function use(): Promise<string> {
                const { client } = useStockClient({ adapter: createHttpAdapter({ baseUrl: "/" }) });
                const r = await client.value.get(1);
                if (r.unexpected) return r.body;
                const label: string = r.kind === "Shelf" ? r.body.label : String(r.body.count);
                const m = await createBackendClient({ baseUrl: "/" }).rest.stock.maybe(1);
                const none: null | undefined = !m.unexpected && m.kind === undefined ? m.body : undefined;
                return label + String(none);
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }

    [TypeScriptFact]
    public void A_Typed_Body_Next_To_One_Nobody_Declares_Is_Unknown()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.MixedUntyped), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useMixedClient } from "./composables/useMixedClient";
            import { createHttpAdapter } from "./runtime/http-client";

            export async function use(): Promise<unknown> {
                const { client } = useMixedClient({ adapter: createHttpAdapter({ baseUrl: "/" }) });
                const alone = await client.value.alone(1);
                const next = await client.value.next(1);
                return [alone.unexpected ? alone.json : alone.body, !next.unexpected && next.status === 200 ? next.body : undefined];
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }

    [TypeScriptFact]
    public void An_Untyped_Success_Annotation_Keeps_The_Untyped_Body()
    {
        // #321: [ProducesResponseType(200)] on IActionResult; the body is unknown, as without it.
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.UntypedAnnotations), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useAnnotatedClient } from "./composables/useAnnotatedClient";
            import { createHttpAdapter } from "./runtime/http-client";

            export async function use(): Promise<unknown[]> {
                const { client } = useAnnotatedClient({ adapter: createHttpAdapter({ baseUrl: "/" }) });
                const item = await client.value.item();
                const either = await client.value.either(1);
                const maybe = await client.value.maybe(1);
                return [item.unexpected ? item.json : item.body, either.unexpected ? undefined : either.body, !maybe.unexpected && maybe.status === 200 ? maybe.body : undefined];
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
