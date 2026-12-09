using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #378: an enum without members. It has no name and no number of its own, so a union of its
/// names was no type at all (<c>export type Empty = ;</c>) and broke the whole schema. The server
/// writes a value no name stands for as its number, so the type is <c>number</c>, written by name
/// or by number.
/// </summary>
public sealed class EmptyEnumTests
{
    private static IReadOnlyList<EmittedFile> Generate(bool byName)
    {
        var converters = byName
            ? ".AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()))"
            : "";
        var source = $$"""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Quay;

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers(){{converters}};
            }

            /// <summary>Nothing yet.</summary>
            public enum Empty { }

            public enum Tide { Low, High }

            public sealed record Dock(string Name, Empty Empty, Empty? Maybe, Tide Tide);

            [ApiController, Route("docks")]
            public sealed class DocksController : ControllerBase
            {
                [HttpPost] public ActionResult<Dock> Create(Dock dock) => default!;
            }
            """;
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Quay",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string SchemaOf(IReadOnlyList<EmittedFile> files)
        => files.First(f => f.RelativePath == "schema.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_Enum_Without_Members_Is_A_Number(bool byName)
    {
        var schema = SchemaOf(Generate(byName));

        Assert.Contains(
            "/** Nothing yet. */\nexport const Empty = {\n} as const;\n"
            + "/** Nothing yet. The enum has no members: a value is a number. */\nexport type Empty = number;\n",
            schema);
        Assert.DoesNotContain("= ;", schema);
    }

    [TypeScriptTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_Output_Type_Checks_And_A_Number_Is_A_Value_Of_It(bool byName)
    {
        const string Main = """
            import type { Dock, Empty } from "./schema";
            import { Empty as EmptyValues } from "./schema";

            const none: Empty = 0;
            export const dock: Pick<Dock, "empty" | "maybe"> = { empty: none, maybe: null };
            export const names: string[] = Object.keys(EmptyValues);
            """;
        TypeScriptCheck.AssertTypeChecks([.. Generate(byName).Select(f => (f.RelativePath, f.Contents)), ("main.ts", Main)]);
    }
}
