using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.EndToEnd;

/// <summary>
/// Phase 3 milestone: extract SampleBackend with a signweave.yaml-equivalent
/// config that excludes the tracking namespace, confirm that the Hub and
/// DriverLocation disappear from the Model while REST stays intact.
/// </summary>
public sealed class SampleBackendWithFilterTests
{
    private static Model ExtractWithConfig(SignWeaveConfig? config, string target = "typescript")
    {
        var folder = LocateSampleBackendFolder();
        var modelsFolder = LocateSampleModelsFolder();
        var compilation = CompilationFixture.BuildFromFolderWithDependency(
            folder, "SampleBackend",
            modelsFolder, "SampleBackend.Models");
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "SampleBackend source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = target,
            Config = config,
        }).Model;
    }

    private static string LocateSampleBackendFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend by walking up from " + AppContext.BaseDirectory);
    }

    private static string LocateSampleModelsFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleBackend.Models");
            if (Directory.Exists(candidate)
                && File.Exists(Path.Combine(candidate, "SampleBackend.Models.csproj")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Could not locate samples/SampleBackend.Models by walking up from " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Excluding_Tracking_Namespace_Removes_Hub_From_Model()
    {
        var config = new SignWeaveConfig
        {
            Targets = new List<TargetConfig>
            {
                new TargetConfig
                {
                    Name = "typescript",
                    Exclude = new List<string> { "SampleBackend.Tracking.**" },
                },
            },
        };

        var model = ExtractWithConfig(config);

        // Hub should be gone.
        Assert.Empty(model.Hubs);

        // DriverLocation is tracking-only — also gone (extractor seeds types from controllers + hubs,
        // so once the hub is excluded, DriverLocation isn't reachable through any seed path).
        Assert.DoesNotContain(model.Types, t => t.Name == "DriverLocation");

        // REST resources untouched (Items was added in C5, Ping added for P0a cross-project fixture).
        Assert.Equal(4, model.Rest.Count);
        Assert.Contains(model.Rest, r => r.Name == "Orders");
        Assert.Contains(model.Rest, r => r.Name == "Restaurants");
        Assert.Contains(model.Rest, r => r.Name == "Items");
        Assert.Contains(model.Rest, r => r.Name == "Ping");

        // Core domain types stay.
        Assert.Contains(model.Types, t => t.Name == "Order");
        Assert.Contains(model.Types, t => t.Name == "RestaurantDetails");
        Assert.Contains(model.Types, t => t is UnionType && t.Name == "PaymentMethod");
    }

    [Fact]
    public void No_Config_Includes_Everything_Exactly_As_Before()
    {
        var model = ExtractWithConfig(config: null);

        // Items controller was added in C5, Ping added for P0a; total REST count is now 4.
        Assert.Single(model.Hubs);
        Assert.Equal(4, model.Rest.Count);
        Assert.Contains(model.Types, t => t.Name == "DriverLocation");
    }

    [Fact]
    public void FilterMetadata_Populated_With_Active_Target_Even_Without_Config()
    {
        var model = ExtractWithConfig(config: null, target: "dotnet");

        // Every emitted record carries the active-target decision.
        var orderRecord = model.Types.OfType<RecordType>().First(r => r.Name == "Order");
        Assert.True(orderRecord.Filter.PerTarget.ContainsKey("dotnet"));
        Assert.True(orderRecord.Filter.PerTarget["dotnet"].IsIncluded);
        Assert.Equal("Default", orderRecord.Filter.PerTarget["dotnet"].Reason);
    }

    [Fact]
    public void Config_Target_Only_Applies_To_That_Target_Name()
    {
        // Config excludes Tracking ONLY for the typescript target.
        var config = new SignWeaveConfig
        {
            Targets = new List<TargetConfig>
            {
                new TargetConfig
                {
                    Name = "typescript",
                    Exclude = new List<string> { "SampleBackend.Tracking.**" },
                },
            },
        };

        // Typescript target: Tracking excluded.
        var tsModel = ExtractWithConfig(config, target: "typescript");
        Assert.Empty(tsModel.Hubs);

        // dotnet target: same source, same config, but no target-config entry for dotnet → defaults.
        var netModel = ExtractWithConfig(config, target: "dotnet");
        Assert.Single(netModel.Hubs);
    }
}
