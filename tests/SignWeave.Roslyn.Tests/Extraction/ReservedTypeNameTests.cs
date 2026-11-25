using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #243: a type the TypeScript family would emit under a name TypeScript does not allow for it
/// (<c>class</c>, <c>let</c>, <c>string</c>; <c>eval</c> for an enum whose names are a
/// <c>const</c>) fails extraction for that family, with the hint to <c>[ClientRename]</c>, as an
/// emitted name that clashes does. The .NET client writes such a name with its <c>@</c> (#235).
/// </summary>
public sealed class ReservedTypeNameTests
{
    private const string Hint = "[ClientRename(\"…\")] (optionally scoped with Targets = …), or an entry in the target's renames in signweave.yaml.";

    [Theory]
    [InlineData("typescript", "@class", "a word TypeScript reserves")]
    [InlineData("vue", "let", "a word TypeScript reserves")]
    [InlineData("react", "await", "a word TypeScript reserves")]
    [InlineData("typescript", "@string", "the name of a type TypeScript has built in")]
    [InlineData("default", "@object", "the name of a type TypeScript has built in")]
    public void A_Record_Named_Like_A_Word_TypeScript_Reserves_For_Types_Fails(string target, string name, string why)
    {
        var bare = name.TrimStart('@');
        var compilation = CompilationFixture.Build(Backend($"public sealed record {name}(string Code);", name));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, target));

        Assert.Equal(
            $"Type name collision for target '{target}': 'Test.Contracts.{bare}' would be emitted as '{bare}', which is {why}. Rename it with " + Hint,
            ex.Message);
    }

    [Fact]
    public void An_Integer_Enum_Is_A_Const_Too_And_Cannot_Be_Called_Eval_Or_Arguments()
    {
        var compilation = CompilationFixture.Build(Backend("public enum eval { A, B }", "eval"));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));

        Assert.Contains("'Test.Contracts.eval' would be emitted as 'eval', which is a name strict mode gives no const. Rename it with", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("public sealed record eval(string Code);")]
    [InlineData("[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))] public enum eval { A, B }")]
    public void A_Type_That_Is_No_Const_Can_Be_Called_Eval(string declaration)
    {
        var compilation = CompilationFixture.Build(Backend(declaration, "eval"));

        Assert.Contains(Extract(compilation, "typescript").Types, t => t.Name == "eval");
    }

    [Fact]
    public void A_Rename_For_The_TypeScript_Targets_Resolves_It()
    {
        var compilation = CompilationFixture.Build(Backend("""[SignWeave.ClientRename("Klass", Targets = new[] { "typescript" })] public sealed record @class(string Code);""", "@class"));

        Assert.Contains(Extract(compilation, "typescript").Types, t => t.Name == "Klass");
        Assert.Contains(Extract(compilation, "dotnet").Types, t => t.Name == "class");
    }

    [Fact]
    public void Words_A_Type_Can_Have_In_TypeScript_Pass()
    {
        // Contextual words that name a type wherever a type stands (TypeNameMatrixTests asks tsc).
        var compilation = CompilationFixture.Build(Backend("public sealed record type(string Code); public sealed record of(type Type, intrinsic Intrinsic); public sealed record intrinsic(int Id);", "of"));

        Assert.Equal(["intrinsic", "of", "type"], Extract(compilation, "typescript").Types.Select(t => t.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("@readonly")]
    [InlineData("keyof")]
    [InlineData("unique")]
    [InlineData("infer")]
    public void A_Type_Operator_Is_Refused(string name)
    {
        var compilation = CompilationFixture.Build(Backend($"public sealed record {name}(string Code);", name));

        var ex = Assert.Throws<ExtractionException>(() => Extract(compilation, "typescript"));

        Assert.Contains("which is a word TypeScript reads as a type operator where a type is named", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@class", "Class")]
    [InlineData("@string", "String")]
    [InlineData("@enum", "Enum")]
    [InlineData("let", "Let")]
    public void The_Rename_The_Refusal_Suggests_Is_Applied(string name, string renamed)
    {
        // A type's name is not lowered, so "Class" is no keyword for a type (only for a method).
        var compilation = CompilationFixture.Build(Backend($"[SignWeave.ClientRename(\"{renamed}\")] public sealed record {name}(string Code);", name));

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });

        Assert.Contains(result.Model.Types, t => t.Name == renamed);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4005");
    }

    private static string Backend(string declaration, string returned) => $$"""
        using Microsoft.AspNetCore.Mvc;

        namespace Test.Contracts
        {
            {{declaration}}
        }

        namespace Test.Api
        {
            [ApiController, Route("api/things")]
            public sealed class ThingsController : ControllerBase
            {
                [HttpGet] public ActionResult<Test.Contracts.{{returned}}> Get() => throw null!;
            }
        }
        """;

    private static SignWeave.Core.IR.Model Extract(Microsoft.CodeAnalysis.Compilation compilation, string target)
        => SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
}
