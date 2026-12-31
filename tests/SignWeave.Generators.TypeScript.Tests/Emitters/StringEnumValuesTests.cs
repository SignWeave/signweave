using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #370: an enum the server writes by name has its values at run time as well, a const object of
/// its wire names under the member names, as an integer enum has its numbers (#211). The type of
/// the same name stays the union of the wire names.
/// </summary>
public sealed class StringEnumValuesTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => Generate(Backend));

    private const string Backend = """
        using System;
        using System.Collections.Generic;
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace Quay;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));
                services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
            }
        }

        /// <summary>How high the water stands.</summary>
        public enum Tide
        {
            Low,
            /// <summary>Between the two.</summary>
            MidWater,
            High,
        }

        public enum Berth
        {
            [JsonStringEnumMemberName("north-1")] North,
            [JsonStringEnumMemberName("South Pier")] South,
            [JsonStringEnumMemberName("proto")] __proto__,
        }

        [Flags] public enum Access { None = 0, Read = 1, MayWrite = 2 }

        public enum Swell { Calm, calm }

        [ClientExclude] public enum Hidden { A, B }

        public enum Lantern { Lit, Dark }

        public sealed record Dock(string Name, Tide Tide, Tide? Next, Berth Berth, Access Access, Swell Swell, List<Tide> History);

        [ApiController, Route("docks")]
        public sealed class DocksController : ControllerBase
        {
            [HttpPost] public ActionResult<Dock> Create(Dock dock) => default!;
            [HttpGet("{tide}")] public ActionResult<Dock> ByTide(Tide tide, [FromQuery] Berth? berth = null) => default!;
        }

        public sealed class LanternHub : Hub
        {
            public Task<Lantern> Toggle(Lantern lantern) => Task.FromResult(lantern);
        }
        """;

    private static IReadOnlyList<EmittedFile> Generate(string source)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Quay",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Schema => SchemaOf(Files.Value);

    private static string SchemaOf(IReadOnlyList<EmittedFile> files)
        => files.First(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void A_String_Enum_Is_A_Const_Object_Of_Its_Wire_Names_And_The_Union_It_Was()
        => Assert.Contains(
            "/** How high the water stands. */\nexport const Tide = {\n    Low: \"low\",\n    /** Between the two. */\n    MidWater: \"mid_water\",\n    High: \"high\",\n} as const;\n"
            + "/**\n * How high the water stands.\n * - `\"mid_water\"`: Between the two.\n */\nexport type Tide = \"low\" | \"mid_water\" | \"high\";\n",
            Schema);

    [Fact]
    public void Explicit_Names_Are_The_Values_And_A_Member_Called_Proto_Is_A_Property()
        => Assert.Contains(
            "export const Berth = {\n    North: \"north-1\",\n    South: \"South Pier\",\n    [\"__proto__\"]: \"proto\",\n} as const;\n"
            + "export type Berth = \"north-1\" | \"South Pier\" | \"proto\";\n",
            Schema);

    [Fact]
    public void Two_Members_With_One_Wire_Name_Are_Two_Keys_Of_It()
        => Assert.Contains("export const Swell = {\n    Calm: \"calm\",\n    calm: \"calm\",\n} as const;\n", Schema);

    [Fact]
    public void A_Flags_Enum_Has_The_Names_Of_Its_Members_And_Stays_Typed_As_Any_Combination()
    {
        Assert.Contains(
            "/** The names of the members. A value is the names of the members that are set, joined by \", \", or a number. */\n"
            + "export const Access = {\n    None: \"none\",\n    Read: \"read\",\n    MayWrite: \"may_write\",\n} as const;\n",
            Schema);
        Assert.Contains("export type Access = string | number;\n", Schema);
    }

    [Fact]
    public void An_Enum_Only_Hubs_Use_Has_The_Hubs_Names()
        => Assert.Contains("export const Lantern = {\n    Lit: \"lit\",\n    Dark: \"dark\",\n} as const;\nexport type Lantern = \"lit\" | \"dark\";\n", Schema);

    [Fact]
    public void An_Excluded_Enum_Has_No_Values()
        => Assert.DoesNotContain("Hidden", Schema);

    [Fact]
    public void A_String_Enum_Called_Eval_Keeps_The_Type_Alone()
    {
        var schema = SchemaOf(Generate("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Quay;

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers();
            }

            [JsonConverter(typeof(JsonStringEnumConverter))] public enum eval { A, B }
            [JsonConverter(typeof(JsonStringEnumConverter))] public enum arguments { C }

            [ApiController, Route("x")]
            public sealed class XController : ControllerBase
            {
                [HttpGet] public ActionResult<eval> Get(arguments a) => default!;
            }
            """));

        Assert.Contains("export type eval = \"A\" | \"B\";\n", schema);
        Assert.Contains("export type arguments = \"C\";\n", schema);
        Assert.DoesNotContain("export const", schema);
    }

    [Fact]
    public void The_Output_Is_The_Same_Every_Time()
        => Assert.Equal(Schema, SchemaOf(Generate(Backend)));

    private const string Consumer = """
        import { Access, Berth, Lantern, Swell, Tide } from "./schema";
        import type { Dock } from "./schema";
        import { createDocksClient } from "./rest-client";
        import { ok, type HttpAdapter } from "./runtime/http-adapter";

        type Equal<A, B> = (<T>() => T extends A ? 1 : 2) extends (<T>() => T extends B ? 1 : 2) ? true : false;
        function same<T extends true>(): T | undefined { return undefined; }

        // The values at run time, typed as the enum, not as string.
        export const tides = Object.values(Tide);
        export const tidesAreTides = same<Equal<typeof tides, Tide[]>>();
        export const berths = Object.values(Berth);
        export const berthsAreBerths = same<Equal<typeof berths, Berth[]>>();
        export const lanterns: readonly Lantern[] = Object.values(Lantern);
        export const swells: Swell[] = Object.values(Swell);

        // A member is a value of the type, as with an integer enum.
        export const low: Tide = Tide.Low;
        export const proto: Berth = Berth.__proto__;

        // @ts-expect-error The C# name is no wire name.
        export const wrong: Tide = "Low";

        export function isTide(value: string): value is Tide {
            return (Object.values(Tide) as string[]).includes(value);
        }

        export function label(tide: Tide): string {
            switch (tide) {
                case Tide.Low: return "low";
                case Tide.MidWater: return "mid";
                case Tide.High: return "high";
            }
        }

        export const dock: Dock = {
            name: "a",
            tide: Tide.High,
            next: null,
            berth: Berth.South,
            access: [Access.Read, Access.MayWrite].join(", "),
            swell: Swell.calm,
            history: [Tide.Low, "high"],
        };

        export async function send(adapter: HttpAdapter): Promise<Dock> {
            const client = createDocksClient(adapter);
            await client.create(dock);
            return ok(client.byTide(Tide.MidWater, { berth: Berth.North }));
        }
        """;

    /// <summary>
    /// The whole output and a caller compile where an integer enum's object does: under
    /// <c>erasableSyntaxOnly</c>, <c>isolatedModules</c> and <c>verbatimModuleSyntax</c>.
    /// </summary>
    [TypeScriptFact]
    public void The_Whole_Output_And_A_Caller_Type_Check_As_Erasable_Syntax_In_Isolated_Modules()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)],
            """{ "erasableSyntaxOnly": true, "verbatimModuleSyntax": true, "isolatedModules": true }""");

    /// <summary>
    /// What breaks (the CHANGELOG's BREAKING entry): values kept by hand under the enum's name next
    /// to an import of its type conflict with the generated value now, TS2440, which
    /// <c>import type</c> does not prevent. The two ways out the entry names compile.
    /// </summary>
    [TypeScriptFact]
    public void Values_Kept_By_Hand_Under_The_Enums_Name_Conflict_And_The_Ways_Out_Compile()
    {
        (string Folder, string Case)[] cases =
        [
            ("by-hand", """
                import type { Tide } from "./schema";
                const Tide = ["low", "mid_water", "high"] as const;
                export const first: Tide = Tide[0];
                """),
            ("generated", """
                import { Tide } from "./schema";
                export const first: Tide = Object.values(Tide)[0] ?? Tide.Low;
                """),
            ("aliased", """
                import type { Tide as TideType } from "./schema";
                const Tide = ["low", "mid_water", "high"] as const;
                export const first: TideType = Tide[0];
                """),
        ];
        var folders = cases.SelectMany(c => Files.Value
            .Select(f => ($"{c.Folder}/{f.RelativePath}", f.Contents))
            .Append(($"{c.Folder}/case.ts", c.Case)));

        var failing = TypeScriptCheck.FailingFolders(folders);

        Assert.Equal(["by-hand"], failing.Keys);
        Assert.StartsWith("case.ts: TS2440 Import declaration conflicts with local declaration of 'Tide'.", failing["by-hand"], StringComparison.Ordinal);
    }

    [ESLintFact]
    public void The_Whole_Output_Passes_ESLint()
        => TypeScriptCheck.AssertPassesESLint(Files.Value.Select(f => (f.RelativePath, f.Contents)));

    [TypeScriptFact]
    public void The_Values_Are_There_At_Run_Time_And_Are_Sent_As_The_Server_Reads_Them()
    {
        const string Main = """
            import { Access, Berth, Lantern, Swell, Tide } from "./schema";
            import { createDocksClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            const sent: string[] = [];
            const adapter: HttpAdapter = {
                request: async (request) => {
                    sent.push(request.path + " " + JSON.stringify(request.query ?? {}) + " " + (typeof request.body === "string" ? request.body : ""));
                    return new Response("{}", { status: 200, headers: { "Content-Type": "application/json" } });
                },
            };

            async function main(): Promise<void> {
                const client = createDocksClient(adapter);
                await client.create({ name: "a", tide: Tide.MidWater, next: null, berth: Berth.__proto__, access: Access.Read, swell: Swell.Calm, history: [] });
                await client.byTide(Tide.MidWater, { berth: Berth.South });
                console.log(JSON.stringify({
                    tide: Object.values(Tide), berth: Object.values(Berth), berthKeys: Object.keys(Berth),
                    access: Object.values(Access), lantern: Object.values(Lantern), swell: Object.values(Swell), sent,
                }));
            }

            void main();
            """;

        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Main)], "main.ts");

        Assert.Equal(
            """{"tide":["low","mid_water","high"],"berth":["north-1","South Pier","proto"],"berthKeys":["North","South","__proto__"],"access":["none","read","may_write"],"lantern":["lit","dark"],"swell":["calm","calm"],"sent":["/docks {} {\"name\":\"a\",\"tide\":\"mid_water\",\"next\":null,\"berth\":\"proto\",\"access\":\"read\",\"swell\":\"calm\",\"history\":[]}","/docks/MidWater {\"berth\":\"South\"} "]}""",
            output);
    }
}
