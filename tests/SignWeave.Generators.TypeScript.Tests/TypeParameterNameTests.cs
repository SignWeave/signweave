using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests;

/// <summary>
/// #243: a type parameter TypeScript cannot call as the backend does gets one more trailing
/// underscore, by a rule that depends on the name only, so no two type parameters of one type
/// get the same identifier.
/// </summary>
public sealed class TypeParameterNameTests
{
    [Theory]
    [InlineData("T", "T")]
    [InlineData("TItem", "TItem")]
    [InlineData("in", "in_")]
    [InlineData("in_", "in__")]
    [InlineData("in__", "in___")]
    [InlineData("string", "string_")]
    [InlineData("keyof", "keyof_")]
    [InlineData("let", "let_")]
    [InlineData("_", "_")]
    [InlineData("type", "type")]
    public void A_Type_Parameter_Is_Renamed_Only_Where_TypeScript_Refuses_Its_Name(string name, string expected)
        => Assert.Equal(expected, TsSyntax.TypeParameter(name));

    [TypeScriptFact]
    public void Type_Parameters_Called_Like_Each_Other_With_Underscores_Compile()
    {
        const string Source = """
            namespace Test.Contracts { public sealed record Pair<@in, in_, @string>(@in A, in_ B, @string C); }
            namespace Test.Api
            {
                [Microsoft.AspNetCore.Mvc.ApiController, Microsoft.AspNetCore.Mvc.Route("api/pairs")]
                public sealed class PairsController : Microsoft.AspNetCore.Mvc.ControllerBase
                {
                    [Microsoft.AspNetCore.Mvc.HttpGet] public Test.Contracts.Pair<int, string, bool> Get() => throw null!;
                }
            }
            """;
        var files = Integration.RecordedRequests.Generate(SignWeave.Tests.Backends.InlineBackend.Compile(Source));

        Assert.Contains("export interface Pair<in_, in__, string_> {\n    A: in_;\n    B: in__;\n    C: string_;\n}\n", files.Single(f => f.RelativePath == "schema.ts").Contents, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)));
    }
}
