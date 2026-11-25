using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #243: with the composables, a type's name is refused exactly where the client would not
/// compile, also for the names of globals the generated code uses (<see cref="TypeNameMatrix"/>).
/// </summary>
public sealed class TypeNameMatrixTests
{
    [TypeScriptFact]
    public void A_Name_Is_Refused_Exactly_Where_The_Client_Would_Not_Compile()
    {
        var disagreements = TypeNameMatrix.Disagreements(
            TypeNameMatrix.Cases([.. TypeNameMatrix.Globals, "readonly", "class", "string"]),
            model => VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }).Select(f => (f.RelativePath, f.Contents)));

        Xunit.Assert.True(disagreements.Count == 0, string.Join("\n", disagreements));
    }
}
