using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.Vue.Tests;

/// <summary>
/// #270: with the composables, whatever an action, a hub method, an event, a controller or a hub
/// is called, the client compiles (<see cref="MethodNameMatrix"/>).
/// </summary>
public sealed class MethodNameMatrixTests
{
    [TypeScriptFact]
    public void Every_Name_Compiles()
    {
        var failures = MethodNameMatrix.Failures(
            MethodNameMatrix.Cases(MethodNameMatrix.Words),
            model => VueGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }).Select(f => (f.RelativePath, f.Contents)));

        Xunit.Assert.True(failures.Count == 0, string.Join("\n", failures));
    }
}
