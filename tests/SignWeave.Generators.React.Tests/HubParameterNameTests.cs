using SignWeave.Tests.Shared;

namespace SignWeave.Generators.React.Tests;

/// <summary>
/// #173: the hook hands out the hub client whatever its parameters are called. The hook's own
/// names (<c>client</c>, <c>state</c>, <c>connection</c>) are no parameters of the hub client's
/// methods, so the parameters keep their names there.
/// </summary>
public sealed class HubParameterNameTests
{
    [TypeScriptFact]
    public void A_Consumer_Of_A_Hub_With_Awkward_Parameter_Names_Type_Checks()
    {
        var files = ReactGenerator.Generate(AwkwardHub.Model(), new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { useEffect } from "react";
            import { useOddHub } from "./hooks/useOddHub";

            export function useOdd(): void {
                const { client } = useOddHub({ url: "/hubs/odd" });
                useEffect(() => {
                    if (!client) return;
                    const off = client.onRemoved((a: string, b: string, d: string, e: string) => void [a, b, d, e]);
                    void client.remove("d", "f", "c", "c2", "x").then((answer: string) => answer);
                    return off;
                }, [client]);
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
