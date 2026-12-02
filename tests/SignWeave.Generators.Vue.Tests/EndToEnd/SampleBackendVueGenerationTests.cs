using SignWeave.Generators.Vue.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;
using Xunit;

namespace SignWeave.Generators.Vue.Tests.EndToEnd;

/// <summary>
/// Phase 4 milestone: drive the Vue adapter end-to-end against the real
/// SampleBackend compilation fixture and assert that the TS base output
/// is present AND that the Vue composables for each resource + hub are
/// emitted with the expected shell shape.
/// </summary>
public sealed class SampleBackendVueGenerationTests
{
    private static IReadOnlyList<TsFile> Generate()
    {
        var compilation = SampleBackendCompilation.Build();

        var diagnostics = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "SampleBackend source had compilation errors:\n"
            + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var extraction = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleBackend",
            Target = "vue",
        });

        return VueGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            EmitBanner = false,
        });
    }

    private static string ReadFile(string relativePath)
    {
        var files = Generate();
        return files.First(f => f.RelativePath == relativePath).Contents;
    }

    [Fact]
    public void Emits_All_Four_TypeScript_Base_Files()
    {
        var files = Generate();

        Assert.Contains(files, f => f.RelativePath == "schema.ts");
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "hub-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
    }

    [Fact]
    public void Emits_Restaurants_And_Orders_Composables()
    {
        var files = Generate();

        Assert.Contains(files, f => f.RelativePath == "composables/useRestaurantsClient.ts");
        Assert.Contains(files, f => f.RelativePath == "composables/useOrdersClient.ts");
    }

    [Fact]
    public void OrderTrackingHub_Composable_Has_HubConnectionBuilder_Shell()
    {
        var composable = ReadFile("composables/useOrderTrackingHub.ts");

        Assert.Contains("import { ref, shallowRef, onScopeDispose, hasInjectionContext, inject, type Ref, type ShallowRef } from \"vue\";", composable);
        Assert.Contains("import { HubConnectionBuilder, HubConnectionState, type HubConnection } from \"@microsoft/signalr\";", composable);
        Assert.Contains("import { createOrderTrackingHubClient, type OrderTrackingHubClient } from \"../hub-client\";", composable);
        Assert.Contains("export function useOrderTrackingHub(options: UseOrderTrackingHubOptions): UseOrderTrackingHubResult<OrderTrackingHubClient | null>;", composable);
        Assert.Contains("onScopeDispose(() => void stop());", composable);
        Assert.Contains("client.value = createOrderTrackingHubClient(connection);", composable);
    }

    [Fact]
    public void Restaurants_Composable_Uses_Ref_Wrapper()
    {
        var composable = ReadFile("composables/useRestaurantsClient.ts");

        Assert.Contains("import { ref, hasInjectionContext, inject, type Ref } from \"vue\";", composable);
        Assert.Contains("import { createRestaurantsClient, type RestaurantsClientWithUrls } from \"../rest-client\";", composable);
        Assert.Contains("const client: Ref<RestaurantsClientWithUrls> = ref(createRestaurantsClient(options.adapter));", composable);
    }
}
