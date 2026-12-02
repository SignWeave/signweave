using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Config;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// ADR 0033: the awkward types of <c>ShapeEcho.cs</c> (the backend of the .NET tests'
/// <c>ShapeConsistencyTests</c>, embedded here), each with an action that takes one and answers
/// it. Under every ignore condition a value that was received is assignable to the parameter of
/// the same type, with one exception that is the backend's own: a member it requires explicitly
/// and leaves out when it writes.
/// </summary>
public sealed class ShapeEchoTypeCheckTests
{
    private static IReadOnlyList<EmittedFile> Generate(string condition)
    {
        // The usings an SDK project adds implicitly; the controller's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(ShapeEchoTypeCheckTests).Assembly.GetManifestResourceStream("ShapeEcho.cs")
            ?? throw new InvalidOperationException("The embedded resource ShapeEcho.cs is missing.");
        using var reader = new StreamReader(stream);

        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "ShapeEcho",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        // The backend takes its condition as an argument, which detection cannot read.
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "ShapeEcho",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(ConfigLoader.Parse($"serialization:\n  rest:\n    defaultIgnoreCondition: {condition}\n")),
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    /// <summary>Every action, called with what the same action answered.</summary>
    /// <param name="expectError">
    /// The marker in front of the calls whose type has a member the backend requires explicitly
    /// and may leave out: <c>// @ts-expect-error</c> where that makes the call an error.
    /// </param>
    private static string Usage(string expectError) => $$"""
        import type { ShapesClient } from "./rest-client";
        import { ok } from "./runtime/http-adapter";

        export async function roundTrip(client: ShapesClient): Promise<void> {
            await client.product(await ok(client.product({ id: "i", name: "n" })));
            await client.tag(await ok(client.tag({ label: "l" })));
            await client.fixedTag(await ok(client.fixedTag({ weight: 1 })));
            await client.memo(await ok(client.memo({ name: "n", text: null })));
            await client.tally(await ok(client.tally({ count: 1, flag: true, limit: null, token: "t", note: null })));
            await client.legacy(await ok(client.legacy({ name: "n", next: { name: "m", next: null as never, number: 0 }, number: 1 })));
            await client.conditional(await ok(client.conditional({})));
            await client.figure(await ok(client.figure({ kind: "circle", label: "c", radius: 1, hint: null })));
            await client.figure(await ok(client.figure({ kind: "square", label: "s", side: 1 })));

            // The required modifier, [JsonRequired] and [Required] on a nullable member; the
            // required payload of an envelope, whose type is a type parameter.
            {{expectError}}
            await client.strict(await ok(client.strict({ key: null, code: null, mark: "m" })));
            {{expectError}}
            await client.number(await ok(client.number({ payload: 1 })));
            {{expectError}}
            await client.text(await ok(client.text({ payload: "p" })));
            {{expectError}}
            await client.wrapped(await ok(client.wrapped({ payload: { name: "n", text: null } })));
        }
        """;

    [TypeScriptFact]
    public void Without_An_Ignore_Condition_Every_Type_Goes_Back_As_It_Came()
        => TypeScriptCheck.AssertTypeChecks(Generate("never").Select(f => (f.RelativePath, f.Contents)).Append(("usage.ts", Usage(""))));

    [TypeScriptTheory]
    [InlineData("whenWritingNull")]
    [InlineData("whenWritingDefault")]
    public void Under_An_Ignore_Condition_Every_Type_Goes_Back_As_It_Came_But_For_An_Explicitly_Required_Member(string condition)
        => TypeScriptCheck.AssertTypeChecks(Generate(condition).Select(f => (f.RelativePath, f.Contents)).Append(("usage.ts", Usage("// @ts-expect-error"))));

    [Theory]
    // Always: a computed member (Product.display, Circle.area and with it the union), a member
    // the derived type does not read (FixedTag.label) and one that is not read (Conditional.notRead).
    // Without a condition also what a request may leave out and the server always writes: a
    // nullable member (Strict.free) and one with an initializer (Tally.size).
    [InlineData("never", "CircleInput ConditionalInput FigureInput FixedTagInput ProductInput StrictInput TallyInput")]
    // The nullable members are left out by the server too; an explicitly required one that it
    // leaves out is new (Envelope.payload, Strict.key), and Tally.size is still always written.
    [InlineData("whenWritingNull", "CircleInput ConditionalInput EnvelopeInput FigureInput FixedTagInput ProductInput StrictInput TallyInput")]
    // Now the server leaves out Tally.size as well, and the tally has one shape.
    [InlineData("whenWritingDefault", "CircleInput ConditionalInput EnvelopeInput FigureInput FixedTagInput ProductInput StrictInput")]
    public void An_Input_Type_Is_Left_Only_For_A_Real_Difference(string condition, string expected)
    {
        var schema = Generate(condition).Single(f => f.RelativePath == "schema.ts").Contents;
        var inputs = System.Text.RegularExpressions.Regex.Matches(schema, @"export (?:interface|type) (\w+Input)\b").Select(m => m.Groups[1].Value);

        Assert.Equal(expected, string.Join(" ", inputs.Order(StringComparer.Ordinal)));

        // The types the review found a needless twin for: a positional record with a nullable
        // member, a type without nullable annotations, a base nothing names.
        Assert.DoesNotContain("MemoInput", schema);
        Assert.DoesNotContain("LegacyInput", schema);
        Assert.DoesNotContain("Entity", schema);
    }
}
