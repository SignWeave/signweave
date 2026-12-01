using System.Diagnostics;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// Generates clients for samples/SampleAuthBackend through the real MSBuildWorkspace path and
/// checks the authorization-derived 401 arms (#44 / ADR 0018) end to end — including that the
/// generated .NET client builds for netstandard2.0 and net10.0.
/// </summary>
public sealed class GenerateAgainstSampleAuthBackendTests : IDisposable
{
    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-cli-auth-" + Guid.NewGuid());

    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
        {
            try
            { Directory.Delete(_outputDir, recursive: true); }
            catch { /* best effort */ }
        }
    }

    private async Task Generate(string target)
    {
        var stderr = new StringWriter();
        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleAuthBackendCsproj(),
            Target = target,
            Out = _outputDir,
        }, new StringWriter(), stderr);
        Assert.True(exitCode == 0, $"exit {exitCode}\nstderr:\n{stderr}");
    }

    [Fact]
    public async Task TypeScript_Client_Types_The_Derived_401()
    {
        await Generate("typescript");

        var client = await File.ReadAllTextAsync(Path.Combine(_outputDir, "rest-client.ts"));
        Assert.Contains("list(options?: RequestOptions): Promise<{ status: 200; body: Notification[]; unexpected?: false } | { status: 401; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
        Assert.Contains("login(body: LoginRequest, options?: RequestOptions): Promise<{ status: 200; body: LoginResponse; unexpected?: false } | { status: 400; body?: ValidationProblemDetails; unexpected?: false } | { status: 401; unexpected?: false } | { status: number; body: string; json?: unknown; unexpected: true }>;", client);
        // #266: the sign-in is anonymous, so the adapter hands its 401 to the caller.
        Assert.Contains("const operation$auth$login = Object.freeze({ controller: \"auth\", action: \"login\", anonymous: true });", client);
    }

    [Fact(Timeout = 300_000)]
    public async Task Generated_DotNet_Client_Builds_On_All_TFMs()
    {
        await Generate("dotnet");

        var rest = await File.ReadAllTextAsync(Path.Combine(_outputDir, "Rest", "RestClients.cs"));
        Assert.Contains("public sealed record Unauthorized : NotificationsListResult;", rest);

        var csproj = Path.Combine(_outputDir, "SampleAuthBackend.Client.csproj");
        RunDotnetBuild(csproj, "netstandard2.0");
        RunDotnetBuild(csproj, "net10.0");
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
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start dotnet process.");
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0,
            $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{stderr}");
    }

    private static string LocateSampleAuthBackendCsproj()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleAuthBackend", "SampleAuthBackend.csproj");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not locate samples/SampleAuthBackend/SampleAuthBackend.csproj from " + AppContext.BaseDirectory);
    }
}
