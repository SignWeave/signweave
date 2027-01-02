using System.Globalization;
using SignWeave.Core.Diagnostics;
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
        => ExtractCore(compilation, options, ownedAssemblies: WithProjectReferences(compilation));

    /// <summary>
    /// The compilation's assembly and those of the compilations it references, which are what
    /// the workspace makes of project references (ADR 0014): their source is at hand, as with the
    /// CLI, so a hub of such a project brings its types along (#254). Null without one, which is
    /// the compilation's assembly alone.
    /// </summary>
    private static IReadOnlySet<IAssemblySymbol>? WithProjectReferences(Compilation compilation)
    {
        var referenced = compilation.References.OfType<CompilationReference>()
            .Select(compilation.GetAssemblyOrModuleSymbol)
            .OfType<IAssemblySymbol>()
            .ToList();
        return referenced.Count == 0
            ? null
            : new HashSet<IAssemblySymbol>(referenced.Prepend(compilation.Assembly), SymbolEqualityComparer.Default);
    }

    public static async Task<ExtractionResult> ExtractFromProjectAsync(
        string projectPath,
        ExtractionOptions options,
        CancellationToken cancellationToken = default)
        => (await ExtractFromProjectAsync(projectPath, [options], cancellationToken))[0];

    /// <summary>
    /// Loads the project once and extracts one model per entry of <paramref name="options"/>,
    /// e.g. one per configured consumer (ADR 0022). Results are in the order of the options.
    /// </summary>
    /// <exception cref="UnreadableBackendException">
    /// The backend cannot be loaded or compiled well enough to trust a client of it (#260).
    /// </exception>
    public static async Task<IReadOnlyList<ExtractionResult>> ExtractFromProjectAsync(
        string projectPath,
        IReadOnlyList<ExtractionOptions> options,
        CancellationToken cancellationToken = default)
    {
        var limit = LoadLimit.FromEnvironment();
        EnsureMSBuildLocatorRegistered();

        // The workspace reports in the UI language, and passes it on to its build host, MSBuild's
        // messages included. SW9xxx are in English on every machine (#260); the change stays in
        // this call and does not reach the caller.
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

        using var workspace = MSBuildWorkspace.Create();
        Project project;
        try
        {
            project = await ProjectLoader.OpenAsync(workspace, projectPath, limit, cancellationToken);
        }
        catch (Exception e) when (e is not (OperationCanceledException or UnreadableBackendException))
        {
            // MSBuild's build host could not evaluate the project at all, e.g. because the SDK a
            // global.json pins is not installed (#260).
            throw new UnreadableBackendException([new SignWeaveDiagnostic(
                DiagnosticCatalog.ProjectNotOpened,
                Path.GetFileName(projectPath),
                $"MSBuild could not open the project: {e.Message} "
                + "The .NET SDK the project needs may not be installed: a global.json in its folder or above selects the SDK (`dotnet --list-sdks` lists the installed ones), "
                + "and a workload or target framework may be missing (`dotnet workload restore`). `dotnet build` of the project shows the same problem.")]);
        }

        var compilation = await project.GetCompilationAsync(cancellationToken)
            ?? throw new ExtractionException(
                $"Project '{projectPath}' did not produce a Compilation. "
                + "This usually means the project failed to load — check workspace.Diagnostics for details.");

        // Phase 1: collect assembly identities for every project in the workspace solution.
        // A project reference reaches the entry compilation as a compilation reference (a probe of
        // SampleBackend and SampleBackend.Models showed it, #254), so its symbols have source. The
        // identities (value equality on Name/Version/Culture/Token) still match a project whose
        // assembly the entry compilation sees as metadata, should the workspace hand one over so.
        var ownedIdentities = new HashSet<AssemblyIdentity>();
        foreach (var p in workspace.CurrentSolution.Projects)
            if (await p.GetCompilationAsync(cancellationToken) is { } rc)
                ownedIdentities.Add(rc.Assembly.Identity);

        // Collect the load problems the workspace reported: a project that did not load completely
        // (SW9001) is an error, a load warning (SW9002) is carried by the extraction result.
        var workspaceDiagnostics = await WorkspaceDiagnostics.CollectAsync(
            workspace.Diagnostics, workspace.CurrentSolution,
            (path, multiTargeted, ct) => DesignTimeBuild.IsCleanAsync(path, multiTargeted, limit, ct), cancellationToken);
        var workspaceDiagnosticWarnings = workspaceDiagnostics.Where(d => !d.IsError).ToList();

        // Phase 2: build the owned-assembly set from the entry compilation's perspective.
        // Walking compilation.References resolves PEAssemblySymbols as seen by the entry
        // project, then we keep only those whose identity is in the workspace solution.
        var ownedAssemblies = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default) { compilation.Assembly };
        foreach (var reference in compilation.References)
            if (compilation.GetAssemblyOrModuleSymbol(reference) is IAssemblySymbol refAsm
                && ownedIdentities.Contains(refAsm.Identity))
                ownedAssemblies.Add(refAsm);

        // A backend that is not restored, has no sources or does not compile gives a client that
        // is wrong without a sign; the run fails before anything is extracted (#260). The
        // workspace can report one failure once per project that runs into it, hence Distinct.
        var unreadProjects = workspaceDiagnostics.Where(d => d.Descriptor == DiagnosticCatalog.ProjectLanguageNotRead).Select(d => d.Subject).Distinct().ToList();
        var trust = await BackendTrust.CheckAsync(projectPath, project, compilation, unreadProjects, cancellationToken);
        var errors = workspaceDiagnostics.Where(d => d.IsError).Distinct().Concat(trust.Errors).ToList();
        if (errors.Count > 0)
            throw new UnreadableBackendException(errors);

        // Prepend workspace diagnostics so callers see them first.
        var loadWarnings = workspaceDiagnosticWarnings.Concat(trust.Warnings).ToList();
        var results = options
            .Select(o => ExtractCore(compilation, o with { ProjectDirectory = o.ProjectDirectory ?? Path.GetDirectoryName(Path.GetFullPath(projectPath)) }, ownedAssemblies))
            .Select(r => loadWarnings.Count == 0
                ? r
                : r with { Diagnostics = loadWarnings.Concat(r.Diagnostics).ToList() })
            .ToList();

        // A type the model reads that the backend's compilation cannot resolve (#260). The types of
        // a project in a language the workspace does not read stay the any-type (SW9009, SW4002).
        // A type of a package or the framework in a member, a type argument or a signature is the
        // any-type whether it resolves or not (SW4002); one of the backend's own projects would
        // have been generated, and a base type, an interface or an attribute decides the result.
        var ownProjects = workspace.CurrentSolution.Projects.Select(p => p.AssemblyName).ToHashSet(StringComparer.Ordinal);
        var unresolved = results.SelectMany(r => r.Unresolved)
            .Where(u => !trust.UnreadAssemblies.Contains(u.Assembly) && (u.Decisive || ownProjects.Contains(u.Assembly)))
            .Distinct()
            .ToList();
        if (unresolved.Count > 0)
            throw new UnreadableBackendException(UnresolvedErrors(unresolved, trust.RestoreHint));

        return results;
    }

    /// <summary>SW9004, once per type, controller or hub that uses unresolved types.</summary>
    private static List<SignWeaveDiagnostic> UnresolvedErrors(IReadOnlyList<UnresolvedModelType> unresolved, string? restoreHint)
        => unresolved
            .GroupBy(u => u.Subject, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var listed = g.Take(BackendTrust.Shown).Select(u => $"{u.Type} ({u.Where}, from '{u.Assembly}')");
                var more = g.Count() > BackendTrust.Shown ? $"; and {g.Count() - BackendTrust.Shown} more" : "";
                var assemblies = string.Join(", ", g.Select(u => $"'{u.Assembly}'").Distinct(StringComparer.Ordinal));
                return new SignWeaveDiagnostic(
                    DiagnosticCatalog.UnresolvedReferencedTypes,
                    g.Key,
                    $"The client would read types the backend's compilation cannot resolve: {string.Join("; ", listed)}{more}. "
                    + $"The backend does not reference {assemblies}, so what depends on them (inherited members, member types, a converter's wire format) would be lost without a sign. "
                    + (restoreHint
                        ?? "Restore the backend again (`dotnet restore`); a reference that does not flow to the backend (PrivateAssets, DisableTransitiveProjectReferences) has to be added to the backend itself when the client reads its types."));
            })
            .ToList();

    private static ExtractionResult ExtractCore(
        Compilation compilation,
        ExtractionOptions options,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        var json = Analysis.JsonOptionsDetector.DetectAll(compilation, options.Config?.Serialization);
        var (serialization, jsonWarnings) = (json.Context, json.Warnings);
        // Collect warnings from every extraction phase (JSON detection + hub extraction) into one
        // mutable sink so the ExtractionResult carries them all to the CLI / MSBuild task.
        // Config-file warnings first (SW5xxx, ADR 0022), then everything extraction finds.
        var warnings = new List<SignWeaveDiagnostic>(options.Config?.Diagnostics ?? []);
        TargetStrings.Check(ownedAssemblies ?? new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default) { compilation.Assembly }, options.Config, warnings);
        var discovery = Discovery.Run(compilation, ownedAssemblies);
        warnings.AddRange(discovery.Warnings);
        // SW1001 is about a surface. Without a hub no SignalR payload exists whose naming could be
        // wrong, and without a controller no REST one, so the warning would have no effect (#191).
        // The same holds for a naming policy that cannot be evaluated (SW1003), and for anything
        // reported about the hubs' options.
        var hubJsonWarnings = json.HubWarnings.ToHashSet(ReferenceEqualityComparer.Instance);
        warnings.AddRange(jsonWarnings.Where(w => hubJsonWarnings.Contains(w)
            ? discovery.Hubs.Count > 0
            : (w.Descriptor != DiagnosticCatalog.NoJsonRegistration && w.Descriptor != DiagnosticCatalog.NamingPolicyUnreadable) || discovery.Controllers.Count > 0));

        // Minimal API endpoints are not read; a backend that has some is told so, once (#60).
        if (Analysis.MinimalApiDetector.Report(compilation) is { } minimalApis)
            warnings.Add(minimalApis);

        var registry = new TypeRegistry { RestPropertyNaming = serialization.Rest.PropertyNaming };
        // Records the decisions only where they are to be explained (#83).
        var filter = new FilterContext(options.Target, options.Config) { Recorder = options.Explain ? new FilterRecorder(options.ProjectDirectory) : null };

        // What the backend answers app-wide (ADR 0032). Without a controller no operation exists
        // that it could apply to, so nothing is read and nothing is reported.
        var appResponses = discovery.Controllers.Count > 0
            ? Analysis.AppResponsesDetector.Detect(compilation, options.Config?.Responses, warnings)
            : Analysis.AppResponses.None;

        // The services the container injects into an action or a hub method without [FromServices] (#229, #252).
        var services = discovery.Controllers.Count + discovery.Hubs.Count > 0
            ? Analysis.ServiceRegistrationDetector.Detect(compilation)
            : Analysis.ServiceRegistrations.None;
        if (services.Unread.Count > 0)
        {
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.ServiceNotProven,
                "services",
                $"The backend registers services in a way that is not read ({string.Join(", ", services.Unread)}): the type is in a variable, or types are found by scanning assemblies. "
                + "The registrations that were read may be incomplete, so a service of a concrete class that an action or a hub method takes without an attribute may be taken for a parameter of the request. "
                + "Mark such a parameter [FromServices]."));
        }

        // A global arm's body is a response type like any other, although no action names it.
        var globalArmTypes = appResponses.Global.Where(g => g.Type is not null).SelectMany(g => CollectNamedTypes(g.Type!)).ToList();
        // The walk starts from every action and hub method, whatever the target leaves out: the
        // extractors below read the definitions, and only their result says what is emitted.
        // What nothing emitted references is removed once they have run (#176).
        // The actions' own source, for the statuses their return statements answer (#298) and
        // for what a result type of the backend's own declares about itself (#333).
        var semanticModels = new Analysis.SemanticModels(compilation);
        var seedTypes = CollectSeedTypes(discovery, appResponses.ResponseMetadataFilters, semanticModels)
            .Concat(globalArmTypes)
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        TypeGraphWalker.Walk(seedTypes, registry, serialization, compilation, filter, ownedAssemblies, warnings, json.RestEnumNaming);

        // Extracting REST/Hub also registers their parameter/return types via TypeRefBuilder,
        // but TypeGraphWalker has already visited them. Run extraction last to keep the
        // registry stable.
        // Each resource/hub keeps its source class's full name alongside, for the collision report.
        // The key wins over the source, and with it goes the warning about what could not be read
        // there; without a controller no path exists that the switch could change (#361).
        var lowercaseUrls = options.Config?.RouteOptions?.LowercaseUrls
            ?? (discovery.Controllers.Count > 0 && Analysis.RouteOptionsDetector.LowercaseUrls(compilation, warnings));
        // The same for the action's name in a path (#380), read only where a path of the client depends on it.
        var suppressAsyncSuffix = options.Config?.RouteOptions?.SuppressAsyncSuffixInActionNames
            ?? (discovery.Controllers.Where(c => filter.Resolve(c).IsIncluded).Select(RouteTokens.ActionWithAsyncSuffix).FirstOrDefault(action => action is not null) is not { } suffixed
                || Analysis.AsyncSuffixDetector.IsSuppressed(compilation, $"{suffixed.ContainingType.Name}.{suffixed.Name}", warnings));
        var httpJsonOperations = new List<string>();
        // Queries and mutations (ADR 0039): over every action, whatever the target leaves out.
        var classifier = OperationClassifier.Classify(
            discovery.Controllers, ownedAssemblies ?? (IEnumerable<IAssemblySymbol>)[compilation.Assembly], options.Config?.Operations, warnings, semanticModels);
        var reachedGlobals = new HashSet<Analysis.GlobalResponse>();
        // Read only for a backend that has an optional body.
        var sharedRoutes = new Lazy<SharedRoutes>(() => SharedRoutes.Of(discovery.Controllers, suppressAsyncSuffix));
        var restBySource = discovery.Controllers
            .Select(c => (SourceName: c.ToDisplayString(), Resource: RestExtractor.Extract(
                c, registry, filter, lowercaseUrls, warnings, httpJsonOperations, appResponses,
                suppressAsyncSuffix: suppressAsyncSuffix,
                services: services, classifier: classifier, models: semanticModels, reachedGlobals: reachedGlobals, sharedRoutes: sharedRoutes)))
            .Where(r => r.Resource is not null)
            .Select(r => (r.SourceName, Resource: r.Resource!))
            // A controller left without operations for this target emits no client at all (#118).
            .Where(r => r.Resource.Operations.Count > 0)
            .OrderBy(r => r.Resource.Name, StringComparer.Ordinal)
            .ToList();

        HttpJsonOptions.Check(serialization.Rest, json.HttpResults, httpJsonOperations, warnings, json.RestEnumNaming, json.HttpEnumNaming);
        ReportGlobalsReachingNothing(appResponses.Global, reachedGlobals, warnings);
        // A body of an entry with scope: answered is one of a global arm where the entry reached an
        // operation (#358); elsewhere the client is what it is without the entry.
        var appliedGlobalArmTypes = appResponses.Global
            .Where(g => g.Type is not null && (!g.OnlyWhereAnswered || reachedGlobals.Contains(g)))
            .SelectMany(g => CollectNamedTypes(g.Type!))
            .ToList();

        // A controller of a referenced project that the target generates, although the backend
        // changes its application parts in code that is not read (#259).
        var generatedControllers = restBySource.Select(r => r.SourceName).ToHashSet(StringComparer.Ordinal);
        // Once per referenced project, for the projects whose controllers the target generates.
        foreach (var project in discovery.PartsNotRead
            .Where(c => generatedControllers.Contains(c.ToDisplayString()))
            .GroupBy(c => c.ContainingAssembly, SymbolEqualityComparer.Default)
            .OrderBy(g => g.Key!.Name, StringComparer.Ordinal))
        {
            warnings.Add(Discovery.BuildPartsNotReadDiagnostic((IAssemblySymbol)project.Key!, project.ToList()));
        }

        // What the app's fallback policy requires guards a hub without attributes as well (#46).
        // What cannot be read of it is reported for the operations (SW2009), where it is read too.
        var hubFallback = discovery.Hubs.Count > 0
            ? Analysis.AppAuthorizationDetector.Detect(compilation, new List<SignWeaveDiagnostic>(), options.Config?.Responses?.ResolveFallbackAuthorization(), SignWeave.Config.RequiredAuthorization.None).Fallback
            : SignWeave.Config.RequiredAuthorization.None;
        var hubsBySource = discovery.Hubs
            .Select(h => (SourceName: h.HubClass.ToDisplayString(), Hub: HubExtractor.Extract(h, registry, filter, warnings, services), Discovery: h))
            .Where(h => h.Hub is not null)
            // A result or an event that contains an async stream closes the connection (#175).
            .Select(h => (h.SourceName, Hub: HubStreamPayloads.Apply(h.Hub!, h.Discovery, warnings), h.Discovery))
            // What connecting and each invocation require (#46).
            .Select(h => (h.SourceName, Hub: HubAuthorizationReader.Apply(h.Hub, h.Discovery, hubFallback)))
            // What SignalR writes by its runtime type with another discriminator is left out (#67).
            .Select(h => (h.SourceName, Hub: HubPolymorphicPayloads.Apply(h.Hub, h.SourceName[(h.SourceName.LastIndexOf('.') + 1)..], registry, warnings)))
            // Likewise a hub with nothing to call and nothing to receive: no client, no connection (#118).
            .Where(h => h.Hub.ServerMethods.Count + h.Hub.ReceiverMethods.Count > 0)
            .OrderBy(h => h.Hub.Name, StringComparer.Ordinal)
            .ToList();

        // A hub member that reaches a type REST uses too and the hubs write otherwise would be
        // typed wrongly; it is left out (#62, ADR 0036).
        var surfaces = JsonSurfaceAnalysis.Prepare(
            registry, filter, serialization, json.RestEnumNaming, json.SignalREnumNaming, hubsBySource.Select(h => h.Hub), compilation, ownedAssemblies);
        hubsBySource = surfaces.LeaveOutDiffering(
                restBySource.Select(r => r.Resource), appliedGlobalArmTypes.Select(registry.GetOrCreateId), hubsBySource, json.BothKnown,
                mirrorsWire: !filter.RenamesProperties, warnings)
            .Where(h => h.Hub.ServerMethods.Count + h.Hub.ReceiverMethods.Count > 0)
            .ToList();

        // A form field that binding leaves at its default is optional, unless its DTO is a JSON
        // payload as well (#262): that is only known once every payload is.
        var formChecked = TypeDirectionAnalysis.ApplyFormDefaults(registry, restBySource.Select(r => r.Resource).ToList(), hubsBySource.Select(h => h.Hub));
        restBySource = restBySource.Zip(formChecked, (r, resource) => (r.SourceName, Resource: resource)).ToList();

        // A member model binding reads from one text is a string the client sends, where the
        // client's type can hold it; that too is only known once every payload is (#315).
        var textChecked = TypeDirectionAnalysis.ApplyTextMembers(
            registry, restBySource.Select(r => r.Resource).ToList(), hubsBySource.Select(h => h.Hub), appliedGlobalArmTypes.Select(registry.GetOrCreateId),
            dotNet: filter.Adapter == SignWeave.Config.Adapters.DotNet, warnings);
        restBySource = restBySource.Zip(textChecked, (r, resource) => (r.SourceName, Resource: resource)).ToList();

        // An enum that model binding reads through a type converter of its own (#311).
        EnumTextCheck.Report(registry, restBySource.Select(r => r.Resource), warnings);

        // A client without any operation is legitimate for a backend that loads cleanly, but it is
        // most often the wrong project or patterns that match nothing; it is said, not passed over (#260).
        if (restBySource.Count == 0 && hubsBySource.Count == 0)
            warnings.Add(NothingToGenerate(options, discovery));

        // What resolving the attributes had to say: a new name that cannot be one, a form member
        // the target cannot rename (#56).
        warnings.AddRange(filter.Diagnostics);

        // Every extractor has asked about the symbols it reads; an attribute on any other one has
        // no effect, which is said instead of passed over (#56).
        AttributeEffects.Check(ownedAssemblies ?? (IEnumerable<IAssemblySymbol>)[compilation.Assembly], filter, discovery, warnings);

        // A renames entry of the target that names no type of the backend renames nothing (#85).
        filter.ReportUnmatchedRenames(ownedAssemblies ?? (IEnumerable<IAssemblySymbol>)[compilation.Assembly], warnings);

        // A type is emitted when something emitted references it, or when it is included
        // explicitly (#176). This comes before the well-known types and the collision check,
        // which are both about what is emitted for this target.
        UnreferencedTypes.Remove(
            registry, filter.TargetName, restBySource.Select(r => r.Resource), hubsBySource.Select(h => h.Hub),
            appliedGlobalArmTypes.Select(registry.GetOrCreateId), warnings);

        // Well-known framework types (ProblemDetails, …) enter the model only once referenced (ADR 0016).
        WellKnownTypes.RegisterReferenced(registry, filter, restBySource.Select(r => r.Resource), hubsBySource.Select(h => h.Hub), serialization.Rest.NumberFormat);

        // A type only hubs use follows the hubs' JSON options (#62, ADR 0036).
        surfaces.Apply(restBySource.Select(r => r.Resource), hubsBySource.Select(h => h.Hub), appliedGlobalArmTypes.Select(registry.GetOrCreateId), warnings);

        // A ProblemDetails subclass that the problem writer writes without its own members has
        // them optional (#352). After the hubs' surfaces are compared: what the problem writer
        // drops is no difference of the JSON options, and the type is one for both.
        ProblemSubclassMembers.Apply(registry);

        // Every type that is left says in which directions it is used, and what crosses the
        // wire in none of them goes (ADR 0033).
        TypeDirectionAnalysis.Apply(
            registry, filter.TargetName, restBySource.Select(r => r.Resource), hubsBySource.Select(h => h.Hub),
            appliedGlobalArmTypes.Select(registry.GetOrCreateId), warnings);

        // A renamed member of a hub payload has one explicit wire name, which is wrong for one
        // surface where the two serializers name it differently (#56).
        // Where one of the two contexts is a guess (SW1001), a difference is no fact (ADR 0036).
        if (json.BothKnown)
            HubPayloadRenames.Apply(registry, hubsBySource.Select(h => h.Hub), serialization, warnings);

        var types = registry.SnapshotOrdered();

        // Fail before building the model if two emitted identifiers would clash for this target (#54).
        // A source of a referenced project can be left out with the target's exclude (#259).
        var assemblyOfSource = new Dictionary<string, IAssemblySymbol>(StringComparer.Ordinal);
        var controllerNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var controller in discovery.Controllers)
        {
            assemblyOfSource.TryAdd(controller.ToDisplayString(), controller.ContainingAssembly);
            controllerNames.TryAdd(controller.ToDisplayString(), OperationClassifier.FullName(controller));
        }
        foreach (var hub in discovery.Hubs)
            assemblyOfSource.TryAdd(hub.HubClass.ToDisplayString(), hub.HubClass.ContainingAssembly);
        foreach (var type in types)
        {
            var id = type.Id.Value.EndsWith(":union", StringComparison.Ordinal) ? type.Id.Value[..^":union".Length] : type.Id.Value;
            if (registry.SymbolFor(new TypeId(id)) is { } symbol)
                assemblyOfSource.TryAdd(id, symbol.ContainingAssembly);
        }
        string? ReferencedProjectOf(string source)
            => assemblyOfSource.TryGetValue(source, out var assembly) && !SymbolEqualityComparer.Default.Equals(assembly, compilation.Assembly) ? assembly.Name : null;
        NameCollisionValidator.Validate(filter.TargetName, filter.Adapter, types, restBySource, hubsBySource, ReferencedProjectOf);

        var model = new Model
        {
            Header = new ModelHeader
            {
                GeneratorVersion = options.GeneratorVersion,
                SourceProjectName = options.SourceProjectName,
                ExtractedAt = DateTimeOffset.UtcNow,
                SourceCommitSha = null,
            },
            Types = types,
            Hubs = hubsBySource.Select(h => h.Hub).ToList(),
            Rest = restBySource.Select(r => r.Resource).ToList(),
            Serialization = serialization,
        };

        // Which bodies of an arm a client can tell apart, now that every type is known (#269).
        model = BodyForms.Apply(model, registry, DerivedTypes.Of(compilation, ownedAssemblies), warnings, options.Config?.Responses?.ProblemDiscriminator);

        // Last pass: no reference may point at a type without a definition (#45, ADR 0021).
        model = DanglingReferences.Repair(
            model, id => WhyMissing(id, registry, filter, compilation, ownedAssemblies), warnings);

        return new ExtractionResult(model, warnings)
        {
            // Types the model reads that the compilation cannot resolve (#260); a project load fails on them.
            Unresolved = ModelTypeScan.Find(compilation, discovery, registry.Symbols, ownedAssemblies),
            ControllerNames = restBySource.Select(r => controllerNames[r.SourceName]).ToList(),
            Explanation = filter.Recorder?.Explain(
                filter.TargetName, filter.Adapter, options.Config?.FindTarget(options.Target), model, restBySource, hubsBySource, discovery, warnings, compilation.Assembly, classifier),
        };
    }

    /// <summary>
    /// <c>SW5002</c> for an entry of <c>responses.global</c> with <c>scope: answered</c> (#358)
    /// whose statuses, some or all, reach no operation of the target: none answers them without a
    /// global declaration in a way the entry's arm is applied to, so the entry changes nothing there. Once per entry, naming them.
    /// </summary>
    private static void ReportGlobalsReachingNothing(
        IReadOnlyList<Analysis.GlobalResponse> global, IReadOnlySet<Analysis.GlobalResponse> reached, List<SignWeaveDiagnostic> warnings)
    {
        foreach (var entry in global.Where(g => g.OnlyWhereAnswered && g.Entry is not null && !reached.Contains(g)).GroupBy(g => g.Entry!.Value).OrderBy(g => g.Key))
        {
            var statuses = entry.Select(g => g.StatusCode).Order().ToList();
            var named = statuses.Count == 1
                ? $"status {statuses[0]}"
                : $"statuses {string.Join(", ", statuses.Take(statuses.Count - 1))} and {statuses[^1]}";
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.IneffectiveConfigKey,
                $"responses.global[{entry.Key}]",
                $"has no effect for {named}: with scope: answered the entry reaches only an operation that answers the status without it "
                + "(an arm of the action, model validation's 400, a 401 or 403 that authorization derives, a status its return statements write), "
                + "and no operation of the client does. Delete the status, or the scope where every operation can be answered with it."));
        }
    }

    private static SignWeaveDiagnostic NothingToGenerate(ExtractionOptions options, DiscoveryResult discovery)
    {
        var subject = string.IsNullOrEmpty(options.SourceProjectName) ? "backend" : options.SourceProjectName;
        var found = discovery.Controllers.Count + discovery.Hubs.Count;
        if (found == 0)
        {
            return new SignWeaveDiagnostic(
                DiagnosticCatalog.NothingToGenerate,
                subject,
                "No controller and no hub was found in the project or the projects it references, so the client has no operation. "
                + "Check that --project (or the SignWeaveBackend item) names the web project that has them, not a class library or a test project. "
                + "A controller is a public class whose name ends with Controller or that has [ApiController] or [Controller] (ControllerBase has it); a hub derives from Hub. "
                + "Minimal API endpoints are not read.");
        }

        var block = options.Config?.FindTarget(options.Target);
        string Patterns(string key, IReadOnlyList<string>? patterns)
            => patterns is { Count: > 0 } ? $" {key}: {string.Join(", ", patterns.Select(p => $"'{p}'"))}." : "";
        var filters = Patterns("include", block?.Include) + Patterns("exclude", block?.Exclude);
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.NothingToGenerate,
            subject,
            $"{discovery.Controllers.Count} controller(s) and {discovery.Hubs.Count} hub(s) were found, and target '{options.Target}' generates none of them, so the client has no operation."
            + (filters.Length > 0 ? $" The target's patterns may leave them all out:{filters}" : "")
            + " `signweave inspect --explain` says for each why it is not in the client.");
    }

    private static string WhyMissing(
        TypeId id, TypeRegistry registry, FilterContext filter, Compilation compilation, IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        if (registry.SymbolFor(id) is not { } symbol)
            return "no definition was extracted";

        var owned = ownedAssemblies?.Contains(symbol.ContainingAssembly)
            ?? SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, compilation.Assembly);
        if (!owned)
            return "a framework or package type outside the source projects (ADR 0014)";

        var decision = filter.Resolve(symbol);
        if (!decision.IsIncluded)
            return $"excluded by {decision.Reason}";
        return TypeRegistry.IsEndless(id)
            ? "a collection that holds itself, or derives from one that does, has no finite list or map (ADR 0042)"
            : "no definition was extracted";
    }

    private static IEnumerable<INamedTypeSymbol> CollectSeedTypes(DiscoveryResult discovery, bool responseMetadataFilters, Analysis.SemanticModels models)
    {
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);

        foreach (var controller in discovery.Controllers)
        {
            // The controller's own methods, and the actions it has from its base classes (#47).
            var methods = controller.GetMembers().OfType<IMethodSymbol>()
                .Concat(ControllerActions.Methods(controller))
                .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default);
            foreach (var method in methods)
            {
                if (method.MethodKind != MethodKind.Ordinary)
                    continue;

                // A form DTO is never emitted (its members become form fields, ADR 0026); the types of
                // its values are, e.g. an enum field.
                var form = FormFields.Read(method);
                var seeds = method.Parameters.Where(p => form?.Parameters.Contains(p) != true).Select(p => p.Type)
                    .Concat(form?.Fields.Where(f => f.Kind == FormFieldKind.Value).Select(f => f.Type) ?? []);
                foreach (var seed in seeds)
                    foreach (var n in CollectNamedTypes(seed))
                        if (seen.Add(n))
                            yield return n;

                foreach (var n in CollectNamedTypes(method.ReturnType))
                    if (seen.Add(n))
                        yield return n;

                // Bodies named only in response annotations (ADR 0019).
                foreach (var annotated in ResponseAnnotations.ReferencedTypes(method, controller))
                    foreach (var n in CollectNamedTypes(annotated))
                        if (seen.Add(n))
                            yield return n;

                // Bodies named only in what a result type of the backend's own declares (#333).
                foreach (var declared in OwnResultMetadata.ReferencedTypes(method.ReturnType, models))
                    foreach (var n in CollectNamedTypes(declared))
                        if (seen.Add(n))
                            yield return n;

                // Bodies named only in the API convention that applies to the action (#307).
                foreach (var conventional in ApiConventions.ReferencedTypes(method, controller, RestExtractor.IsApiController(controller), responseMetadataFilters))
                    foreach (var n in CollectNamedTypes(conventional))
                        if (seen.Add(n))
                            yield return n;
            }
        }

        foreach (var hub in discovery.Hubs)
        {
            foreach (var method in HubExtractor.InvocableMethods(hub.HubClass))
            {
                foreach (var type in HubExtractor.SignatureTypes(method))
                    foreach (var n in CollectNamedTypes(type))
                        if (seen.Add(n))
                            yield return n;
            }

            foreach (var declared in HubExtractor.DeclaredEvents(hub.HubClass))
                foreach (var type in declared.ArgumentTypes)
                    foreach (var n in CollectNamedTypes(type))
                        if (seen.Add(n))
                            yield return n;

            if (hub.ReceiverInterface is not null)
            {
                foreach (var n in CollectNamedTypes(hub.ReceiverInterface))
                    if (seen.Add(n))
                        yield return n;

                foreach (var method in HubExtractor.ReceiverMethods(hub.ReceiverInterface))
                {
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

/// <summary>The extracted model and the diagnostics reported on the way (ADR 0021).</summary>
public sealed record ExtractionResult(Model Model, IReadOnlyList<SignWeaveDiagnostic> Diagnostics)
{
    /// <summary>Why each considered symbol is in the client or not; only with <see cref="ExtractionOptions.Explain"/> (#83).</summary>
    public FilterExplanation? Explanation { get; init; }

    /// <summary>
    /// The full names of the controllers behind <see cref="Model.Rest"/>, in the same order, as the
    /// filter patterns match them (#409). The model has only the names of their clients.
    /// </summary>
    internal IReadOnlyList<string> ControllerNames { get; init; } = [];

    /// <summary>The types the model reads that the compilation cannot resolve (#260).</summary>
    internal IReadOnlyList<UnresolvedModelType> Unresolved { get; init; } = [];

    /// <summary>The diagnostics as <c>Subject: Message</c> lines, without their codes.</summary>
    public IReadOnlyList<string> Warnings => Diagnostics.Select(d => d.Text).ToList();
}
