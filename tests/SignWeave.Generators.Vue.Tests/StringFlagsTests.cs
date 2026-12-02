using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #236: through the composables a <c>[Flags]</c> enum the server writes as names takes a
/// combination of names and a number. The backend is <see cref="HubBackends.StringFlags"/>; the
/// plain client's round trip is in the TypeScript generator's tests.
/// </summary>
public sealed class StringFlagsTests
{
    [TypeScriptFact]
    public void A_Consumer_Passes_A_Combination_And_A_Number()
    {
        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(HubBackends.StringFlags), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "vue",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { watch } from "vue";
            import { useGrantsClient } from "./composables/useGrantsClient";
            import { useGrantsHub } from "./composables/useGrantsHub";
            import { ok } from "./runtime/http-adapter";
            import { createHttpAdapter } from "./runtime/http-client";
            import type { Access } from "./schema";

            export function use(): void {
                const { client } = useGrantsClient({ adapter: createHttpAdapter({ baseUrl: "/" }) });
                const both: Access = "read, may-write";
                void ok(client.value.echo({ access: both, maybe: 9 })).then((grant) => grant.access);
                void client.value.byQuery(5);
                const hub = useGrantsHub({ url: "/hubs/grants" });
                watch(hub.client, (c) => {
                    if (!c) return;
                    const off = c.onGranted((grant) => void [grant.access]);
                    void c.echo({ access: "runAll", maybe: null }).finally(off);
                });
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
