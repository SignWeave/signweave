using System.Diagnostics;
using Microsoft.CodeAnalysis;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// Phase 2 milestone: generate a .NET client from SampleBackend and confirm
/// the emitted csproj builds cleanly against BOTH netstandard2.0 and net8.0.
/// </summary>
public sealed class SampleBackendCompileTests : IDisposable
{
    private readonly string _outputDir;

    public SampleBackendCompileTests()
    {
        _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-test-" + Guid.NewGuid());
        Directory.CreateDirectory(_outputDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
        {
            try
            { Directory.Delete(_outputDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    [Fact(Timeout = 300_000)]
    public async Task Generated_Client_Builds_Against_NetStandard20_And_Net80()
    {
        await Task.Yield(); // make this genuinely async so xUnit Timeout is honoured
        // 1. Extract from SampleBackend source.
        var compilation = SampleBackendCompilation.Build();
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "SampleBackend source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "dotnet",
        });

        // 2. Generate the .NET client.
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "SampleBackend.Client",
            EmitBanner = false,
        });

        // 3. Write all files to the temp dir.
        foreach (var file in files)
        {
            var fullPath = Path.Combine(_outputDir, file.RelativePath);
            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(fullPath, file.Contents);
        }

        var csprojPath = Path.Combine(_outputDir, "SampleBackend.Client.csproj");
        Assert.True(File.Exists(csprojPath), "generated csproj missing");

        // 4. Build for netstandard2.0.
        RunDotnetBuild(csprojPath, "netstandard2.0");

        // 5. Build for net8.0.
        RunDotnetBuild(csprojPath, "net8.0");
    }

    private static void RunDotnetBuild(string csprojPath, string targetFramework)
    {
        var psi = new ProcessStartInfo("dotnet", $"build \"{csprojPath}\" --framework {targetFramework} --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start dotnet process.");

        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0,
            $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\n"
            + $"stdout:\n{stdout}\n\n"
            + $"stderr:\n{stderr}");
    }
}
