using SignWeave.Generators.React.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using TsFile = SignWeave.Generators.TypeScript.EmittedFile;
using Xunit;

namespace SignWeave.Generators.React.Tests.EndToEnd;

/// <summary>
/// Phase 4 milestone: drive the React adapter end-to-end against the
/// real SampleBackend compilation fixture and assert that the TS base
/// output is present AND that the React hooks for each resource + hub
/// are emitted with the expected shell shape.
/// </summary>
public sealed class SampleBackendReactGenerationTests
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
            Target = "react",
        });

        return ReactGenerator.Generate(extraction.Model, new GeneratorOptions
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
    public void Emits_Restaurants_And_Orders_Hooks()
    {
        var files = Generate();

        Assert.Contains(files, f => f.RelativePath == "hooks/useRestaurantsClient.ts");
        Assert.Contains(files, f => f.RelativePath == "hooks/useOrdersClient.ts");
    }

    [Fact]
    public void OrderTrackingHub_Hook_Uses_UseState_And_UseEffect()
    {
        var hook = ReadFile("hooks/useOrderTrackingHub.ts");

        Assert.Contains("import { useCallback, useContext, useEffect, useMemo, useRef, useState } from \"react\";", hook);
        Assert.Contains("return { state, error, client: tracked === null ? client : tracked.client, start, stop };", hook);
        Assert.Contains("import { HubConnectionBuilder, HubConnectionState, type HubConnection } from \"@microsoft/signalr\";", hook);
        Assert.Contains("import { createOrderTrackingHubClient, type OrderTrackingHubClient } from \"../hub-client\";", hook);
        Assert.Contains("export function useOrderTrackingHub(options: UseOrderTrackingHubOptions): UseOrderTrackingHubResult<OrderTrackingHubClient | null>;", hook);
        Assert.Contains("setClient(createOrderTrackingHubClient(connection));", hook);
    }

    [Fact]
    public void Restaurants_Hook_Uses_UseMemo()
    {
        var hook = ReadFile("hooks/useRestaurantsClient.ts");

        Assert.Contains("import { useContext, useMemo } from \"react\";", hook);
        Assert.Contains("if (adapter) return createRestaurantsClient(adapter);", hook);
        Assert.Contains("}, [adapter, provided]);", hook);
    }
}
