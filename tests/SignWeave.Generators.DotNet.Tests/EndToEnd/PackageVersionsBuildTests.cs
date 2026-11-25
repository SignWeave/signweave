using System.Diagnostics;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #127: which package versions NuGet restores for the generated project, by a real
/// <c>dotnet build</c> in a folder of its own: the generator's floating versions, the versions of
/// <c>packageVersions</c>, and under <c>centralPackageManagement</c> the versions of the
/// repository's <c>Directory.Packages.props</c>. The version that was restored is read from
/// <c>obj/project.assets.json</c>.
/// </summary>
public sealed class PackageVersionsBuildTests : IDisposable
{
    private const string Source = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed record Note(string Title);

        [ApiController, Route("api/notes")]
        public sealed class NotesController : ControllerBase
        {
            [HttpGet] public Note Get() => new("n");
        }
        """;

    // A repository that manages its package versions centrally, with other versions than the generator's.
    private const string DirectoryPackagesProps = """
        <Project>
          <PropertyGroup>
            <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
          </PropertyGroup>
          <ItemGroup>
            <PackageVersion Include="Microsoft.AspNetCore.SignalR.Client" Version="8.0.26" />
            <PackageVersion Include="Microsoft.Extensions.Options" Version="8.0.2" />
            <PackageVersion Include="Microsoft.Extensions.DependencyInjection.Abstractions" Version="8.0.2" />
            <PackageVersion Include="System.Text.Json" Version="8.0.6" />
            <PackageVersion Include="Microsoft.Bcl.AsyncInterfaces" Version="8.0.0" />
          </ItemGroup>
        </Project>
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "signweave-packages-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* best effort */ }
        catch (UnauthorizedAccessException) { /* best effort */ }
    }

    [Fact(Timeout = 300_000)]
    public async Task The_Generators_Versions_Float_In_Their_Line()
    {
        await Task.Yield();
        var project = Write(new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "Backend.Client", EmitBanner = false });

        Build(project);

        // 8.0.*: the newest 8.0 patch NuGet has, which no test can name.
        Assert.StartsWith("8.0.", Restored(project, "Microsoft.AspNetCore.SignalR.Client"), StringComparison.Ordinal);
        Assert.StartsWith("8.0.", Restored(project, "System.Text.Json"), StringComparison.Ordinal);
        Assert.Contains("Version=\"8.0.*\"", File.ReadAllText(project), StringComparison.Ordinal);
    }

    [Fact(Timeout = 300_000)]
    public async Task A_Lock_File_Keeps_What_The_First_Restore_Took()
    {
        await Task.Yield();
        var project = Write(new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "Backend.Client", EmitBanner = false });

        // The reproducible build the documentation names, for the floating default.
        Build(project, "-p:RestorePackagesWithLockFile=true");

        var locked = File.ReadAllText(Path.Combine(Path.GetDirectoryName(project)!, "packages.lock.json"));
        Assert.Contains($"\"resolved\": \"{Restored(project, "Microsoft.AspNetCore.SignalR.Client")}\"", locked, StringComparison.Ordinal);
        Build(project, "-p:RestorePackagesWithLockFile=true -p:RestoreLockedMode=true");
    }

    [Fact(Timeout = 300_000)]
    public async Task A_Version_Of_PackageVersions_Is_Restored()
    {
        await Task.Yield();
        var project = Write(new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
            PackageVersions = new Dictionary<string, string> { ["Microsoft.AspNetCore.SignalR.Client"] = "8.0.11" },
        });

        Build(project);

        Assert.Equal("8.0.11", Restored(project, "Microsoft.AspNetCore.SignalR.Client"));
    }

    [Fact(Timeout = 300_000)]
    public async Task Under_Central_Package_Management_The_Repositorys_Versions_Are_Restored()
    {
        await Task.Yield();
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), DirectoryPackagesProps);
        var project = Write(new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
            CentralPackageManagement = true,
        }, folder: "client");

        Build(project);

        Assert.Equal("8.0.26", Restored(project, "Microsoft.AspNetCore.SignalR.Client"));
    }

    [Fact(Timeout = 300_000)]
    public async Task Without_It_The_Project_Builds_With_Its_Own_Versions_In_Such_A_Repository()
    {
        await Task.Yield();
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "Directory.Packages.props"), DirectoryPackagesProps);
        var project = Write(new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "Backend.Client", EmitBanner = false }, folder: "client");

        Build(project);

        Assert.NotEqual("8.0.26", Restored(project, "Microsoft.AspNetCore.SignalR.Client"));
        Assert.StartsWith("8.0.", Restored(project, "Microsoft.AspNetCore.SignalR.Client"), StringComparison.Ordinal);
    }

    private string Write(GeneratorOptions options, string folder = "")
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
        });
        var dir = Path.Combine(_root, folder);
        foreach (var file in DotNetGenerator.Generate(extraction.Model, options))
        {
            var path = Path.Combine(dir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }
        return Path.Combine(dir, "Backend.Client.csproj");
    }

    private static void Build(string project, string properties = "")
    {
        var psi = new ProcessStartInfo("dotnet", $"build \"{project}\" --framework netstandard2.0 --verbosity minimal --nologo {properties}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("dotnet did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"dotnet build failed ({process.ExitCode}):\n{stdout.Result}\n{stderr.Result}");
    }

    /// <summary>The version of a package NuGet restored for the project, from <c>project.assets.json</c>.</summary>
    private static string Restored(string project, string package)
    {
        using var assets = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Path.GetDirectoryName(project)!, "obj", "project.assets.json")));
        return assets.RootElement.GetProperty("libraries").EnumerateObject()
            .Select(l => l.Name.Split('/'))
            .Single(parts => string.Equals(parts[0], package, StringComparison.OrdinalIgnoreCase))[1];
    }
}
