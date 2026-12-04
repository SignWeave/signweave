using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #269, ADR 0038 (addendum): through the hooks and the entry point, a method whose success side
/// has several forms returns its result, narrowed by kind. The backend is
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
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = ReactGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { createBackendClient } from "./client";
            import { useStockClient } from "./hooks/useStockClient";
            import type { HttpAdapter } from "./runtime/http-adapter";

            export function useStock(adapter: HttpAdapter): void {
                const client = useStockClient(adapter);
                useEffect(() => {
                    void client.get(1).then((r) => {
                        if (r.unexpected) return r.body;
                        return r.kind === "Shelf" ? r.body.label : String(r.body.count);
                    });
                    void createBackendClient({ baseUrl: "/" }).rest.stock.maybe(1).then((m) => {
                        const none: null | undefined = !m.unexpected && m.kind === undefined ? m.body : undefined;
                        return none;
                    });
                }, [client]);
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
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = ReactGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { useMixedClient } from "./hooks/useMixedClient";
            import type { HttpAdapter } from "./runtime/http-adapter";

            export function useMixed(adapter: HttpAdapter): void {
                const client = useMixedClient(adapter);
                useEffect(() => {
                    void client.alone(1).then((r): unknown => (r.unexpected ? r.json : r.body));
                    void client.next(1).then((r): unknown => (!r.unexpected && r.status === 200 ? r.body : undefined));
                }, [client]);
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
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = ReactGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { useAnnotatedClient } from "./hooks/useAnnotatedClient";
            import type { HttpAdapter } from "./runtime/http-adapter";

            export function useAnnotated(adapter: HttpAdapter): void {
                const client = useAnnotatedClient(adapter);
                useEffect(() => {
                    void client.item().then((r): unknown => (r.unexpected ? r.json : r.body));
                    void client.either(1).then((r): unknown => (r.unexpected ? undefined : r.body));
                    void client.maybe(1).then((r): unknown => (!r.unexpected && r.status === 200 ? r.body : undefined));
                }, [client]);
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
