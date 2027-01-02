using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// SW9001/SW9002 end to end against throwaway backends: they are reported for a project that did
/// not load completely, and not for what MSBuildWorkspace reports about a project that did
/// (#149, #150). Every run uses --warnings-as-errors, so exit 0 means no warning at all.
/// </summary>
public sealed class GenerateLoadDiagnosticsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "signweave-load-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task A_Reference_To_A_Netstandard_Library_Reports_No_Load_Warning()
    {
        // #149: a netstandard2.0 library produces no reference assembly, and MSBuildWorkspace warns
        // about every reference to such a project although it resolves the reference correctly.
        Write("Lib/Lib.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>netstandard2.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """);
        Write("Lib/Thing.cs", """
            namespace Lib
            {
                public class Thing
                {
                    public string Name { get; set; } = "";
                }
            }
            """);
        var project = await CreateBackendAsync(
            """<ItemGroup><ProjectReference Include="..\Lib\Lib.csproj" /></ItemGroup>""",
            action: "public ActionResult<Lib.Thing> Get() => new Lib.Thing();");

        var (exit, stderr) = await GenerateAsync(project);

        Assert.DoesNotContain("SW9002", stderr);
        Assert.Equal(0, exit);
        // The reference is loaded: the library's type is part of the client.
        Assert.Contains("export interface Thing", File.ReadAllText(Path.Combine(OutDir(), "schema.ts")));
    }

    [Fact]
    public async Task A_Build_Warning_Of_A_Loaded_Project_Is_Not_A_Load_Failure()
    {
        // #150: MSBuildWorkspace reports every MSBuild warning of the design-time build as a failure
        // (a NuGet audit hit, NU1510, NU1702, …). The project still loads completely.
        var project = await CreateBackendAsync("""
            <Target Name="RaiseBuildWarning" BeforeTargets="CoreCompile">
              <Warning Code="TEST0001" Text="a build warning that says nothing about the load" />
            </Target>
            """);

        var (exit, stderr) = await GenerateAsync(project);

        Assert.DoesNotContain("SW9001", stderr);
        Assert.Equal(0, exit);
    }

    [Fact]
    public async Task A_Build_Error_Of_A_Loaded_Project_Is_A_Load_Failure()
    {
        // The counterpart: an MSBuild error leaves the project loaded incompletely (the compiler
        // options are lost, for one), and MSBuildWorkspace reports it in the same words as a warning.
        var project = await CreateBackendAsync("""
            <Target Name="RaiseBuildError" BeforeTargets="CoreCompile">
              <Error Code="TEST0002" Text="a build error before the compiler arguments exist" />
            </Target>
            """);

        var (exit, stderr) = await GenerateAsync(project);

        Assert.Contains("error SW9001: Backend.csproj: ", stderr);
        Assert.Equal(3, exit);
    }

    [Fact]
    public async Task A_Load_That_Hangs_Is_Stopped_At_The_Limit_With_Its_Processes()
    {
        // #453: a target that waits for something also runs in the design-time build of the load.
        var (project, started) = await CreateHangingBackendAsync();

        var run = await DotNetProcess.RunAsync(Generate(project), environment: ("SIGNWEAVE_LOAD_TIMEOUT", "45"));

        Assert.Equal(3, run.ExitCode);
        Assert.Contains("error SW9011: Backend.csproj: ", run.Stderr);
        Assert.Contains("for 45 seconds", run.Stderr);
        Assert.Contains("The last step it finished was the evaluation of Backend.csproj", run.Stderr);
        Assert.False(Directory.Exists(OutDir()));
        await AssertEndedAsync(started);
    }

    [Fact]
    public async Task A_Cancelled_Run_Ends_The_Load_And_Writes_Nothing()
    {
        var (project, started) = await CreateHangingBackendAsync();
        var stderr = new StringWriter();
        using var cancelled = new CancellationTokenSource();

        var run = GenerateCommand.RunAsync(
            new CliOptions { Project = project, Target = "typescript", Out = OutDir() }, new StringWriter(), stderr, cancelled.Token);
        await WaitUntilAsync(() => File.Exists(started));
        await cancelled.CancelAsync();

        Assert.Equal(130, await run.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal("error: cancelled; nothing was written.", stderr.ToString().Trim());
        Assert.False(Directory.Exists(OutDir()));
        // Its process ends with the last load of the other tests in this process.
        await AssertEndedAsync(started, TimeSpan.FromMinutes(4));
    }

    private string Generate(string project)
        => $"\"{typeof(GenerateCommand).Assembly.Location}\" generate --project \"{project}\" --target typescript --out \"{OutDir()}\"";

    /// <summary>A backend whose design-time build writes a file, and its process id into it, and then waits for five minutes.</summary>
    private async Task<(string Project, string Started)> CreateHangingBackendAsync()
    {
        var started = Path.Combine(_root, "started.txt");
        var project = await CreateBackendAsync($"""
            <UsingTask TaskName="Hang" TaskFactory="RoslynCodeTaskFactory" AssemblyFile="$(MSBuildToolsPath)\Microsoft.Build.Tasks.Core.dll">
              <Task><Code Type="Fragment" Language="cs"><![CDATA[
                System.IO.File.WriteAllText(@"{started}.new", System.Diagnostics.Process.GetCurrentProcess().Id.ToString());
                System.IO.File.Move(@"{started}.new", @"{started}");
                System.Threading.Thread.Sleep(300000);
              ]]></Code></Task>
            </UsingTask>
            <Target Name="Wait" BeforeTargets="CoreCompile" Condition="'$(DesignTimeBuild)' == 'true'"><Hang /></Target>
            """);
        return (project, started);
    }

    private static async Task AssertEndedAsync(string started, TimeSpan? within = null)
    {
        var id = int.Parse(await File.ReadAllTextAsync(started), System.Globalization.CultureInfo.InvariantCulture);
        await WaitUntilAsync(() =>
        {
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(id);
                return process.HasExited;
            }
            catch (ArgumentException)
            {
                return true;
            }
        }, within);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan? within = null)
    {
        using var limit = new CancellationTokenSource(within ?? TimeSpan.FromMinutes(1));
        while (!condition())
            await Task.Delay(100, limit.Token);
    }

    private string OutDir() => Path.Combine(_root, "out");

    private async Task<(int Exit, string Stderr)> GenerateAsync(string project)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(
            new CliOptions { Project = project, Target = "typescript", Out = OutDir(), WarningsAsErrors = true }, stdout, stderr);
        return (exit, stderr.ToString());
    }

    private void Write(string relativePath, string contents)
    {
        var path = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents);
    }

    /// <summary>A backend without any SignWeave warning of its own; <paramref name="projectItems"/> goes into its csproj.</summary>
    private async Task<string> CreateBackendAsync(string projectItems, string action = "public ActionResult<int> Get() => 1;")
    {
        Write("Backend/Backend.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              {projectItems}
            </Project>
            """);
        Write("Backend/Program.cs", $$"""
            using Microsoft.AspNetCore.Mvc;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            builder.Services.AddSignalR();
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet] {{action}}
            }
            """);

        var csproj = Path.Combine(_root, "Backend", "Backend.csproj");
        await DotNetProcess.SucceedAsync($"restore \"{csproj}\" --nologo");
        return csproj;
    }
}
