using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #243: the hooks over a backend whose names TypeScript reserves type-check. The backend is
/// <see cref="InlineBackends.Keywords"/>; the plain client's round trip is in the TypeScript
/// generator's tests. The hooks declare no parameter, type or member names of their own.
/// </summary>
public sealed class KeywordNameTests
{
    [TypeScriptFact]
    public void A_Consumer_Of_A_Backend_With_Reserved_Names_Type_Checks()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.Keywords), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = ReactGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { useeventClient } from "./hooks/useeventClient";
            import { useoperatorHub } from "./hooks/useoperatorHub";
            import { ok, type HttpAdapter } from "./runtime/http-adapter";
            import type { Klass, params } from "./schema";

            export function useBoth(adapter: HttpAdapter): void {
                const client = useeventClient(adapter);
                const { client: hub } = useoperatorHub({ url: "/hubs/op" });
                useEffect(() => {
                    void ok(client.while(7, "a", "event", null, [1])).then((lines: string[]) => lines);
                    void ok(client.using({ out: { new: 1 }, ref: [] })).then((p: params<Klass>) => p.out.default);
                    if (!hub) return;
                    const off = hub.onevent((s, n: number) => void [s.namespace, n]);
                    void hub.void(1);
                    return off;
                }, [client, hub]);
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
