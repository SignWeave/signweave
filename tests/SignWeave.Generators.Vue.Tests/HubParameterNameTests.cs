using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #173: the composable hands out the hub client whatever its parameters are called. The
/// composable's own names (<c>client</c>, <c>state</c>, <c>connection</c>) are no parameters of
/// the hub client's methods, so the parameters keep their names there.
/// </summary>
public sealed class HubParameterNameTests
{
    [TypeScriptFact]
    public void A_Consumer_Of_A_Hub_With_Awkward_Parameter_Names_Type_Checks()
    {
        var files = VueGenerator.Generate(AwkwardHub.Model(), new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        const string Consumer = """
            import { watch } from "vue";
            import { useOddHub } from "./composables/useOddHub";

            export function use(): void {
                const { client } = useOddHub({ url: "/hubs/odd" });
                watch(client, (c) => {
                    if (!c) return;
                    const off = c.onRemoved((a: string, b: string, d: string, e: string) => void [a, b, d, e]);
                    void c.remove("d", "f", "c", "c2", "x").then((answer: string) => answer).finally(off);
                });
            }
            """;

        TypeScriptCheck.AssertTypeChecks([.. files.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)]);
    }
}
