using Microsoft.Build.Locator;
using SignWeave.Build.Tests.Fakes;
using Xunit;

namespace SignWeave.Build.Tests;

public sealed class GenerateClientTaskTests : IDisposable
{
    private readonly string _outputDir;

    public GenerateClientTaskTests()
    {
        // Register MSBuildLocator before any MSBuild type is JIT-compiled.
        // This hooks AssemblyResolve so the runtime can load Microsoft.Build.*
        // DLLs from the installed SDK rather than the net9.0 NuGet lib folder.
        if (!MSBuildLocator.IsRegistered)
            MSBuildLocator.RegisterDefaults();

        _outputDir = Path.Combine(Path.GetTempPath(), "signweave-build-test-" + Guid.NewGuid());
    }

    public void Dispose()
    {
        if (Directory.Exists(_outputDir))
        {
            try
            {
                Directory.Delete(_outputDir, recursive: true);
            }
            catch
            {
                // best effort
            }
        }
    }

    [Fact]
    public void Execute_With_Nonexistent_BackendProject_Logs_Error_And_Returns_False()
    {
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = "Z:/nope/does-not-exist.csproj",
            Target = "typescript",
            OutputDir = _outputDir,
        };

        var ok = task.Execute();

        Assert.False(ok);
        Assert.Contains(engine.Errors, e => e.Message!.Contains("does-not-exist"));
    }

    [Fact]
    public async Task A_Cancelled_Build_Ends_The_Load_And_Writes_Nothing()
    {
        // #453: MSBuild calls Cancel on another thread and then waits for Execute.
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            OutputDir = _outputDir,
        };

        var run = Task.Run(task.Execute);
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        task.Cancel();

        Assert.False(await run.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Empty(engine.Errors);
        Assert.False(Directory.Exists(_outputDir));
    }

    [Fact]
    public void Execute_Against_SampleBackend_Writes_TypeScript_Files()
    {
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            OutputDir = _outputDir,
        };

        var ok = task.Execute();

        Assert.True(ok, "Execute returned false. Errors:\n" + string.Join("\n", engine.Errors.Select(e => e.Message)));
        Assert.True(File.Exists(Path.Combine(_outputDir, "schema.ts")));
        Assert.True(File.Exists(Path.Combine(_outputDir, "rest-client.ts")));
        Assert.True(File.Exists(Path.Combine(_outputDir, "hub-client.ts")));
        Assert.True(File.Exists(Path.Combine(_outputDir, "runtime", "http-adapter.ts")));
    }

    [Fact]
    public void Execute_Twice_With_Same_Input_Does_Not_Rewrite_Unchanged_Files()
    {
        var engine1 = new FakeBuildEngine();
        var task1 = new GenerateClientTask
        {
            BuildEngine = engine1,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            OutputDir = _outputDir,
        };
        Assert.True(task1.Execute());

        var schemaPath = Path.Combine(_outputDir, "schema.ts");
        var firstWriteTime = File.GetLastWriteTimeUtc(schemaPath);

        // Ensure the clock ticks so a rewrite would be detectable.
        Thread.Sleep(50);

        var engine2 = new FakeBuildEngine();
        var task2 = new GenerateClientTask
        {
            BuildEngine = engine2,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            OutputDir = _outputDir,
        };
        Assert.True(task2.Execute());

        var secondWriteTime = File.GetLastWriteTimeUtc(schemaPath);
        Assert.Equal(firstWriteTime, secondWriteTime);
    }

    [Theory]
    [InlineData("My-App.Client", null, "RootNamespace")]
    [InlineData(null, "Contoso.Shop", "ClientName")]
    public void Execute_With_Invalid_Naming_Metadata_Logs_Error_Before_Extraction(
        string? rootNamespace, string? clientName, string expectedMetadata)
    {
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "dotnet",
            OutputDir = _outputDir,
            RootNamespace = rootNamespace,
            ClientName = clientName,
        };

        var ok = task.Execute();

        Assert.False(ok);
        Assert.Contains(engine.Errors, e => e.Message!.Contains(expectedMetadata) && e.Message.Contains("SignWeaveBackend"));
        Assert.False(Directory.Exists(_outputDir), "nothing should be generated for invalid metadata");
    }

    [Fact]
    public void Execute_Dotnet_Applies_Yaml_Options_With_Metadata_Taking_Precedence()
    {
        Directory.CreateDirectory(_outputDir);
        var configPath = Path.Combine(_outputDir, "signweave.yaml");
        File.WriteAllText(configPath, """
            targets:
              - name: dotnet
                options:
                  rootNamespace: Yaml.Client
                  clientName: YamlName
                  centralPackageManagement: true
            """);
        var outDir = Path.Combine(_outputDir, "out");

        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "dotnet",
            OutputDir = outDir,
            Config = configPath,
            RootNamespace = "Meta.Client",
        };

        var ok = task.Execute();

        Assert.True(ok, "Execute returned false. Errors:\n" + string.Join("\n", engine.Errors.Select(e => e.Message)));
        var facade = File.ReadAllText(Path.Combine(outDir, "YamlNameClient.cs"));
        Assert.Contains("namespace Meta.Client;", facade);
        Assert.True(File.Exists(Path.Combine(outDir, "Meta.Client.csproj")));
        // #127
        Assert.Contains("<ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>", File.ReadAllText(Path.Combine(outDir, "Meta.Client.csproj")));
    }

    [Fact]
    public void A_Consumer_Is_Generated_With_Its_Adapter_Into_Its_Configured_Output()
    {
        // ADR 0022: GeneratorTarget names a consumer; without OutputDir its 'output' (relative to the config) applies.
        var configPath = WriteConfig("targets:\n  - name: web\n    adapter: vue\n    output: clients/web\n");
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "web",
            Config = configPath,
            DefaultOutputDir = Path.Combine(_outputDir, "default"),
        };

        Assert.True(task.Execute(), string.Join("\n", engine.Errors.Select(e => e.Message)));

        var web = Path.Combine(_outputDir, "clients", "web");
        Assert.True(File.Exists(Path.Combine(web, "rest-client.ts")));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(web, "composables")));
        Assert.False(Directory.Exists(Path.Combine(_outputDir, "default")));
    }

    [Fact]
    public void Without_OutputDir_Or_A_Configured_Output_The_Default_Output_Is_Used()
    {
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            DefaultOutputDir = Path.Combine(_outputDir, "default"),
        };

        Assert.True(task.Execute(), string.Join("\n", engine.Errors.Select(e => e.Message)));
        Assert.True(File.Exists(Path.Combine(_outputDir, "default", "schema.ts")));
    }

    [Fact]
    public void A_Problem_Details_Order_Is_Read_From_The_Config()
    {
        // #383: the key is believed; the sample backend has no action whose output it changes, and
        // it is not reported as unknown or ineffective. A value that is none fails (below).
        var configPath = WriteConfig("responses:\n  problemDetailsOrder: beforeControllers\n");
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            Config = configPath,
            OutputDir = Path.Combine(_outputDir, "out"),
        };

        Assert.True(task.Execute(), string.Join("\n", engine.Errors.Select(e => e.Message)));
        Assert.DoesNotContain(engine.Warnings, w => w.Code is "SW5001" or "SW5002" or "SW5008");
    }

    [Fact]
    public void A_Problem_Details_Order_That_Is_No_Value_Fails_The_Task()
    {
        var configPath = WriteConfig("responses:\n  problemDetailsOrder: first\n");
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            Config = configPath,
            OutputDir = Path.Combine(_outputDir, "out"),
        };

        Assert.False(task.Execute());
        Assert.Contains(engine.Errors, e => e.Message!.Contains("Unrecognised responses.problemDetailsOrder 'first'. Expected one of: beforeControllers, afterControllers.", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(_outputDir, "out")));
    }

    [Fact]
    public void A_Target_That_Is_Neither_A_Consumer_Nor_An_Adapter_Logs_An_Error()
    {
        var configPath = WriteConfig("targets:\n  - name: web\n    adapter: vue\n");
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "mobile",
            Config = configPath,
            OutputDir = Path.Combine(_outputDir, "out"),
        };

        Assert.False(task.Execute());
        Assert.Contains(engine.Errors, e => e.Message!.Contains("'mobile'") && e.Message.Contains("web"));
        Assert.False(Directory.Exists(Path.Combine(_outputDir, "out")));
    }

    [Fact]
    public void A_Later_Run_Removes_The_Files_It_No_Longer_Generates()
    {
        // #125, ADR 0024: the manifest of the first run lets the second delete what it dropped.
        var outDir = Path.Combine(_outputDir, "vue");
        var first = new FakeBuildEngine();
        Assert.True(new GenerateClientTask { BuildEngine = first, BackendProject = LocateSampleBackendCsproj(), Target = "vue", OutputDir = outDir }.Execute(),
            string.Join("\n", first.Errors.Select(e => e.Message)));
        Assert.True(File.Exists(Path.Combine(outDir, "composables", "useOrderTrackingHub.ts")));
        Assert.True(File.Exists(Path.Combine(outDir, ".signweave-manifest.json")));
        File.WriteAllText(Path.Combine(outDir, "composables", "useMine.ts"), "// hand-written");

        var configPath = WriteConfig("targets:\n  - name: vue\n    exclude: [\"SampleBackend.Tracking.OrderTrackingHub\"]\n");
        var second = new FakeBuildEngine();
        Assert.True(new GenerateClientTask { BuildEngine = second, BackendProject = LocateSampleBackendCsproj(), Target = "vue", OutputDir = outDir, Config = configPath }.Execute(),
            string.Join("\n", second.Errors.Select(e => e.Message)));

        Assert.False(File.Exists(Path.Combine(outDir, "hub-client.ts")));
        Assert.False(File.Exists(Path.Combine(outDir, "composables", "useOrderTrackingHub.ts")));
        Assert.True(File.Exists(Path.Combine(outDir, "composables", "useMine.ts")));
        Assert.True(File.Exists(Path.Combine(outDir, "rest-client.ts")));
        Assert.Contains(second.Messages, m => m.Message!.Contains("deleted") && m.Message.Contains("hub-client.ts"));
    }

    [Theory]
    [InlineData("vue", "composables")]
    [InlineData("react", "hooks")]
    public void RestWrappers_False_In_The_Config_Leaves_The_Rest_Wrappers_Out(string adapter, string folder)
    {
        // #201: the target option reaches the generator through the task as it does through the CLI.
        var configPath = WriteConfig($"targets:\n  - name: {adapter}\n    options:\n      restWrappers: false\n");
        var outDir = Path.Combine(_outputDir, "out");
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = adapter,
            OutputDir = outDir,
            Config = configPath,
        };

        Assert.True(task.Execute(), string.Join("\n", engine.Errors.Select(e => e.Message)));

        Assert.Equal(
            // The entry point's provide/inject or context (#88) is no REST wrapper and stays.
            [Path.Combine(outDir, folder, "useOrderTrackingHub.ts"), Path.Combine(outDir, folder, "useSampleBackendClient.ts")],
            Directory.GetFiles(Path.Combine(outDir, folder)).Order(StringComparer.Ordinal));
        Assert.True(File.Exists(Path.Combine(outDir, "rest-client.ts")));
    }

    private string WriteConfig(string yaml)
    {
        Directory.CreateDirectory(_outputDir);
        var path = Path.Combine(_outputDir, "signweave.yaml");
        File.WriteAllText(path, yaml);
        return path;
    }

    [Fact]
    public void Banner_Carries_The_Package_Version_Including_The_Prerelease_Suffix()
    {
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask
        {
            BuildEngine = engine,
            BackendProject = LocateSampleBackendCsproj(),
            Target = "typescript",
            OutputDir = _outputDir,
        };

        Assert.True(task.Execute(), string.Join("\n", engine.Errors.Select(e => e.Message)));

        var expected = typeof(GenerateClientTask).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .Cast<System.Reflection.AssemblyInformationalVersionAttribute>().Single()
            .InformationalVersion.Split('+')[0];
        var firstLine = File.ReadLines(Path.Combine(_outputDir, "schema.ts")).First();
        Assert.Equal($"// Generated by SignWeave {expected}", firstLine);
        // #408: a program reads it from the manifest.
        using var manifest = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(_outputDir, ".signweave-manifest.json")));
        Assert.Equal(expected, manifest.RootElement.GetProperty("generatorVersion").GetString());
    }

    [Fact]
    public void Diagnostics_Are_Logged_With_Their_Code_So_MSBuild_Switches_Apply()
    {
        // ADR 0021: MSBuildWarningsAsErrors / MSBuildWarningsAsMessages match on the warning code.
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask { BuildEngine = engine, BackendProject = "Backend.csproj", Target = "typescript", OutputDir = _outputDir };

        task.LogDiagnostics([new SignWeave.Core.Diagnostics.SignWeaveDiagnostic(
            SignWeave.Core.Diagnostics.DiagnosticCatalog.RuntimeStatusResult, "Items.Create", "ProblemHttpResult has a runtime status …")]);

        var warning = Assert.Single(engine.Warnings);
        Assert.Equal("SW2001", warning.Code);
        Assert.Equal("SignWeave", warning.Subcategory);
        Assert.Equal("Items.Create: ProblemHttpResult has a runtime status …", warning.Message);
        Assert.Equal("Backend.csproj", warning.File);
    }

    [Fact]
    public void An_Info_Is_Logged_As_A_Message_With_Its_Code()
    {
        // ADR 0039: an info never fails a build, so it is no warning MSBuildWarningsAsErrors could turn into an error.
        var engine = new FakeBuildEngine();
        var task = new GenerateClientTask { BuildEngine = engine, BackendProject = "Backend.csproj", Target = "typescript", OutputDir = _outputDir };

        task.LogDiagnostics([new SignWeave.Core.Diagnostics.SignWeaveDiagnostic(
            SignWeave.Core.Diagnostics.DiagnosticCatalog.OperationPatternPartlyRepeatsMethod, "operations.queries[App.Api.ReportsController.*]", "1 of the 3 actions …")]);

        Assert.Empty(engine.Warnings);
        var message = Assert.Single(engine.Messages);
        Assert.Equal("SW5006", message.Code);
        Assert.Equal(Microsoft.Build.Framework.MessageImportance.High, message.Importance);
        Assert.Equal("operations.queries[App.Api.ReportsController.*]: 1 of the 3 actions …", message.Message);
    }

    [Fact]
    public void A_Saved_Info_Is_Logged_Again_As_A_Message_And_A_Saved_Warning_As_A_Warning()
    {
        // #75, ADR 0039: a build that skips generating logs the warnings of the last run again.
        var file = Path.Combine(_outputDir, "warnings.jsonl");
        GeneratorWarnings.Append(file, "Backend.csproj", [
            new SignWeave.Core.Diagnostics.SignWeaveDiagnostic(SignWeave.Core.Diagnostics.DiagnosticCatalog.RuntimeStatusResult, "Items.Create", "a warning"),
            new SignWeave.Core.Diagnostics.SignWeaveDiagnostic(SignWeave.Core.Diagnostics.DiagnosticCatalog.OperationPatternPartlyRepeatsMethod, "operations.queries[X.*]", "an info"),
        ]);
        // A line of a version without severities is a warning.
        File.AppendAllText(file, "{\"Code\":\"SW2004\",\"File\":\"Backend.csproj\",\"Text\":\"Items.Get: old\"}\n");
        var engine = new FakeBuildEngine();

        Assert.True(new ReportWarningsTask { BuildEngine = engine, WarningsFile = file }.Execute());

        Assert.Equal(["SW2001", "SW2004"], engine.Warnings.Select(w => w.Code));
        Assert.Equal("SW5006", Assert.Single(engine.Messages).Code);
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
        throw new FileNotFoundException("Could not locate samples/SampleBackend/SampleBackend.csproj from " + AppContext.BaseDirectory);
    }
}
