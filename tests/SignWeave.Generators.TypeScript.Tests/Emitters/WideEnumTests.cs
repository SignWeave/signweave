using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #234: an integer enum with a member JavaScript has no exact number for (beyond 2^53 - 1).
/// System.Text.Json writes such a member as a JSON number with all its digits, which is pinned
/// by <c>WideEnumRoundTripTests</c> of the .NET generator's tests; <c>JSON.parse</c> rounds it.
/// The backend is <see cref="InlineBackends.WideEnums"/>.
/// </summary>
public sealed class WideEnumTests
{
    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, IReadOnlyList<SignWeaveDiagnostic> Diagnostics)> Output = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.WideEnums), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        });
        return (TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }), extraction.Diagnostics);
    });

    private static string Schema => Output.Value.Files.First(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void An_Enum_Whose_Members_Are_All_Safe_Integers_Is_What_It_Was()
    {
        Assert.Contains("export const Wide = {\n    None: 0,\n    Max: 4294967295,\n} as const;\nexport type Wide = (typeof Wide)[keyof typeof Wide];\n", Schema);
        Assert.Contains(
            "export const Exact = {\n    Lowest: -9007199254740991,\n    Zero: 0,\n    Highest: 9007199254740991,\n} as const;\nexport type Exact = (typeof Exact)[keyof typeof Exact];\n",
            Schema);
    }

    [Fact]
    public void A_Member_JavaScript_Has_No_Number_For_Is_Left_Out_Of_The_Object_And_The_Type_Is_Number()
    {
        // -2^63 and 2^63 are numbers a double has; the others have a neighbour only.
        Assert.Contains(
            "export const Big = {\n"
            + "    Min: -9223372036854775808,\n"
            + "    Zero: 0,\n"
            + "    Safe: 9007199254740991,\n"
            + "    // Odd = 9007199254740993: JavaScript has no such number, left out (SW4006).\n"
            + "    // Max = 9223372036854775807: JavaScript has no such number, left out (SW4006).\n"
            + "} as const;\n"
            + "export type Big = number;\n",
            Schema);
        Assert.Contains(
            "export const Huge = {\n"
            + "    None: 0,\n"
            + "    Middle: 9223372036854775808,\n"
            + "    // Max = 18446744073709551615: JavaScript has no such number, left out (SW4006).\n"
            + "} as const;\n"
            + "export type Huge = number;\n",
            Schema);
    }

    [Fact]
    public void A_Member_That_Is_An_Exact_Double_Stays_However_Large_It_Is()
    {
        Assert.Contains(
            "export const Power = {\n    Small: 9007199254740992,\n    Large: 1152921504606846976,\n} as const;\n"
            + "export type Power = (typeof Power)[keyof typeof Power];\n",
            Schema);
        Assert.Contains(
            "export const Bits = {\n"
            + "    None: 0,\n"
            + "    Low: 1,\n"
            + "    Hi: 1152921504606846976,\n"
            + "    // A combination of flags beyond 2^53 loses precision in JavaScript (SW4006).\n"
            + "} as const;\n"
            + "export type Bits = number;\n",
            Schema);
        // A string enum that one property writes as a number: no literal for a number JavaScript does not have.
        Assert.Contains("    asNumber: number;\n", Schema);
    }

    [Fact]
    public void The_Warning_Says_What_Happens_To_Each_Member()
    {
        var warnings = Output.Value.Diagnostics.Where(d => d.Code == "SW4006").OrderBy(d => d.Subject, StringComparer.Ordinal).ToDictionary(d => d.Subject, d => d.Message);

        Assert.Equal(["Backend.Big", "Backend.Bits", "Backend.Huge", "Backend.More.AsNumber", "Backend.Power"], warnings.Keys);
        Assert.Contains("Odd (9007199254740993) and Max (9223372036854775807) are numbers JavaScript does not have", warnings["Backend.Big"]);
        Assert.Contains("Min (-9223372036854775808) is read exactly, but JavaScript writes it as -9223372036854776000", warnings["Backend.Big"]);
        Assert.Contains("Max (18446744073709551615) is a number JavaScript does not have", warnings["Backend.Huge"]);
        Assert.Contains("Middle (9223372036854775808) is read exactly, but JavaScript writes it as 9223372036854776000", warnings["Backend.Huge"]);
        // 2^53 is written as it is, so nothing is said about Small.
        Assert.DoesNotContain("Small", warnings["Backend.Power"]);
        Assert.Contains("Large (1152921504606846976) is read exactly, but JavaScript writes it as 1152921504606847000", warnings["Backend.Power"]);
        Assert.DoesNotContain("does not have", warnings["Backend.Power"]);
        Assert.Contains("a combination of flags beyond 2^53 loses precision", warnings["Backend.Bits"]);
        Assert.Contains("Top (9223372036854775807) is a number JavaScript does not have", warnings["Backend.More.AsNumber"]);
    }

    /// <summary>
    /// The premise for TypeScript, and what the generated types make of it: <c>JSON.parse</c>
    /// reads the number the server writes for <c>Big.Max</c> as another number, which is a
    /// <c>Big</c> all the same, and the members that are safe integers are exact.
    /// </summary>
    [TypeScriptFact]
    public void What_The_Server_Writes_Is_Read_As_A_Number_That_Is_Rounded()
    {
        const string Main = """
            import { Big, Bits, Exact, Huge, Power, Tiny } from "./schema";
            import type { More, Sizes } from "./schema";

            // What System.Text.Json writes (WideEnumRoundTripTests).
            const wire = '{"tiny":255,"signed":127,"small":32767,"word":65535,"plain":2147483647,"wide":4294967295,"big":9223372036854775807,"huge":18446744073709551615,"exact":9007199254740991,"fallback":18446744073709551615}';
            const sizes: Sizes = JSON.parse(wire);
            const big: Big = sizes.big;
            const huge: Huge = sizes.huge;

            // @ts-expect-error A member JavaScript has no number for is no key of the object.
            const missing = Big.Max;

            // A power of two arrives as the member it is, and is written back as another number.
            const more: More = JSON.parse('{"bits":1152921504606846977,"power":1152921504606846976,"asNumber":9223372036854775807}');
            const bits: Bits = Bits.Hi | Bits.Low;

            console.log(JSON.stringify({
                power: more.power === Power.Large,
                written: JSON.stringify({ power: Power.Large, small: Power.Small }),
                combined: more.bits === Bits.Hi,
                flags: typeof bits,
                tiny: sizes.tiny === Tiny.Max,
                exact: sizes.exact === Exact.Highest,
                safe: Big.Safe === 9007199254740991,
                big: String(big),
                huge: String(huge),
                keys: Object.keys(Big).join(","),
                missing: missing === undefined,
            }));
            """;

        var output = TypeScriptCheck.Run([.. Output.Value.Files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Main)], "main.ts");

        Assert.Equal(
            """{"power":true,"written":"{\"power\":1152921504606847000,\"small\":9007199254740992}","combined":true,"flags":"number","tiny":true,"exact":true,"safe":true,"big":"9223372036854775807","huge":"18446744073709551615","keys":"Min,Zero,Safe","missing":true}"""
                .Replace("9223372036854775807", "9223372036854776000", StringComparison.Ordinal)
                .Replace("18446744073709551615", "18446744073709552000", StringComparison.Ordinal),
            output.Trim());
    }

    /// <summary>
    /// A string enum is held by its name, so every member is there. Behind a route constraint
    /// only a number passes its number is looked up, and a number JavaScript does not have
    /// exactly is a bigint in that lookup, whose text has every digit.
    /// </summary>
    [TypeScriptFact]
    public async Task A_String_Enum_Is_Sent_By_Its_Exact_Number_Where_The_Route_Asks_For_One()
    {
        const string Script = """
            import { createSizesClient } from "./rest-client";
            import { adapter } from "./recorder";

            async function main(): Promise<void> {
                const sizes = createSizesClient(adapter);
                await sizes.byNamed("Top");
                await sizes.byNamed("Low");
                await sizes.byBig(0);
            }

            void main();
            """;
        Assert.Contains("export type Named = \"Low\" | \"Top\";", Schema);
        var requests = Integration.RecordedRequests.Record(Output.Value.Files, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.WideEnums);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} → {await backend.SendAsync(request.Method, request.Url, request.Body)}");

        Assert.Equal(
            [
                "GET /api/sizes/named/9223372036854775807 → 200 [\"ByNamed Top\"]",
                "GET /api/sizes/named/1 → 200 [\"ByNamed Low\"]",
                "GET /api/sizes/big?big=0 → 200 [\"ByBig Zero\"]",
            ],
            answers);
    }

    /// <summary>Nothing in the output needs a newer language than the rest of it: no bigint literal (TS2737 below ES2020).</summary>
    [TypeScriptFact]
    public void The_Whole_Output_Type_Checks_For_ES2019()
        => TypeScriptCheck.AssertTypeChecks(Output.Value.Files.Select(f => (f.RelativePath, f.Contents)), """{ "target": "ES2019" }""");

    [TypeScriptFact]
    public void The_Whole_Output_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Output.Value.Files.Select(f => (f.RelativePath, f.Contents)));
}
