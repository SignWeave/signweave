using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #236: through the hooks a <c>[Flags]</c> enum the server writes as names takes a combination
/// of names and a number. The backend is <see cref="HubBackends.StringFlags"/>; the plain
/// client's round trip is in the TypeScript generator's tests.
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
            Target = "react",
            Config = TestConfig.WithoutValidationArm(),
        }).Model;
        var files = ReactGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { useGrantsClient } from "./hooks/useGrantsClient";
            import { useGrantsHub } from "./hooks/useGrantsHub";
            import { ok, type HttpAdapter } from "./runtime/http-adapter";
            import type { Access } from "./schema";

            export function useGrants(adapter: HttpAdapter): void {
                const client = useGrantsClient(adapter);
                const { client: hub } = useGrantsHub({ url: "/hubs/grants" });
                useEffect(() => {
                    const both: Access = "read, may-write";
                    void ok(client.echo({ access: both, maybe: 9 })).then((grant) => grant.access);
                    void client.byQuery(5);
                    if (!hub) return;
                    const off = hub.onGranted((grant) => void [grant.access]);
                    void hub.echo({ access: "runAll", maybe: null });
                    return off;
                }, [client, hub]);
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
