using Xunit;

namespace SignWeave.Build.Tests.EndToEnd;

/// <summary>
/// Packs SignWeave.Build locally (once, see <see cref="PackedSignWeaveBuild"/>) and consumes
/// the resulting nupkg from a throwaway MSBuild project that lists SampleBackend as a
/// SignWeaveBackend item. Asserts the build succeeds and that the expected TypeScript files
/// land in OutputDir.
/// </summary>
[Collection(PackedSignWeaveBuildCollection.Name)]
public sealed class MsbuildConsumerBuildTest
{
    private readonly PackedSignWeaveBuild _package;

    public MsbuildConsumerBuildTest(PackedSignWeaveBuild package) => _package = package;

    // No test timeout: the build below is the only thing that can take long, and it has a
    // timeout of its own that also kills the process and reports its output.
    [Fact]
    public async Task Consumer_Csproj_Builds_And_Emits_TypeScript_Output()
    {
        var sampleProj = Path.Combine(_package.RepoRoot, "samples", "SampleBackend", "SampleBackend.csproj");

        // 1. Write a tiny nuget.config that points at the local feed ONLY.
        var nugetConfig = Path.Combine(_package.WorkRoot, "nuget.config");
        File.WriteAllText(nugetConfig,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<configuration>\n"
            + "  <packageSources>\n"
            + "    <clear />\n"
            + "    <add key=\"local\" value=\"" + _package.FeedDir.Replace("\\", "\\\\") + "\" />\n"
            + "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n"
            + "  </packageSources>\n"
            + "</configuration>\n");

        // 2. Write the consumer csproj.
        var consumerDir = Path.Combine(_package.WorkRoot, "consumer");
        Directory.CreateDirectory(consumerDir);
        var consumerProj = Path.Combine(consumerDir, "Consumer.csproj");
        var generatedDir = Path.Combine(consumerDir, "generated-ts");
        File.WriteAllText(consumerProj,
            "<Project Sdk=\"Microsoft.NET.Sdk\">\n"
            + "  <PropertyGroup>\n"
            + "    <TargetFramework>net10.0</TargetFramework>\n"
            + "    <GenerateAssemblyInfo>false</GenerateAssemblyInfo>\n"
            + "    <IsPackable>false</IsPackable>\n"
            + "    <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>\n"
            + "  </PropertyGroup>\n"
            + "  <ItemGroup>\n"
            + "    <PackageReference Include=\"SignWeave.Build\" Version=\"" + PackedSignWeaveBuild.Version + "\" />\n"
            + "  </ItemGroup>\n"
            + "  <ItemGroup>\n"
            + "    <SignWeaveBackend Include=\"" + sampleProj.Replace("\\", "\\\\") + "\">\n"
            + "      <GeneratorTarget>typescript</GeneratorTarget>\n"
            + "      <OutputDir>" + generatedDir.Replace("\\", "\\\\") + "</OutputDir>\n"
            + "    </SignWeaveBackend>\n"
            + "  </ItemGroup>\n"
            + "</Project>\n");

        // 3. Build the consumer. Its packages go to a folder of this run: the test version never
        //    changes, and from the global packages folder NuGet would hand out the package of
        //    an earlier run instead of the one just packed.
        var packagesDir = Path.Combine(_package.WorkRoot, "packages");
        await PackedSignWeaveBuild.RunDotnetAsync(
            $"build \"{consumerProj}\" --configfile \"{nugetConfig}\" --nologo -p:RestorePackagesPath=\"{packagesDir}\"");

        // 4. Assert output files landed.
        Assert.True(File.Exists(Path.Combine(generatedDir, "schema.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "rest-client.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "hub-client.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "runtime", "http-adapter.ts")));
    }

    [Fact]
    public void Packed_Task_Folder_Has_A_Clean_Layout_On_Every_OS()
    {
        using var package = System.IO.Compression.ZipFile.OpenRead(_package.PackagePath);
        var entries = package.Entries.Select(e => e.FullName).Where(n => n.StartsWith("tasks/", StringComparison.Ordinal)).ToList();

        // A trailing '\' in PackagePath is not a folder separator for NuGet on Linux ("tasks/net10.0//X.dll"),
        // and an explicit %(RecursiveDir) duplicates the subfolder NuGet already appends ("cs/cs/X.dll").
        Assert.DoesNotContain(entries, n => n.Contains("//", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, HasRepeatedSegmentRun);

        Assert.Contains("tasks/net10.0/SignWeave.Build.dll", entries);
        Assert.Contains("tasks/net10.0/SignWeave.Roslyn.dll", entries);
        Assert.Contains("tasks/net10.0/BuildHost-netcore/Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost.dll", entries);
        // Since Roslyn 5.9 the build host has no localized subfolders; its contracts are a file of their own.
        Assert.Contains("tasks/net10.0/BuildHost-netcore/Microsoft.CodeAnalysis.Workspaces.MSBuild.Contracts.dll", entries);
    }

    // True for paths like "a/cs/cs/x" or "a/runtimes/browser/runtimes/browser/x".
    private static bool HasRepeatedSegmentRun(string path)
    {
        var segments = path.Split('/');
        for (var length = 1; length <= segments.Length / 2; length++)
        {
            for (var start = 0; start + 2 * length <= segments.Length; start++)
            {
                if (segments.AsSpan(start, length).SequenceEqual(segments.AsSpan(start + length, length)))
                    return true;
            }
        }
        return false;
    }
}
