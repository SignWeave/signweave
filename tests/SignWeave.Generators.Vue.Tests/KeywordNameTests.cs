using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #243: the composables over a backend whose names TypeScript reserves type-check. The backend is
/// <see cref="InlineBackends.Keywords"/>; the plain client's round trip is in the TypeScript
/// generator's tests. The composables declare no parameter, type or member names of their own.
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
        var files = VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { watch } from "vue";
            import { useeventClient } from "./composables/useeventClient";
            import { useoperatorHub } from "./composables/useoperatorHub";
            import { ok } from "./runtime/http-adapter";
            import { createHttpAdapter } from "./runtime/http-client";
            import type { Klass, params } from "./schema";

            export function use(): void {
                const { client } = useeventClient({ adapter: createHttpAdapter({ baseUrl: "/" }) });
                void ok(client.value.while(7, "a", "event", null, [1])).then((lines: string[]) => lines);
                void ok(client.value.using({ out: { new: 1 }, ref: [] })).then((p: params<Klass>) => p.out.default);
                const hub = useoperatorHub({ url: "/hubs/op" });
                watch(hub.client, (c) => {
                    if (!c) return;
                    const off = c.onevent((s, n: number) => void [s.namespace, n]);
                    void c.void(1).finally(off);
                });
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
