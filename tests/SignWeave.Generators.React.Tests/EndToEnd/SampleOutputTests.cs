using SignWeave.Tests.Shared;
using Xunit;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;

namespace SignWeave.Generators.React.Tests.EndToEnd;

/// <summary>
/// Checks on the whole output of the <c>react</c> target for each sample backend.
/// </summary>
public sealed class SampleOutputTests
{
    /// <summary>The files as the CLI generates them for the target, banner included.</summary>
    internal static IReadOnlyList<TsFile> Generate(Sample sample)
        => ReactGenerator.Generate(sample.Extract("react"), new GeneratorOptions
        {
            IrVersion = Sample.IrVersion,
            GeneratorVersion = Sample.GeneratorVersion,
        });

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void Every_File_Has_Lf_Line_Endings(string backend)
    {
        // Same input, same bytes on every OS (#161): no file may carry the platform's line ending.
        Assert.All(Generate(Sample.Named(backend)), file => Assert.DoesNotContain("\r", file.Contents, StringComparison.Ordinal));
    }

    [TypeScriptTheory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Output_Type_Checks(string backend)
        => TypeScriptCheck.AssertTypeChecks(Generate(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));

    [TypeScriptFact]
    public void A_Consumer_Of_The_Adapter_Contract_The_Options_And_FileResponse_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(
            [.. Generate(Sample.Backend).Select(file => (file.RelativePath, file.Contents)), ("consumer.ts", AdapterContractCheck.Consumer), ("consumer-react.ts", AdapterContractCheck.ReactConsumer)]);

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public Task The_Hooks_Match_Their_Snapshots(string backend)
        => Snapshots.MatchFilesAsync(backend, Generate(Sample.Named(backend)).Where(IsHook).Select(file => (file.RelativePath, file.Contents)));

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void The_Other_Files_Are_Those_Of_The_TypeScript_Target(string backend)
    {
        // Their snapshots live with the TypeScript generator's tests. Here it is enough that
        // the react target passes them on byte for byte.
        var sample = Sample.Named(backend);
        var typescript = TypeScript.TypeScriptGenerator.Generate(sample.Extract("typescript"), new TypeScript.GeneratorOptions
        {
            IrVersion = Sample.IrVersion,
            GeneratorVersion = Sample.GeneratorVersion,
        });

        Assert.Equal(
            typescript.Select(file => (file.RelativePath, file.Contents)),
            Generate(sample).Where(file => !IsHook(file)).Select(file => (file.RelativePath, file.Contents)));
    }

    /// <summary>The target with <c>restWrappers: false</c> (#201).</summary>
    private static IReadOnlyList<TsFile> GenerateWithoutRestWrappers(Sample sample)
        => ReactGenerator.Generate(sample.Extract("react"), new GeneratorOptions
        {
            IrVersion = Sample.IrVersion,
            GeneratorVersion = Sample.GeneratorVersion,
            RestWrappers = false,
        });

    [Theory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void Without_Rest_Wrappers_Only_The_Rest_Wrappers_Are_Missing(string backend)
    {
        var sample = Sample.Named(backend);
        var all = Generate(sample);
        // The entry point's hook (#88) is no REST wrapper and stays.
        var restWrappers = all.Where(file => IsHook(file) && file.RelativePath.EndsWith("Client.ts", StringComparison.Ordinal)
            && file.RelativePath != $"hooks/use{backend}Client.ts").ToList();
        Assert.NotEmpty(restWrappers);

        var without = GenerateWithoutRestWrappers(sample);

        Assert.Equal(all.Except(restWrappers), without);
        Assert.Contains(without, file => IsHook(file) && file.RelativePath.EndsWith("Hub.ts", StringComparison.Ordinal));
    }

    [TypeScriptTheory]
    [InlineData("SampleBackend")]
    [InlineData("SampleAuthBackend")]
    public void Without_Rest_Wrappers_The_Output_Type_Checks(string backend)
        => TypeScriptCheck.AssertTypeChecks(GenerateWithoutRestWrappers(Sample.Named(backend)).Select(file => (file.RelativePath, file.Contents)));

    private static bool IsHook(TsFile file) => file.RelativePath.StartsWith("hooks/", StringComparison.Ordinal);
}
