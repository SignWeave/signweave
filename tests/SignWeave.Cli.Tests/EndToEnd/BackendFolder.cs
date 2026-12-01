using System.Diagnostics;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// A throwaway folder of real projects in the temp directory (#260): written file by file,
/// restored or built with the SDK, generated with the CLI into <see cref="OutDir"/>.
/// </summary>
internal sealed class BackendFolder : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "signweave-backend-" + Guid.NewGuid());

    public string OutDir => Path.Combine(Root, "out");

    public void Dispose()
    {
        try
        { Directory.Delete(Root, recursive: true); }
        catch { /* best effort */ }
    }

    /// <summary>The full path of <paramref name="relativePath"/>.</summary>
    public string PathOf(string relativePath) => Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public string Write(string relativePath, string contents)
    {
        var path = PathOf(relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents.Replace("\r\n", "\n", StringComparison.Ordinal));
        return path;
    }

    /// <summary>An SDK-style class library for net10.0; <paramref name="items"/> goes into the project file.</summary>
    public string Library(string name, string items = "", string sdk = "Microsoft.NET.Sdk", string properties = "")
        => Write($"{name}/{name}.csproj", $"""
            <Project Sdk="{sdk}">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                {properties}
              </PropertyGroup>
              <ItemGroup>
                {items}
              </ItemGroup>
            </Project>
            """);

    /// <summary>
    /// A web project <c>Api</c> with a Program.cs that maps controllers; <paramref name="items"/> goes
    /// into the project file. Without <paramref name="razor"/> it has no Razor generator, which the
    /// run cannot load where a newer SDK is installed, and which then makes compiler errors a warning (SW9008).
    /// </summary>
    public string Api(string items = "", string properties = "", string program = "", bool razor = false)
    {
        if (!razor)
            properties += "<UseRazorSourceGenerator>false</UseRazorSourceGenerator>";
        Write("Api/Program.cs", $"""
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            {program}
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            """);
        return Library("Api", items, "Microsoft.NET.Sdk.Web", "<ImplicitUsings>enable</ImplicitUsings>" + properties);
    }

    public static string ProjectReference(string name, string metadata = "")
        => $"""<ProjectReference Include="..\{name}\{name}.csproj" {metadata} />""";

    public Task RestoreAsync(string project) => DotnetAsync($"restore \"{project}\" --nologo");

    public Task BuildAsync(string project) => DotnetAsync($"build \"{project}\" --nologo");

    public static async Task DotnetAsync(string arguments)
    {
        var process = Process.Start(new ProcessStartInfo("dotnet", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        // Read both streams concurrently so a full stderr pipe can't block the child.
        var errors = process.StandardError.ReadToEndAsync();
        var output = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, $"dotnet {arguments} failed:\n" + output + await errors);
    }

    public async Task<(int Exit, string Stdout, string Stderr)> GenerateAsync(string project, bool check = false)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(
            new CliOptions { Project = project, Target = "typescript", Out = OutDir, Check = check }, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    public string Schema => File.ReadAllText(Path.Combine(OutDir, "schema.ts"));
}
