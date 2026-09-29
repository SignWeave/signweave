using System.Diagnostics;
using Xunit;

namespace SignWeave.Build.Tests.EndToEnd;

/// <summary>
/// Packs SignWeave.Build locally and consumes the resulting nupkg from a
/// throwaway MSBuild project that lists SampleBackend as a SignWeaveBackend
/// item. Asserts the build succeeds and that the expected TypeScript files
/// land in OutputDir.
/// </summary>
public sealed class MsbuildConsumerBuildTest : IDisposable
{
    private readonly string _workRoot;

    public MsbuildConsumerBuildTest()
    {
        _workRoot = Path.Combine(Path.GetTempPath(), "signweave-build-e2e-" + Guid.NewGuid());
        Directory.CreateDirectory(_workRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_workRoot))
        {
            try
            {
                Directory.Delete(_workRoot, recursive: true);
            }
            catch
            {
                // best effort
            }
        }
    }

    [Fact(Timeout = 5 * 60_000)]
    public async Task Consumer_Csproj_Builds_And_Emits_TypeScript_Output()
    {
        var repoRoot = LocateRepoRoot();
        var buildProj = Path.Combine(repoRoot, "src", "SignWeave.Build", "SignWeave.Build.csproj");
        var sampleProj = Path.Combine(repoRoot, "samples", "SampleBackend", "SampleBackend.csproj");

        var packDir = Path.Combine(_workRoot, "local-feed");
        Directory.CreateDirectory(packDir);

        // 1. Pack SignWeave.Build locally.
        await RunDotnetAsync($"pack \"{buildProj}\" -c Release -o \"{packDir}\" --nologo /p:Version=1.0.0-e2e");

        // 2. Write a tiny nuget.config that points at the local feed ONLY.
        var nugetConfig = Path.Combine(_workRoot, "nuget.config");
        File.WriteAllText(nugetConfig,
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<configuration>\n"
            + "  <packageSources>\n"
            + "    <clear />\n"
            + "    <add key=\"local\" value=\"" + packDir.Replace("\\", "\\\\") + "\" />\n"
            + "    <add key=\"nuget.org\" value=\"https://api.nuget.org/v3/index.json\" />\n"
            + "  </packageSources>\n"
            + "</configuration>\n");

        // 3. Write the consumer csproj.
        var consumerDir = Path.Combine(_workRoot, "consumer");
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
            + "    <PackageReference Include=\"SignWeave.Build\" Version=\"1.0.0-e2e\" />\n"
            + "  </ItemGroup>\n"
            + "  <ItemGroup>\n"
            + "    <SignWeaveBackend Include=\"" + sampleProj.Replace("\\", "\\\\") + "\">\n"
            + "      <GeneratorTarget>typescript</GeneratorTarget>\n"
            + "      <OutputDir>" + generatedDir.Replace("\\", "\\\\") + "</OutputDir>\n"
            + "    </SignWeaveBackend>\n"
            + "  </ItemGroup>\n"
            + "</Project>\n");

        // 4. Build the consumer.
        await RunDotnetAsync($"build \"{consumerProj}\" --configfile \"{nugetConfig}\" --nologo");

        // 5. Assert output files landed.
        Assert.True(File.Exists(Path.Combine(generatedDir, "schema.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "rest-client.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "hub-client.ts")));
        Assert.True(File.Exists(Path.Combine(generatedDir, "runtime", "http-adapter.ts")));
    }

    [Fact(Timeout = 5 * 60_000)]
    public async Task Packed_Task_Folder_Has_A_Clean_Layout_On_Every_OS()
    {
        var repoRoot = LocateRepoRoot();
        var buildProj = Path.Combine(repoRoot, "src", "SignWeave.Build", "SignWeave.Build.csproj");
        var packDir = Path.Combine(_workRoot, "layout-feed");

        await RunDotnetAsync($"pack \"{buildProj}\" -c Release -o \"{packDir}\" --nologo /p:Version=1.0.0-layout");

        using var package = System.IO.Compression.ZipFile.OpenRead(Path.Combine(packDir, "SignWeave.Build.1.0.0-layout.nupkg"));
        var entries = package.Entries.Select(e => e.FullName).Where(n => n.StartsWith("tasks/", StringComparison.Ordinal)).ToList();

        // A trailing '\' in PackagePath is not a folder separator for NuGet on Linux ("tasks/net10.0//X.dll"),
        // and an explicit %(RecursiveDir) duplicates the subfolder NuGet already appends ("cs/cs/X.dll").
        Assert.DoesNotContain(entries, n => n.Contains("//", StringComparison.Ordinal));
        Assert.DoesNotContain(entries, HasRepeatedSegmentRun);

        Assert.Contains("tasks/net10.0/SignWeave.Build.dll", entries);
        Assert.Contains("tasks/net10.0/SignWeave.Roslyn.dll", entries);
        Assert.Contains("tasks/net10.0/BuildHost-netcore/Microsoft.CodeAnalysis.Workspaces.MSBuild.BuildHost.dll", entries);
        Assert.Contains("tasks/net10.0/BuildHost-netcore/de/System.CommandLine.resources.dll", entries);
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

    private static async Task RunDotnetAsync(string args)
    {
        var psi = new ProcessStartInfo("dotnet", args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0,
            $"dotnet {args} failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{stderr}");
    }

    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SignWeave.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate repo root (SignWeave.slnx) from " + AppContext.BaseDirectory);
    }
}
