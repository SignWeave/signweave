using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Public entry point for SignWeave.Roslyn. Two modes:
/// <list type="bullet">
///   <item><c>ExtractFromCompilation</c> — for tests and embedding scenarios that already have a Compilation in hand.</item>
///   <item><c>ExtractFromProjectAsync</c> — for the CLI; loads the csproj via MSBuildWorkspace.</item>
/// </list>
/// </summary>
public static class SymbolExtractor
{
    private static int _msbuildLocatorRegistered;

    public static ExtractionResult ExtractFromCompilation(Compilation compilation, ExtractionOptions options)
        => ExtractCore(compilation, options, ownedAssemblies: null);

    public static async Task<ExtractionResult> ExtractFromProjectAsync(
        string projectPath,
        ExtractionOptions options,
        CancellationToken cancellationToken = default)
    {
        EnsureMSBuildLocatorRegistered();

        using var workspace = MSBuildWorkspace.Create();
        var project = await workspace.OpenProjectAsync(projectPath, cancellationToken: cancellationToken);

        var compilation = await project.GetCompilationAsync(cancellationToken)
            ?? throw new ExtractionException(
                $"Project '{projectPath}' did not produce a Compilation. "
                + "This usually means the project failed to load — check workspace.Diagnostics for details.");

        // Phase 1: collect assembly identities for every project in the workspace solution.
        // This uses AssemblyIdentity (value equality on Name/Version/Culture/Token) rather than
        // IAssemblySymbol reference equality, which differs for SourceAssemblySymbol vs
        // PEAssemblySymbol (MSBuildWorkspace loads referenced projects as metadata from their
        // built obj/ DLLs, so the same logical assembly appears as two different Roslyn symbols).
        var ownedIdentities = new HashSet<AssemblyIdentity>();
        foreach (var p in workspace.CurrentSolution.Projects)
            if (await p.GetCompilationAsync(cancellationToken) is { } rc)
                ownedIdentities.Add(rc.Assembly.Identity);

        // Collect workspace diagnostics so callers can surface them (e.g. the CLI) and so the
        // extraction result carries them as warnings.  "Found project reference without a matching
        // metadata reference" appears here when a referenced project hasn't been built yet.
        var workspaceDiagnosticWarnings = workspace.Diagnostics
            .Select(d => $"[workspace] {d.Kind}: {d.Message}")
            .ToList();

        // Phase 2: build the owned-assembly set from the entry compilation's perspective.
        // Walking compilation.References resolves PEAssemblySymbols as seen by the entry
        // project, then we keep only those whose identity is in the workspace solution.
        var ownedAssemblies = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default) { compilation.Assembly };
        foreach (var reference in compilation.References)
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol refAsm
                && ownedIdentities.Contains(refAsm.Identity))
                ownedAssemblies.Add(refAsm);

        var result = ExtractCore(compilation, options, ownedAssemblies);

        // Prepend workspace diagnostics so callers see them first.
        if (workspaceDiagnosticWarnings.Count > 0)
        {
            var merged = workspaceDiagnosticWarnings.Concat(result.Warnings).ToList();
            result = new ExtractionResult(result.Model, merged);
        }

        return result;
    }

    private static ExtractionResult ExtractCore(
        Compilation compilation,
        ExtractionOptions options,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        var (serialization, jsonWarnings) = Analysis.JsonOptionsDetector.Detect(compilation, options.Config?.Serialization);
        // Collect warnings from every extraction phase (JSON detection + hub extraction) into one
        // mutable sink so the ExtractionResult carries them all to the CLI / MSBuild task.
        var warnings = new List<string>(jsonWarnings);
        var discovery = Discovery.Run(compilation);

        var registry = new TypeRegistry();
        var filter = new FilterContext(options.Target, options.Config);

        var seedTypes = CollectSeedTypes(discovery);
        TypeGraphWalker.Walk(seedTypes, registry, serialization, compilation, filter, ownedAssemblies);

        // Extracting REST/Hub also registers their parameter/return types via TypeRefBuilder,
        // but TypeGraphWalker has already visited them. Run extraction last to keep the
        // registry stable.
        var lowercaseUrls = options.Config?.RouteOptions?.LowercaseUrls ?? false;
        var rest = discovery.Controllers
            .Select(c => RestExtractor.Extract(c, registry, filter, lowercaseUrls))
            .Where(r => r is not null)
            .Select(r => r!)
            .OrderBy(r => r.Name, StringComparer.Ordinal)
            .ToList();

        var hubs = discovery.Hubs
            .Select(h => HubExtractor.Extract(h, registry, filter, warnings))
            .Where(h => h is not null)
            .Select(h => h!)
            .OrderBy(h => h.Name, StringComparer.Ordinal)
            .ToList();

        var model = new Model
        {
            Header = new ModelHeader
            {
                IrVersion = options.IrVersion,
                GeneratorVersion = options.GeneratorVersion,
                SourceProjectName = options.SourceProjectName,
                ExtractedAt = DateTimeOffset.UtcNow,
                SourceCommitSha = null,
            },
            Types = registry.SnapshotOrdered(),
            Hubs = hubs,
            Rest = rest,
            Serialization = serialization,
        };

        return new ExtractionResult(model, warnings);
    }

    private static IEnumerable<INamedTypeSymbol> CollectSeedTypes(DiscoveryResult discovery)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var controller in discovery.Controllers)
        {
            foreach (var method in controller.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary)
                    continue;

                foreach (var param in method.Parameters)
                    foreach (var n in CollectNamedTypes(param.Type))
                        if (seen.Add(n))
                            yield return n;

                foreach (var n in CollectNamedTypes(method.ReturnType))
                    if (seen.Add(n))
                        yield return n;
            }
        }

        foreach (var hub in discovery.Hubs)
        {
            foreach (var method in hub.HubClass.GetMembers().OfType<IMethodSymbol>())
            {
                if (method.MethodKind != MethodKind.Ordinary)
                    continue;
                if (!SymbolEqualityComparer.Default.Equals(method.ContainingType, hub.HubClass))
                    continue;

                foreach (var param in method.Parameters)
                    foreach (var n in CollectNamedTypes(param.Type))
                        if (seen.Add(n))
                            yield return n;

                foreach (var n in CollectNamedTypes(method.ReturnType))
                    if (seen.Add(n))
                        yield return n;
            }

            if (hub.ReceiverInterface is not null)
            {
                foreach (var n in CollectNamedTypes(hub.ReceiverInterface))
                    if (seen.Add(n))
                        yield return n;

                foreach (var method in hub.ReceiverInterface.GetMembers().OfType<IMethodSymbol>())
                {
                    if (method.MethodKind != MethodKind.Ordinary)
                        continue;

                    foreach (var param in method.Parameters)
                        foreach (var n in CollectNamedTypes(param.Type))
                            if (seen.Add(n))
                                yield return n;
                }
            }
        }
    }

    private static IEnumerable<INamedTypeSymbol> CollectNamedTypes(ITypeSymbol type)
    {
        switch (type)
        {
            case INamedTypeSymbol named:
                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                    && named.TypeArguments.Length == 1)
                {
                    foreach (var inner in CollectNamedTypes(named.TypeArguments[0]))
                        yield return inner;
                    yield break;
                }

                yield return named;

                foreach (var arg in named.TypeArguments)
                    foreach (var inner in CollectNamedTypes(arg))
                        yield return inner;
                break;

            case IArrayTypeSymbol array:
                foreach (var inner in CollectNamedTypes(array.ElementType))
                    yield return inner;
                break;
        }
    }

    private static void EnsureMSBuildLocatorRegistered()
    {
        if (Interlocked.CompareExchange(ref _msbuildLocatorRegistered, 1, 0) == 0)
        {
            if (!MSBuildLocator.IsRegistered)
            {
                try
                {
                    MSBuildLocator.RegisterDefaults();
                }
                catch (InvalidOperationException)
                {
                    // MSBuild assemblies are already loaded (e.g. we are running inside an
                    // MSBuild task). Registration is a no-op in this context; MSBuildWorkspace
                    // will use the already-loaded assemblies.
                }
            }
        }
    }
}

public sealed record ExtractionResult(Model Model, IReadOnlyList<string> Warnings);
