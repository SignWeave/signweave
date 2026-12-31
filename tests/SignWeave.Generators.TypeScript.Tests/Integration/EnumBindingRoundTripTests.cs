using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #311: the TypeScript client holds an enum by its JSON name and sends the C# member name at
/// every place model binding reads it: query, query object, object inside it, path, header,
/// collection, dictionary key and value, form field, form DTO and object inside a form. This
/// holds for a member with <c>[EnumMember]</c> (which System.Text.Json does not read, so the JSON
/// name is the policy's), one with <c>[JsonStringEnumMemberName]</c>, names of the naming policy
/// and a <c>[Flags]</c> enum. An enum with a type converter of its own gets <c>SW2026</c>. What
/// the server reads is pinned by <c>EnumBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class EnumBindingRoundTripTests
{
    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, IReadOnlyList<string> Warnings)> Generated = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.EnumBinding), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "typescript",
            Config = TestConfig.WithoutValidationArm(),
        });
        var files = TypeScriptGenerator.Generate(extraction.Model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
        return (files, extraction.Diagnostics.Where(d => d.Code == "SW2026").Select(d => $"{d.Code} {d.Subject} '{d.Message.Split('\'')[1]}'").Order(StringComparer.Ordinal).ToList());
    });

    private const string Script = """
        import { createEClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function attempt(call: () => Promise<unknown>): Promise<void> {
            try { console.log("RESULT " + JSON.stringify(await call())); }
            catch (error) { console.log("RESULT " + JSON.stringify(String(error))); }
        }

        async function main(): Promise<void> {
            const e = createEClient(adapter);
            const all = { l: "low", s: "x-fast", k: "next-day", a: "read, write" } as const;
            await attempt(() => ok(e.q({ l: "low", s: "x-fast", k: "next-day", a: "read, write" })));
            await attempt(() => ok(e.q({ l: "high", s: "slow", k: "pick-up", a: 3 })));
            await attempt(() => ok(e.o(all)));
            await attempt(() => ok(e.qN({ in: all, n: 2 })));
            await attempt(() => ok(e.r("low", "x-fast", "next-day", "read, write")));
            await attempt(() => ok(e.h({ l: "low", s: "x-fast", k: "next-day", a: "read, write" })));
            await attempt(() => ok(e.l({ s: ["x-fast", "slow"], k: ["next-day", "pick-up"] })));
            await attempt(() => ok(e.d({ m: { "x-fast": "next-day", "slow": "pick-up" } })));
            await attempt(() => ok(e.f({ l: "low", s: "x-fast", k: "next-day", a: "read, write" })));
            await attempt(() => ok(e.fO({ l: "low", s: "x-fast", k: "next-day", a: "read, write" })));
            await attempt(() => ok(e.fN({ in: all, n: 1 })));
            await attempt(() => ok(e.fD({ m: { "x-fast": "next-day", "slow": "pick-up" } })));
            await attempt(() => ok(e.qShade({ h: "dark" })));
            await attempt(() => ok(e.fShade({ h: "dark" })));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Enum_Arrives_As_The_Member_That_Was_Passed_At_Every_Place()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.EnumBinding);

        var results = await ReplayedResponses.RoundTripAsync(Generated.Value.Files, Script, backend.Http);

        Assert.Equal(
            [
                """["Low Fast NextDay Read, Write"]""",
                """["High Slow PickUp Read, Write"]""",
                """["Low Fast NextDay Read, Write"]""",
                """["Low Fast NextDay Read, Write 2"]""",
                """["Low Fast NextDay Read, Write"]""",
                """["Low Fast NextDay Read, Write"]""",
                """["Fast,Slow NextDay,PickUp"]""",
                """["Fast=NextDay,Slow=PickUp"]""",
                """["Low Fast NextDay Read, Write"]""",
                """["Low Fast NextDay Read, Write"]""",
                """["Low Fast NextDay Read, Write 1"]""",
                """["Fast=NextDay,Slow=PickUp"]""",
                // The member name, which this enum's own converter does not read.
                "\"ApiError: HTTP 400\"",
                "\"ApiError: HTTP 400\"",
            ],
            results.Select(r => r.GetRawText()));
    }

    [Fact]
    public void An_Enum_Is_Typed_By_Its_Json_Names_And_A_Type_Converter_Of_Its_Own_Is_Warned_About()
    {
        var schema = Generated.Value.Files.First(f => f.RelativePath == "schema.ts").Contents;
        var client = Generated.Value.Files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("export type Level = \"low\" | \"high\";", schema, StringComparison.Ordinal);
        Assert.Contains("export type Speed = \"x-fast\" | \"slow\";", schema, StringComparison.Ordinal);
        Assert.Contains("const __LevelMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[\"low\", \"Low\"], [\"high\", \"High\"]]);", client, StringComparison.Ordinal);
        Assert.Contains("h: params?.h == null ? undefined : __ShadeMemberNames.get(params.h) ?? String(params.h),", client, StringComparison.Ordinal);
        Assert.Equal(["SW2026 E.FShade 'h'", "SW2026 E.FShade 'hs'", "SW2026 E.QShade 'h'"], Generated.Value.Warnings);
    }
}
