using System.Diagnostics;
using System.Text.Json;
using SignWeave.Cli.Cli;
using SignWeave.Cli.Commands;
using SignWeave.Output;
using Xunit;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// #122, ADR 0022 end to end: a config describes several consumers, also on one adapter; a run
/// without --target generates each into its own output, --target picks one, and the warnings
/// of all consumers are gated together before anything is written.
/// </summary>
public sealed class GenerateConsumersTests : IDisposable
{
    private const string TwoVueConsumers = """
        targets:
          - name: web
            adapter: vue
            output: clients/web
            exclude: ["Backend.Admin.**"]
          - name: admin
            adapter: vue
            output: clients/admin
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "signweave-consumers-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_root, recursive: true); }
        catch { /* best effort */ }
    }

    [Fact]
    public async Task Without_Target_Every_Consumer_Is_Generated_Into_Its_Output()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers) });

        Assert.True(exit == 0, stderr);
        var web = File.ReadAllText(Path.Combine(_root, "clients", "web", "rest-client.ts"));
        var admin = File.ReadAllText(Path.Combine(_root, "clients", "admin", "rest-client.ts"));
        Assert.DoesNotContain("UsersClient", web);
        Assert.Contains("UsersClient", admin);
        // Both are generated with the Vue adapter.
        Assert.True(File.Exists(Path.Combine(_root, "clients", "web", "composables", "useItemsClient.ts")));
        Assert.True(File.Exists(Path.Combine(_root, "clients", "admin", "composables", "useUsersClient.ts")));
    }

    [Fact]
    public async Task The_Manifest_Of_Every_Adapter_Names_The_Tool_Version()
    {
        // #408: also for the .NET client, four files of which have no line that names it.
        string[] adapters = ["typescript", "vue", "react", "dotnet"];
        var config = WriteConfig("targets:\n" + string.Concat(adapters.Select(a => $"  - name: {a}\n    output: clients/{a}\n")));

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = config });

        Assert.True(exit == 0, stderr);
        foreach (var adapter in adapters)
        {
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "clients", adapter, ".signweave-manifest.json")));
            Assert.Equal(ToolVersion.Current, manifest.RootElement.GetProperty("generatorVersion").GetString());
        }
    }

    [Fact]
    public async Task A_Later_Run_Removes_The_Files_It_No_Longer_Generates()
    {
        // #125, ADR 0024: the first run's manifest lets the second delete the dropped Users client.
        var (firstExit, _, firstErr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "admin" });
        Assert.True(firstExit == 0, firstErr);
        var users = Path.Combine(_root, "clients", "admin", "composables", "useUsersClient.ts");
        Assert.True(File.Exists(users));

        var narrowed = TwoVueConsumers.Replace("    output: clients/admin", "    output: clients/admin\n    exclude: [\"Backend.Admin.**\"]", StringComparison.Ordinal);
        var (exit, stdout, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(narrowed), Target = "admin" });

        Assert.True(exit == 0, stderr);
        Assert.False(File.Exists(users));
        Assert.Contains("deleted " + users, stdout);
        Assert.True(File.Exists(Path.Combine(_root, "clients", "admin", "composables", "useItemsClient.ts")));
    }

    [Fact]
    public async Task A_Run_Without_A_Rest_Operation_Removes_The_Rest_Files_An_Earlier_Run_Wrote()
    {
        // #224: once every controller is excluded, rest-client.ts and its runtime are no longer
        // generated, and the manifest of the first run lets the second delete them.
        var (firstExit, _, firstErr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "admin" });
        Assert.True(firstExit == 0, firstErr);
        var output = Path.Combine(_root, "clients", "admin");
        Assert.True(File.Exists(Path.Combine(output, "rest-client.ts")));
        Assert.True(File.Exists(Path.Combine(output, "runtime", "http-adapter.ts")));

        var withoutControllers = TwoVueConsumers.Replace("    output: clients/admin", "    output: clients/admin\n    exclude: [\"**Controller\"]", StringComparison.Ordinal);
        var (exit, stdout, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(withoutControllers), Target = "admin" });

        Assert.True(exit == 0, stderr);
        Assert.False(File.Exists(Path.Combine(output, "rest-client.ts")));
        Assert.False(Directory.Exists(Path.Combine(output, "runtime")));
        Assert.False(Directory.Exists(Path.Combine(output, "composables")));
        Assert.Contains("deleted " + Path.Combine(output, "rest-client.ts"), stdout);
        Assert.True(File.Exists(Path.Combine(output, "schema.ts")));
    }

    [Fact]
    public async Task Target_Selects_One_Consumer_And_Its_Output()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "admin" });

        Assert.True(exit == 0, stderr);
        Assert.True(File.Exists(Path.Combine(_root, "clients", "admin", "rest-client.ts")));
        Assert.False(Directory.Exists(Path.Combine(_root, "clients", "web")));
    }

    [Fact]
    public async Task Out_Wins_Over_The_Configured_Output()
    {
        var outDir = Path.Combine(_root, "elsewhere");
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "web", Out = outDir });

        Assert.True(exit == 0, stderr);
        Assert.True(File.Exists(Path.Combine(outDir, "rest-client.ts")));
        Assert.False(Directory.Exists(Path.Combine(_root, "clients")));
    }

    [Fact]
    public async Task An_Adapter_Id_That_Is_No_Configured_Consumer_Generates_Without_Config_Filters()
    {
        var outDir = Path.Combine(_root, "ts");
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "typescript", Out = outDir });

        Assert.True(exit == 0, stderr);
        Assert.Contains("UsersClient", File.ReadAllText(Path.Combine(outDir, "rest-client.ts")));
    }

    [Fact]
    public async Task A_Single_Configured_Consumer_Is_Generated_Without_Target()
    {
        var config = WriteConfig("targets:\n  - name: mod\n    adapter: dotnet\n    exclude: [\"Backend.Admin.**\"]\n");
        var outDir = Path.Combine(_root, "mod");

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = config, Out = outDir });

        Assert.True(exit == 0, stderr);
        Assert.True(File.Exists(Path.Combine(outDir, "Backend.Client.csproj")));
        Assert.DoesNotContain("Users", File.ReadAllText(Path.Combine(outDir, "BackendClient.cs")));
    }

    [Fact]
    public async Task Out_Without_Target_Is_Rejected_When_Several_Consumers_Are_Configured()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Out = Path.Combine(_root, "out") });

        Assert.Equal(1, exit);
        Assert.Contains("--out", stderr);
        Assert.Contains("--target", stderr);
        Assert.False(Directory.Exists(Path.Combine(_root, "out")));
    }

    [Fact]
    public async Task Every_Consumer_Needs_An_Output_When_All_Are_Generated()
    {
        var config = WriteConfig("targets:\n  - name: web\n    adapter: vue\n    output: clients/web\n  - name: mod\n    adapter: dotnet\n");

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = config });

        Assert.Equal(1, exit);
        Assert.Contains("'mod'", stderr);
        Assert.Contains("output", stderr);
        Assert.False(Directory.Exists(Path.Combine(_root, "clients")));
    }

    [Fact]
    public async Task A_Target_That_Is_Neither_Consumer_Nor_Adapter_Is_Rejected()
    {
        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = WriteConfig(TwoVueConsumers), Target = "mobile" });

        Assert.Equal(1, exit);
        Assert.Contains("'mobile'", stderr);
        Assert.Contains("web, admin", stderr);
    }

    [Fact]
    public async Task Warnings_Of_All_Consumers_Are_Reported_Once_And_Gate_The_Whole_Run()
    {
        var config = WriteConfig(TwoVueConsumers);

        var (exit, _, stderr) = await GenerateAsync(new CliOptions { Config = config, WarningsAsErrors = true });

        Assert.Equal(1, exit);
        var sw5003 = stderr.Split('\n').Where(l => l.Contains("SW5003", StringComparison.Ordinal)).ToList();
        Assert.Single(sw5003);
        Assert.Contains("'Web'", sw5003[0]);
        Assert.False(Directory.Exists(Path.Combine(_root, "clients")), "nothing may be written when warnings fail the run");
    }

    private string WriteConfig(string yaml)
    {
        Directory.CreateDirectory(_root);
        var path = Path.Combine(_root, "signweave.yaml");
        File.WriteAllText(path, yaml);
        return path;
    }

    private async Task<(int Exit, string Stdout, string Stderr)> GenerateAsync(CliOptions options)
    {
        var project = await CreateBackendAsync();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = await GenerateCommand.RunAsync(options with { Project = project }, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private async Task<string> CreateBackendAsync()
    {
        var dir = Path.Combine(_root, "Backend");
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
        // [ClientExclude] is matched by full name, so the backend declares its own copy instead of
        // referencing SignWeave.Attributes.
        File.WriteAllText(Path.Combine(dir, "Program.cs"), """
            using Microsoft.AspNetCore.Mvc;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllers();
            var app = builder.Build();
            app.MapControllers();
            app.Run();

            namespace SignWeave
            {
                [AttributeUsage(AttributeTargets.All)]
                public sealed class ClientExcludeAttribute : Attribute
                {
                    public string[] Targets { get; set; } = [];
                }
            }

            namespace Backend
            {
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Get() => 1;
                    [HttpGet("x"), SignWeave.ClientExclude(Targets = ["Web"])] public ActionResult<int> Typo() => 1;
                }
            }

            namespace Backend.Admin
            {
                [ApiController, Route("users")]
                public sealed class UsersController : ControllerBase
                {
                    [HttpGet] public ActionResult<int> Get() => 1;
                }
            }
            """);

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
