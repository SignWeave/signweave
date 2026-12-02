using SignWeave.Core.IR;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #243: the generator refuses a type's name exactly where the plain TypeScript client, its REST
/// client and its hub client, would not compile (<see cref="TypeNameMatrix"/>).
/// </summary>
public sealed class TypeNameMatrixTests
{
    private static IEnumerable<(string, string)> Plain(Model model)
        => TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }).Select(f => (f.RelativePath, f.Contents));

    [TypeScriptFact]
    public void A_Name_Is_Refused_Exactly_Where_The_Client_Would_Not_Compile()
    {
        var disagreements = TypeNameMatrix.Disagreements(TypeNameMatrix.Cases([.. TypeNameMatrix.Keywords, .. TypeNameMatrix.Globals]), Plain);

        Assert.True(disagreements.Count == 0, string.Join("\n", disagreements));
    }

    [TypeScriptFact]
    public void Every_Refused_Word_Capitalised_Is_A_Name_That_Compiles()
    {
        // The hint of the refusal: [ClientRename] with another name, such as "Class" for "class".
        var refused = TypeNameMatrix.Cases(TypeNameMatrix.Keywords).Where(c => TypeNameMatrix.Refused(c.Model)).Select(c => c.Case.Split('-', 2)[1]).Distinct();
        var capitalised = refused.Select(w => char.ToUpperInvariant(w[0]) + w[1..]).ToList();

        Assert.NotEmpty(capitalised);
        var disagreements = TypeNameMatrix.Disagreements(TypeNameMatrix.Cases(capitalised), Plain);
        Assert.True(disagreements.Count == 0, string.Join("\n", disagreements));
        Assert.DoesNotContain(TypeNameMatrix.Cases(capitalised), c => TypeNameMatrix.Refused(c.Model));
    }

    [Fact]
    public void A_Type_Named_Like_A_Global_The_Client_Uses_Is_Imported_Under_An_Alias()
    {
        var files = Plain(TypeNameMatrix.Renamed("Backend.Zr", "Promise")).ToDictionary(f => f.Item1, f => f.Item2);

        Assert.Matches("import type \\{ [^}]*\\bPromise as \\$Promise\\b[^}]* \\} from \"./schema\";", files["rest-client.ts"]);
        Assert.Contains("r(body: $Promise, options?: RequestOptions): Promise<ApiResponse<200, $Promise> | UnexpectedResponse>;", files["rest-client.ts"], StringComparison.Ordinal);
        Assert.Contains("echo(r: $Promise, i: Zi, s: Zs): Promise<$Promise>;", files["hub-client.ts"], StringComparison.Ordinal);
        Assert.Contains("export interface Promise {", files["schema.ts"], StringComparison.Ordinal);

        // The interface of an arm, which rest-client.ts imports from the runtime (#292), the same way.
        var arm = Plain(TypeNameMatrix.Renamed("Backend.Zr", "ApiResponse")).ToDictionary(f => f.Item1, f => f.Item2)["rest-client.ts"];
        Assert.Matches("import type \\{ [^}]*\\bApiResponse as \\$ApiResponse\\b[^}]* \\} from \"./schema\";", arm);
        Assert.Contains("r(body: $ApiResponse, options?: RequestOptions): Promise<ApiResponse<200, $ApiResponse> | UnexpectedResponse>;", arm, StringComparison.Ordinal);
    }
}
