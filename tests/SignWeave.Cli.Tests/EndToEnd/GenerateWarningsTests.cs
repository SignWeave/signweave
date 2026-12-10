using System.Diagnostics;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// ADR 0021 end to end: warnings carry their code, --warnings-as-errors fails the run before
/// anything is written, and a warnings baseline accepts listed warnings and reports stale ones.
/// The backend is a throwaway project whose ProblemHttpResult always reports SW2001.
/// </summary>
public sealed class GenerateWarningsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "signweave-warnings-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task Warnings_Are_Printed_With_Code_And_Subject()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir() });

        Assert.Equal(0, exit);
        Assert.Contains("warning SW2001: T.Get: ", stderr);
        Assert.True(Directory.Exists(OutDir()));
    }

    [Fact]
    public async Task Warnings_As_Errors_Fails_Before_Writing_Anything()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsAsErrors = true });

        Assert.Equal(1, exit);
        Assert.Contains("error SW2001: T.Get: ", stderr);
        Assert.False(Directory.Exists(OutDir()), "nothing may be written when warnings fail the run");
    }

    [Fact]
    public async Task Baseline_Round_Trip_Accepts_Known_Warnings_And_Reports_Stale_Entries()
    {
        var baseline = Path.Combine(_root, "signweave.warnings-baseline");

        var (updateExit, _, _) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsBaseline = baseline, UpdateWarningsBaseline = true });
        Assert.Equal(0, updateExit);
        Assert.Contains("SW2001 T.Get", File.ReadAllLines(baseline));

        File.AppendAllLines(baseline, ["SW2002 T.Gone"]);
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsBaseline = baseline, WarningsAsErrors = true });

        Assert.Equal(0, exit);
        // #359: an accepted warning is one short line; its text is not repeated on every run.
        Assert.Contains("accepted SW2001 T.Get (baseline)", stderr);
        Assert.DoesNotContain("warning SW2001", stderr);
        Assert.Contains("SW2002 T.Gone", stderr);
        Assert.Contains("no longer occurs", stderr);
    }

    [Fact]
    public async Task Updating_The_Baseline_Prints_In_Full_Only_What_It_Accepts_Now()
    {
        // #359: the first update accepts SW2001 T.Get, so its text is printed; a second update
        // finds it listed already and prints the short line.
        var baseline = Path.Combine(_root, "signweave.warnings-baseline");

        var (_, _, first) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsBaseline = baseline, UpdateWarningsBaseline = true });
        Assert.Contains("warning SW2001: T.Get: ", first);
        Assert.DoesNotContain("accepted SW2001", first);

        var (exit, _, second) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsBaseline = baseline, UpdateWarningsBaseline = true });
        Assert.Equal(0, exit);
        Assert.Contains("accepted SW2001 T.Get (baseline)", second);
        Assert.DoesNotContain("warning SW2001", second);
    }

    [Fact]
    public async Task Updating_The_Baseline_Accepts_What_It_Wrote_Also_With_Warnings_As_Errors()
    {
        // #178: the obvious way to refresh the file is to add --update-warnings-baseline to a
        // command line that already has --warnings-as-errors.
        var baseline = Path.Combine(_root, "signweave.warnings-baseline");

        var (exit, _, stderr) = await GenerateAsync(new CliOptions
        {
            Out = OutDir(),
            WarningsBaseline = baseline,
            UpdateWarningsBaseline = true,
            WarningsAsErrors = true,
        });

        Assert.Equal(0, exit);
        Assert.Contains("SW2001 T.Get", File.ReadAllLines(baseline));
        Assert.Contains("warning SW2001: T.Get: ", stderr);
        Assert.True(Directory.Exists(OutDir()), "the run generates after writing the baseline");
    }

    [Fact]
    public async Task Baseline_Rejects_A_Warning_It_Does_Not_List()
    {
        var baseline = Path.Combine(_root, "signweave.warnings-baseline");
        Directory.CreateDirectory(_root);
        File.WriteAllLines(baseline, ["# nothing accepted"]);

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), WarningsBaseline = baseline });

        Assert.Equal(1, exit);
        Assert.Contains("error SW2001: T.Get: ", stderr);
    }

    [Fact]
    public async Task An_Info_Is_Printed_And_Fails_Neither_Warnings_As_Errors_Nor_A_Baseline()
    {
        // ADR 0039: a wildcard pattern that classifies a GET as a query repeats the default for
        // it, which is SW5006, an info. SW2001 is accepted by the baseline; the info needs no entry.
        Directory.CreateDirectory(_root);
        var config = Path.Combine(_root, "signweave.yaml");
        File.WriteAllText(config, "operations:\n  queries:\n    - TController.*\n");
        var baseline = Path.Combine(_root, "signweave.warnings-baseline");
        File.WriteAllLines(baseline, ["SW2001 T.Get", "SW5006 operations.queries[TController.*]"]);

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), Config = config, WarningsBaseline = baseline, WarningsAsErrors = true });

        Assert.True(exit == 0, stderr);
        Assert.Contains("info SW5006: operations.queries[TController.*]: the only action the pattern classifies, TController.Get (GET), is a query by its HTTP method already.", stderr);
        Assert.DoesNotContain("error SW5006", stderr);
        // An entry for an info is no stale warning: the info is there, it just needs no entry.
        Assert.Contains("info: warnings baseline entry 'SW5006 operations.queries[TController.*]' is for an info, which needs no baseline entry; remove it.", stderr);
        Assert.DoesNotContain("'SW5006 operations.queries[TController.*]' no longer occurs", stderr);

        var (updateExit, _, _) = await GenerateAsync(new CliOptions { Out = OutDir(), Config = config, WarningsBaseline = baseline, UpdateWarningsBaseline = true });
        Assert.Equal(0, updateExit);
        Assert.DoesNotContain(File.ReadAllLines(baseline), line => line.StartsWith("SW5006", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_Problem_Details_Order_Of_The_Config_Reaches_The_Extraction()
    {
        // #383: the backend calls no AddProblemDetails() that the source shows; the key says MVC's
        // writer writes, so the typed validation problem's errors are optional and SW2029 names it.
        Directory.CreateDirectory(_root);
        var config = Path.Combine(_root, "signweave.yaml");
        File.WriteAllText(config, "responses:\n  problemDetailsOrder: afterControllers\n");
        const string Validated = "[HttpPost] public Results<Ok<int>, ValidationProblem> Post() => TypedResults.Ok(1);";

        var (without, _, unread) = await GenerateAsync(new CliOptions { Out = OutDir() }, Validated);
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), Config = config }, Validated);

        Assert.True(without == 0, unread);
        Assert.DoesNotContain("SW2029", unread);
        Assert.True(exit == 0, stderr);
        Assert.Contains("warning SW2029: T.Post: The action returns TypedResults.ValidationProblem, and responses.problemDetailsOrder says the backend calls AddProblemDetails() after AddControllers().", stderr);
        Assert.DoesNotContain("SW5002", stderr);
    }

    [Fact]
    public async Task A_Problem_Details_Order_That_Is_No_Value_Fails_The_Run()
    {
        Directory.CreateDirectory(_root);
        var config = Path.Combine(_root, "signweave.yaml");
        File.WriteAllText(config, "responses:\n  problemDetailsOrder: \"1\"\n");

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Out = OutDir(), Config = config });

        Assert.Equal(1, exit);
        Assert.Contains("Unrecognised responses.problemDetailsOrder '1'. Expected one of: beforeControllers, afterControllers.", stderr);
        Assert.False(Directory.Exists(OutDir()));
    }

    private string OutDir() => Path.Combine(_root, "out");

    private async Task<(int Exit, string Stdout, string Stderr)> GenerateAsync(CliOptions options, string more = "")
    {
        var project = await CreateBackendAsync(more);
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(options with { Project = project, Target = "typescript" }, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>The backend, with <paramref name="more"/> as more actions of its controller.</summary>
    private async Task<string> CreateBackendAsync(string more = "")
    {
        var dir = Path.Combine(_root, more.Length == 0 ? "Backend" : "Backend" + (uint)more.GetHashCode(StringComparison.Ordinal));
        var csproj = Path.Combine(dir, "Backend.csproj");
        if (File.Exists(csproj))
            return csproj;

        Directory.CreateDirectory(dir);
        File.WriteAllText(csproj, """
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(dir, "Program.cs"), """
            using Microsoft.AspNetCore.Http.HttpResults;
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
                [HttpGet] public Results<Ok<int>, ProblemHttpResult> Get() => TypedResults.Ok(1);
                /*MORE*/
            }
            """.Replace("/*MORE*/", more, StringComparison.Ordinal));

        var restore = Process.Start(new ProcessStartInfo("dotnet", $"restore \"{csproj}\" --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        })!;
        // Read both streams concurrently so a full stderr pipe can't block the child.
        var errors = restore.StandardError.ReadToEndAsync();
        var output = await restore.StandardOutput.ReadToEndAsync();
        await restore.WaitForExitAsync();
        Assert.True(restore.ExitCode == 0, "dotnet restore failed:\n" + output + await errors);
        return csproj;
    }
}
