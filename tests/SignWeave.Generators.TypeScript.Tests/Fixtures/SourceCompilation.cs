using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SignWeave.Generators.TypeScript.Tests.Fixtures;

/// <summary>
/// Compiles an inline C# backend snippet against the same reference set as
/// <see cref="SampleBackendCompilation"/>, for extraction-to-emission tests that need a
/// source shape the sample backend doesn't have.
/// </summary>
internal static class SourceCompilation
{
    public static CSharpCompilation Build(string source)
        => CSharpCompilation.Create(
            "TestAssembly",
            [CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp12))],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
}
