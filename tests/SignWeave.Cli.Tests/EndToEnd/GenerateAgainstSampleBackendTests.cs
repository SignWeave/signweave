using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// Phase 1c milestone: invoke GenerateCommand against the real SampleBackend
/// csproj via MSBuildWorkspace and assert the four expected files land on
/// disk with the expected content shapes.
/// </summary>
public sealed class GenerateAgainstSampleBackendTests : IDisposable
{
    private readonly string _outputDir;

    public GenerateAgainstSampleBackendTests()
    {
        _outputDir = Path.Combine(Path.GetTempPath(), "signweave-cli-test-" + Guid.NewGuid());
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

    [Fact]
    public async Task Generate_Against_SampleBackend_Writes_Four_Files_With_Expected_Shapes()
    {
        var sampleProject = LocateSampleBackendCsproj();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var options = new CliOptions
        {
            Project = sampleProject,
            Target = "typescript",
            Out = _outputDir,
        };

        var exitCode = await GenerateCommand.RunAsync(options, stdout, stderr);

        // If MSBuildWorkspace fails to load the project on this environment, GenerateCommand
        // returns 1 with a stderr message. Surface that as a clear failure rather than a
        // silent swallow.
        Assert.True(exitCode == 0,
            $"GenerateCommand failed with exit code {exitCode}.\n"
            + $"stdout:\n{stdout}\n"
            + $"stderr:\n{stderr}");

        // Four expected files.
        Assert.True(File.Exists(Path.Combine(_outputDir, "schema.ts")), "schema.ts missing");
        Assert.True(File.Exists(Path.Combine(_outputDir, "rest-client.ts")), "rest-client.ts missing");
        Assert.True(File.Exists(Path.Combine(_outputDir, "hub-client.ts")), "hub-client.ts missing");
        Assert.True(File.Exists(Path.Combine(_outputDir, "runtime", "http-adapter.ts")), "runtime/http-adapter.ts missing");

        // Sanity-check the schema content.
        var schema = await File.ReadAllTextAsync(Path.Combine(_outputDir, "schema.ts"));
        // P0a: cross-project DTO from SampleBackend.Models must appear in the generated schema.
        Assert.Contains("CrossProjectPing", schema);
        Assert.Contains("export type PaymentMethod =", schema);
        Assert.Contains("({ type: \"card\" } & CardPayment)", schema);
        Assert.Contains("export type OrderStatus =", schema);
        Assert.Contains("\"placed\"", schema);
        Assert.Contains("\"outForDelivery\"", schema);

        // REST: both controller interfaces and factory functions present.
        var restClient = await File.ReadAllTextAsync(Path.Combine(_outputDir, "rest-client.ts"));
        Assert.Contains("export interface RestaurantsClient", restClient);
        Assert.Contains("export interface OrdersClient", restClient);
        Assert.Contains("export function createRestaurantsClient(adapter: HttpAdapter)", restClient);
        Assert.Contains("export function createOrdersClient(adapter: HttpAdapter)", restClient);

        // Hub: server methods + receiver subscriptions present.
        var hubClient = await File.ReadAllTextAsync(Path.Combine(_outputDir, "hub-client.ts"));
        Assert.Contains("export interface OrderTrackingHubClient", hubClient);
        Assert.Contains("subscribeToOrder(orderId: string): Promise<void>;", hubClient);
        Assert.Contains("onOrderStatusChanged(handler:", hubClient);
        Assert.Contains("onOrderCancelled(handler:", hubClient);
    }

    [Fact]
    public async Task Generate_Dotnet_Applies_RootNamespace_And_ClientName_Target_Options()
    {
        Directory.CreateDirectory(_outputDir);
        var configPath = Path.Combine(_outputDir, "signweave.yaml");
        await File.WriteAllTextAsync(configPath, """
            targets:
              - name: dotnet
                options:
                  rootNamespace: Contoso.Client
                  clientName: Contoso
                  packageVersions:
                    Microsoft.AspNetCore.SignalR.Client: 8.0.11
            """);
        var outDir = Path.Combine(_outputDir, "out");
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = "dotnet",
            Out = outDir,
            Config = configPath,
        }, stdout, stderr);

