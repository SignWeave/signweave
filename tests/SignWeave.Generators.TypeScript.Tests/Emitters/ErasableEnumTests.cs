using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #211: an enum the server writes as a number is a const object with the member names and a
/// type of its numbers, which is erasable syntax, where it used to be a <c>const enum</c>.
/// </summary>
public sealed class ErasableEnumTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var compilation = SourceCompilation.Build("""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace MyApp;

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers();
            }

            /// <summary>How urgent a job is.</summary>
            public enum Priority { Low, High }

            [Flags] public enum Access { None = 0, Read = 1, Write = 2, All = Read | Write }

            public enum Level { Off = 0, None = 0, On = 1 }

            public enum Offset { Before = -1, At = 0, After = 1 }

            public sealed record Job(string Name, Priority Priority, Access Access, Level Level, Offset Offset, List<Priority> History);

            [ApiController, Route("jobs")]
            public sealed class JobsController : ControllerBase
            {
                [HttpPost] public ActionResult<Job> Create(Job job) => default!;
                [HttpGet("p/{priority}")] public ActionResult<Job> ByPriority(Priority priority) => default!;
                [HttpGet("n/{priority:int}")] public ActionResult<Job> ByNumber(Priority priority) => default!;
                [HttpGet("a/{priority:alpha}")] public ActionResult<Job> ByName(Priority priority) => default!;
                [HttpGet] public ActionResult<Job> Find([FromQuery] Access access, [FromQuery] Offset offset = Offset.At, [FromQuery] Priority[]? any = null) => default!;
                [HttpPost("form")] public ActionResult<Job> Form([FromForm] Level level) => default!;
            }
            """);
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string Schema => Files.Value.First(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void An_Integer_Enum_Is_A_Const_Object_And_The_Type_Of_Its_Values()
    {
        Assert.Contains(
            "/** How urgent a job is. */\nexport const Priority = {\n    Low: 0,\n    High: 1,\n} as const;\n"
            + "/** How urgent a job is. */\nexport type Priority = (typeof Priority)[keyof typeof Priority];\n",
            Schema);
        Assert.DoesNotContain("enum ", Schema);
    }

    [Fact]
    public void Members_With_One_Value_Are_Both_Names_Of_It()
        => Assert.Contains("export const Level = {\n    Off: 0,\n    None: 0,\n    On: 1,\n} as const;\n", Schema);

    [Fact]
    public void A_Negative_Value_Is_Written_As_It_Is()
        => Assert.Contains("export const Offset = {\n    Before: -1,\n    At: 0,\n    After: 1,\n} as const;\n", Schema);

    [Fact]
    public void A_Flags_Enum_Is_Typed_As_A_Number_Because_A_Combination_Is_No_Member()
    {
        Assert.Contains("export const Access = {\n    None: 0,\n    Read: 1,\n    Write: 2,\n    All: 3,\n} as const;\n", Schema);
        Assert.Contains("export type Access = number;\n", Schema);
    }

    private const string Consumer = """
        import { Access, Level, Offset, Priority } from "./schema";
        import type { Job } from "./schema";
        import { createJobsClient } from "./rest-client";
        import { ok, type HttpAdapter } from "./runtime/http-adapter";

        // The members are values, the name is a type, as with an enum.
        export const low: Priority = Priority.Low;
        export const both: Access = Access.Read | Access.Write;
        export const none: Level = Level.None;
        export const before: Offset = Offset.Before;

        // The type is the union of the numbers: a switch over the members is exhaustive.
        export function label(priority: Priority): string {
            switch (priority) {
                case Priority.Low: return "low";
                case Priority.High: return "high";
            }
        }

        // @ts-expect-error A number that is no member is no Priority.
        export const wrong: Priority = 7;

        export const job: Job = { name: "a", priority: Priority.High, access: both, level: Level.On, offset: -1, history: [0, Priority.High] };

        export async function send(adapter: HttpAdapter): Promise<Job> {
            const client = createJobsClient(adapter);
            await client.byPriority(Priority.High);
            await client.byNumber(1);
            await client.byName(job.priority);
            await client.form({ level: Level.Off });
            return ok(client.find(Access.All, Offset.After, [Priority.Low]));
        }
        """;

    /// <summary>
    /// The whole output and a caller compile under the options that refuse a <c>const enum</c> or
    /// treat it differently per file: <c>erasableSyntaxOnly</c> (Node's type stripping),
    /// <c>isolatedModules</c> and <c>verbatimModuleSyntax</c> (Vite, esbuild).
    /// </summary>
    [TypeScriptFact]
    public void The_Whole_Output_Type_Checks_As_Erasable_Syntax_In_Isolated_Modules()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("consumer.ts", Consumer)],
            """{ "erasableSyntaxOnly": true, "verbatimModuleSyntax": true, "isolatedModules": true }""");

    [TypeScriptFact]
    public void The_Members_Are_There_At_Run_Time_And_Are_Sent_As_Model_Binding_Reads_Them()
    {
        const string Main = """
            import { Access, Priority } from "./schema";
            import { createJobsClient } from "./rest-client";
            import type { HttpAdapter } from "./runtime/http-adapter";

            const sent: string[] = [];
            const adapter: HttpAdapter = {
                request: async (request) => {
                    sent.push(request.path + " " + JSON.stringify(request.query ?? {}));
                    return new Response("{}", { status: 200 });
                },
            };

            async function main(): Promise<void> {
                const client = createJobsClient(adapter);
                await client.byPriority(Priority.High);
                await client.byNumber(Priority.High);
                await client.byName(Priority.High);
                await client.find(Access.Read | Access.Write);
                console.log(JSON.stringify({ priority: Priority, sent }));
            }

            void main();
            """;

        var output = TypeScriptCheck.Run([.. Files.Value.Select(f => (f.RelativePath, f.Contents)), ("main.ts", Main)], "main.ts");

        Assert.Equal(
            """{"priority":{"Low":0,"High":1},"sent":["/jobs/p/1 {}","/jobs/n/1 {}","/jobs/a/High {}","/jobs {\"access\":\"3\"}"]}""",
            output);
    }
}