        Assert.True(exitCode == 0, $"exit {exitCode}\nstderr:\n{stderr}");
        Assert.True(File.Exists(Path.Combine(outDir, "Contoso.Client.csproj")));
        var facade = await File.ReadAllTextAsync(Path.Combine(outDir, "ContosoClient.cs"));
        Assert.Contains("namespace Contoso.Client;", facade);
        Assert.Contains("public sealed class ContosoClient : IContosoClient", facade);
        Assert.False(File.Exists(Path.Combine(outDir, "SampleBackendClient.cs")));
        // #127
        Assert.Contains("<PackageReference Include=\"Microsoft.AspNetCore.SignalR.Client\" Version=\"8.0.11\" />", await File.ReadAllTextAsync(Path.Combine(outDir, "Contoso.Client.csproj")));
    }

    [Theory]
    [InlineData("vue", "composables")]
    [InlineData("react", "hooks")]
    public async Task RestWrappers_False_Leaves_The_Rest_Wrappers_Out_And_Removes_Those_Of_An_Earlier_Run(string adapter, string folder)
    {
        // #201, ADR 0024: the first run writes the REST wrappers; the second, with the option,
        // no longer generates them, so the manifest of the first lets it delete them.
        Directory.CreateDirectory(_outputDir);
        var outDir = Path.Combine(_outputDir, "out");
        var restWrapper = Path.Combine(outDir, folder, "useOrdersClient.ts");
        var hubWrapper = Path.Combine(outDir, folder, "useOrderTrackingHub.ts");
        var manifest = Path.Combine(outDir, ".signweave-manifest.json");

        var firstErr = new StringWriter();
        var firstExit = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = adapter,
            Out = outDir,
        }, new StringWriter(), firstErr);
        Assert.True(firstExit == 0, $"exit {firstExit}\nstderr:\n{firstErr}");
        Assert.True(File.Exists(restWrapper));
        Assert.True(File.Exists(hubWrapper));
        Assert.Contains($"{folder}/useOrdersClient.ts", await File.ReadAllTextAsync(manifest));
        var hubWrapperBefore = await File.ReadAllTextAsync(hubWrapper);

        var configPath = Path.Combine(_outputDir, "signweave.yaml");
        await File.WriteAllTextAsync(configPath, $"targets:\n  - name: {adapter}\n    options:\n      restWrappers: false\n");
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = adapter,
            Out = outDir,
            Config = configPath,
        }, stdout, stderr);

        Assert.True(exitCode == 0, $"exit {exitCode}\nstderr:\n{stderr}");
        Assert.False(File.Exists(restWrapper));
        Assert.Contains("deleted " + restWrapper, stdout.ToString());
        // The entry point's provide/inject or context (#88) is no REST wrapper and stays.
        Assert.Equal([hubWrapper, Path.Combine(outDir, folder, "useSampleBackendClient.ts")], Directory.GetFiles(Path.Combine(outDir, folder)).Order(StringComparer.Ordinal));
        Assert.Equal(hubWrapperBefore, await File.ReadAllTextAsync(hubWrapper));
        Assert.True(File.Exists(Path.Combine(outDir, "rest-client.ts")));
        var manifestAfter = await File.ReadAllTextAsync(manifest);
        Assert.DoesNotContain("Client.ts", manifestAfter.Replace("rest-client.ts", string.Empty, StringComparison.Ordinal).Replace("hub-client.ts", string.Empty, StringComparison.Ordinal).Replace($"{folder}/useSampleBackendClient.ts", string.Empty, StringComparison.Ordinal));
        Assert.Contains($"{folder}/useOrderTrackingHub.ts", manifestAfter);
    }

    [Fact]
    public async Task Generate_With_An_Invalid_RestWrappers_Value_Returns_Exit_Code_1()
    {
        Directory.CreateDirectory(_outputDir);
        var configPath = Path.Combine(_outputDir, "signweave.yaml");
        await File.WriteAllTextAsync(configPath, "targets:\n  - name: vue\n    options:\n      restWrappers: never\n");
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = "vue",
            Out = Path.Combine(_outputDir, "out"),
            Config = configPath,
        }, new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("restWrappers", stderr.ToString());
        Assert.False(Directory.Exists(Path.Combine(_outputDir, "out")));
    }

    [Fact]
    public async Task Generate_With_Invalid_Target_Option_Returns_Exit_Code_1()
    {
        Directory.CreateDirectory(_outputDir);
        var configPath = Path.Combine(_outputDir, "signweave.yaml");
        await File.WriteAllTextAsync(configPath, "targets:\n  - name: dotnet\n    options:\n      rootNamespace: My-App\n");
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = "dotnet",
            Out = Path.Combine(_outputDir, "out"),
            Config = configPath,
        }, new StringWriter(), stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("rootNamespace", stderr.ToString());
    }

    [Fact]
    public async Task Banner_Carries_The_Package_Version_Including_The_Prerelease_Suffix()
    {
        var outDir = Path.Combine(_outputDir, "banner");
        var stderr = new StringWriter();
        var exitCode = await GenerateCommand.RunAsync(new CliOptions
        {
            Project = LocateSampleBackendCsproj(),
            Target = "typescript",
            Out = outDir,
        }, new StringWriter(), stderr);
        Assert.True(exitCode == 0, $"exit {exitCode}\nstderr:\n{stderr}");

        // The package version (e.g. 1.0.0-alpha.2), not the pinned AssemblyVersion (1.0.0.0);
        // build metadata such as a commit SHA is stripped to keep the output deterministic.
        var expected = typeof(GenerateCommand).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single()
            .InformationalVersion.Split('+')[0];
        var firstLine = File.ReadLines(Path.Combine(outDir, "schema.ts")).First();
        Assert.Equal($"// Generated by SignWeave {expected} (IR 0.1.0)", firstLine);
    }

    [Fact]
    public async Task Generate_With_Missing_Project_Returns_Exit_Code_1()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(
            new CliOptions { Project = null, Out = _outputDir },
            stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("--project is required", stderr.ToString());
    }

    [Fact]
    public async Task Generate_With_Nonexistent_Project_Returns_Exit_Code_1()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(
            new CliOptions { Project = "Z:/nope/does-not-exist.csproj", Out = _outputDir },
            stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("project file not found", stderr.ToString());
    }

    [Fact]
    public async Task Generate_With_Unsupported_Target_Returns_Exit_Code_1()
    {
        var sampleProject = LocateSampleBackendCsproj();
        var stdout = new StringWriter();
        var stderr = new StringWriter();

        var exitCode = await GenerateCommand.RunAsync(
            new CliOptions { Project = sampleProject, Target = "gibberish", Out = _outputDir },
            stdout, stderr);

        Assert.Equal(1, exitCode);
        Assert.Contains("not supported", stderr.ToString());
    }

    private static string LocateSampleBackendCsproj()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend", "SampleBackend.csproj");
            if (File.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException(
            "Could not locate samples/SampleBackend/SampleBackend.csproj by walking up from " + AppContext.BaseDirectory);
    }
}
