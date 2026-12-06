using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using OperationKind = SignWeave.Core.IR.OperationKind;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Why each type, controller, action, hub, hub method and event that the extraction considered
/// for a target is in its client or not (#83, ADR 0004 addendum): the rule that decided it, with
/// where the rule stands. Produced only when <see cref="ExtractionOptions.Explain"/> is set; the
/// generation path records nothing.
/// </summary>
/// <param name="Target">The target the extraction ran for.</param>
/// <param name="Adapter">Its adapter.</param>
/// <param name="Symbols">One entry per symbol, sorted by <see cref="ExplainedSymbol.Symbol"/>.</param>
public sealed record FilterExplanation(string Target, string Adapter, IReadOnlyList<ExplainedSymbol> Symbols);

/// <summary>What is said about one symbol.</summary>
public sealed record ExplainedSymbol
{
    /// <summary><c>type</c>, <c>controller</c>, <c>action</c>, <c>hub</c>, <c>hub method</c> or <c>event</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>The full name; of a member, its type's full name and its name (<c>MyApp.OrdersController.Get</c>).</summary>
    public required string Symbol { get; init; }

    /// <summary><c>generated</c>, <c>excluded</c> (a filter left it out) or <c>left out</c> (the filters keep it, something after them does not).</summary>
    public required string Status { get; init; }

    /// <summary>
    /// The rule, as a token: the filter's (<c>Attribute:ClientExclude</c>, <c>Attribute:ClientInclude</c>,
    /// <c>Config:Exclude</c>, <c>Config:NotInIncludeSet</c>, <c>Config:Include</c>,
    /// <c>Config:IncludeByName</c>, <c>Default</c>), <c>Inherited</c> for a member that follows its
    /// type, or what left out an included symbol: <c>Diagnostic</c>, <c>Unreferenced</c>, <c>Empty</c>.
    /// </summary>
    public required string Rule { get; init; }

    /// <summary>The rule as a sentence, with where it stands.</summary>
    public required string Because { get; init; }

    /// <summary>The config pattern that decided it, if one did.</summary>
    public string? Pattern { get; init; }

    /// <summary>Where the attribute that decided it stands (<c>File.cs:12</c>), if one did.</summary>
    public string? Location { get; init; }

    /// <summary>The project it is declared in, where that is a project the backend references; null for the backend's own.</summary>
    public string? Project { get; init; }

    /// <summary>The client's name for it, where it is renamed.</summary>
    public string? RenamedTo { get; init; }

    /// <summary>Where the new name comes from: <c>[ClientRename] at File.cs:3</c> or <c>targets[web].renames.MyApp.Item</c>.</summary>
    public string? RenameSource { get; init; }

    /// <summary>The codes and messages of the warnings that left it out.</summary>
    public IReadOnlyList<string> Diagnostics { get; init; } = [];

    /// <summary>
    /// Of an action that is an operation: whether it is a query or a mutation and why (ADR 0039),
    /// once per controller that serves it (an action of a base class may have several). Null for
    /// any other symbol.
    /// </summary>
    public IReadOnlyList<ExplainedOperation>? Operations { get; init; }
}

/// <summary>How an action's operation is classified (ADR 0039), whether the action is generated or not.</summary>
public sealed record ExplainedOperation
{
    /// <summary>The full name of the controller the action is served under, which the <c>operations</c> patterns name it by.</summary>
    public required string Controller { get; init; }

    /// <summary>The operation's HTTP method, in upper case.</summary>
    public required string Method { get; init; }

    /// <summary><c>query</c> or <c>mutation</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>
    /// The rule, as a token: <c>Default</c> (the HTTP method), <c>Navigation</c> (a safe method's
    /// action that answers only with navigations, a mutation: #335), <c>Attribute:ClientQuery</c>,
    /// <c>Attribute:ClientMutation</c>, <c>Config:Queries</c>, <c>Config:Mutations</c>.
    /// </summary>
    public required string Rule { get; init; }

    /// <summary>The rule as a sentence, with where it stands.</summary>
    public required string Because { get; init; }

    /// <summary>The <c>operations</c> pattern that decided it, if one did.</summary>
    public string? Pattern { get; init; }

    /// <summary>Where the attribute that decided it stands (<c>File.cs:12</c>), if one did.</summary>
    public string? Location { get; init; }
}

/// <summary>
/// Collects what the filters decided while an explaining extraction runs (#83). The extractors
/// call it through <see cref="FilterContext.Recorder"/>, which is null on the generation path.
/// </summary>
internal sealed class FilterRecorder
{
    /// <param name="projectDirectory">What the locations are relative to; null: the paths as they are.</param>
    public FilterRecorder(string? projectDirectory) => _projectDirectory = projectDirectory;

    private readonly string? _projectDirectory;

    private sealed record Decided(ISymbol Symbol, FilterDecision Decision, string? RenameSource, FilterDecision? Inherited);

    private readonly Dictionary<ISymbol, Decided> _decided = new(SymbolEqualityComparer.Default);
    private readonly List<ISymbol> _order = [];
    private readonly Dictionary<ISymbol, List<(RestMethod Method, string Path)>> _operations = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<ISymbol, List<(string Hub, string Name, bool Event)>> _hubMembers = new(SymbolEqualityComparer.Default);

    /// <summary>The first decision about a symbol; a later one (a repeated lookup) is the same.</summary>
    public void Type(INamedTypeSymbol symbol, FilterDecision decision, string? renameSource)
        => Add(new Decided(symbol.OriginalDefinition, decision, renameSource, Inherited: null));

    /// <summary>A member's decision, and the type's when the member has no include or exclude of its own.</summary>
    public void Member(ISymbol member, FilterDecision decision, string? renameSource, FilterDecision? inherited)
        => Add(new Decided(member.OriginalDefinition, decision, renameSource, inherited));

    private void Add(Decided decided)
    {
        if (_decided.TryAdd(decided.Symbol, decided) && !_refused.ContainsKey(decided.Symbol))
            _order.Add(decided.Symbol);
    }

    private readonly Dictionary<ISymbol, List<SignWeaveDiagnostic>> _refused = new(SymbolEqualityComparer.Default);

    /// <summary>A member the extractor leaves out before any filter asks about it, with the warning that says why.</summary>
    public void Refused(ISymbol member, SignWeaveDiagnostic diagnostic)
    {
        var symbol = member.OriginalDefinition;
        if (!_refused.ContainsKey(symbol) && !_decided.ContainsKey(symbol))
            _order.Add(symbol);
        Of(_refused, symbol).Add(diagnostic);
    }

    /// <summary>An operation the extractor built from an action.</summary>
    public void Operation(IMethodSymbol action, RestMethod method, string path)
        => Of(_operations, action).Add((method, path));

    /// <summary>A hub method or event the extractor built, by the hub it is generated for and its name on the wire.</summary>
    public void HubMember(INamedTypeSymbol hub, IMethodSymbol member, string invocationName, bool isEvent)
        => Of(_hubMembers, member).Add((hub.Name, invocationName, isEvent));

    private static List<T> Of<T>(Dictionary<ISymbol, List<T>> map, ISymbol symbol)
    {
        if (!map.TryGetValue(symbol.OriginalDefinition, out var list))
            map[symbol.OriginalDefinition] = list = [];
        return list;
    }

    /// <summary>The explanation of what was decided, against the model the extraction produced.</summary>
    public FilterExplanation Explain(
        string target,
        string adapter,
        TargetConfig? config,
        Model model,
        IReadOnlyList<(string SourceName, RestResource Resource)> rest,
        IReadOnlyList<(string SourceName, HubContract Hub)> hubs,
        DiscoveryResult discovery,
        IReadOnlyList<SignWeaveDiagnostic> warnings,
        IAssemblySymbol entryAssembly,
        OperationClassifier? classifier = null)
    {
        classifier ??= OperationClassifier.None;
        var controllers = discovery.Controllers.Select(c => c.OriginalDefinition).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
        var hubClasses = discovery.Hubs.Select(h => h.HubClass.OriginalDefinition).ToHashSet<ISymbol>(SymbolEqualityComparer.Default);
        var typeIds = model.Types.Select(t => t.Id.Value).ToHashSet(StringComparer.Ordinal);
        var generatedControllers = rest.Select(r => r.SourceName).ToHashSet(StringComparer.Ordinal);
        var generatedHubs = hubs.ToDictionary(h => h.SourceName[(h.SourceName.LastIndexOf('.') + 1)..], h => h.Hub, StringComparer.Ordinal);
        // A streaming operation is generated in every target, as a member with its URL only (#272).
        var allOperations = rest.SelectMany(r => r.Resource.Operations).ToList();
        var operations = allOperations.Select(o => (o.Method, o.Path)).ToHashSet();
        var streams = allOperations.Where(o => o.IsStreaming).Select(o => (o.Method, o.Path)).ToHashSet();

        var symbols = new List<ExplainedSymbol>();
        foreach (var symbol in _order)
        {
            var kind = KindOf(symbol, controllers, hubClasses);
            var name = NameOf(symbol);
            if (!_decided.TryGetValue(symbol, out var decided))
            {
                var about = _refused[symbol].Select(d => $"{d.Code}: {d.Message}").Distinct().ToList();
                symbols.Add(new ExplainedSymbol
                {
                    Kind = kind,
                    Symbol = name,
                    Project = ProjectOf(symbol, entryAssembly),
                    Status = "left out",
                    Rule = "Diagnostic",
                    Because = $"SignalR refuses it, so the extraction leaves it out before any filter, with {string.Join(", ", _refused[symbol].Select(d => d.Code).Distinct())}.",
                    Diagnostics = about,
                });
                continue;
            }

            var entry = Decision(kind, decided, target, config);
            if (decided.Decision.IsIncluded)
            {
                var generated = kind switch
                {
                    "type" => symbol is INamedTypeSymbol type && typeIds.Contains(TypeIdOf(type)),
                    "controller" => generatedControllers.Contains(((INamedTypeSymbol)symbol).ToDisplayString()),
                    "hub" => generatedHubs.ContainsKey(symbol.Name),
                    "action" => _operations.TryGetValue(symbol, out var built) && built.Any(operations.Contains),
                    _ => _hubMembers.TryGetValue(symbol, out var members) && members.Any(m => generatedHubs.TryGetValue(m.Hub, out var hub)
                        && (m.Event ? hub.ReceiverMethods : hub.ServerMethods).Any(h => (h.InvocationName ?? h.Name) == m.Name)),
                };
                if (!generated)
                    entry = LeftOut(entry, kind, symbol, warnings);
                else if (kind == "action" && _operations[symbol].Any(streams.Contains))
                    entry = UrlOnly(entry, symbol, warnings);
            }
            symbols.Add(entry with { Symbol = name, Project = ProjectOf(symbol, entryAssembly), Operations = kind == "action" ? Classification(symbol, classifier) : null });
        }

        // The members of an excluded controller or hub, which nothing asked about: they go with it.
        foreach (var container in symbols.Where(s => s.Status == "excluded" && s.Kind is "controller" or "hub").ToList())
        {
            var type = _order.OfType<INamedTypeSymbol>().First(t => NameOf(t) == container.Symbol);
            var members = container.Kind == "controller" ? ControllerActions.Methods(type) : HubExtractor.InvocableMethods(type);
            foreach (var member in members.Where(m => !_decided.ContainsKey(m.OriginalDefinition) && !_refused.ContainsKey(m.OriginalDefinition)))
            {
                symbols.Add(new ExplainedSymbol
                {
                    Kind = container.Kind == "controller" ? "action" : "hub method",
                    Symbol = NameOf(member.OriginalDefinition),
                    Status = "excluded",
                    Rule = "Inherited",
                    Because = $"Its {container.Kind} {container.Symbol} is excluded: {Lower(container.Because)}.",
                    Pattern = container.Pattern,
                    Project = container.Project,
                    Operations = container.Kind == "controller" ? Classification(member, classifier) : null,
                });
            }
        }

        return new FilterExplanation(target, adapter, symbols.OrderBy(s => s.Symbol, StringComparer.Ordinal).ThenBy(s => s.Kind, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Whether the action is a query or a mutation under each controller that serves it, and why
    /// (ADR 0039); null for an action that is no operation.
    /// </summary>
    private List<ExplainedOperation>? Classification(ISymbol action, OperationClassifier classifier)
    {
        var classified = classifier.Of(action);
        if (classified.Count == 0)
            return null;

        return classified.Select(c =>
        {
            var verb = c.Method.ToString().ToUpperInvariant();
            var kind = c.Kind == OperationKind.Query ? "query" : "mutation";
            var attribute = c.Rule.StartsWith("Attribute:", StringComparison.Ordinal) ? c.Rule["Attribute:".Length..] : null;
            var location = attribute is null ? null : AttributeLocation(c.Action, attribute + "Attribute");
            var because = c.Rule switch
            {
                "Default" => c.Kind == OperationKind.Query
                    ? $"{verb} is a safe HTTP method, so the action is a query by default."
                    : $"{verb} is not a safe HTTP method, so the action is a mutation by default.",
                "Navigation" => $"{verb} is a safe HTTP method, but the action answers only with a redirect, a challenge, a sign-in or a sign-out (SW2028), "
                    + "so it is a mutation by default: a client does not send it again by itself. A pattern of operations.queries in signweave.yaml, or [ClientQuery] on the action, makes it a query.",
                "Config:Queries" => $"The pattern '{c.Pattern}' of operations.queries makes it a query (it is a {(OperationKinds.ByMethod(c.Method) == OperationKind.Query ? "query" : "mutation")} by its HTTP method, {verb}).",
                "Config:Mutations" => $"The pattern '{c.Pattern}' of operations.mutations makes it a mutation (it is a {(OperationKinds.ByMethod(c.Method) == OperationKind.Query ? "query" : "mutation")} by its HTTP method, {verb}).",
                _ => $"[{attribute}]{At(location)} makes it a {kind}, whatever its HTTP method ({verb}) and the operations patterns say.",
            };
            // An attribute or a pattern on an action that answers only with navigations (#335).
            if (c.Navigates && c.Rule != "Navigation")
                because += " Without it, the action would be a mutation: it answers only with a redirect, a challenge, a sign-in or a sign-out (SW2028).";
            return new ExplainedOperation
            {
                Controller = c.Controller.ToDisplayString(FilterFormat),
                Method = verb,
                Kind = kind,
                Rule = c.Rule,
                Because = because,
                Pattern = c.Pattern,
                Location = location,
            };
        }).ToList();
    }

    private ExplainedSymbol Decision(string kind, Decided decided, string target, TargetConfig? config)
    {
        var decision = decided.Inherited ?? decided.Decision;
        var location = decision.Reason.StartsWith("Attribute:", StringComparison.Ordinal) && decided.Inherited is null
            ? AttributeLocation(decided.Symbol, decision.Reason["Attribute:".Length..] + "Attribute")
            : null;
        var fullName = decided.Symbol is INamedTypeSymbol t ? t.ToDisplayString(FilterFormat) : null;
        string? pattern = null;
        var because = decision.Reason switch
        {
            "Attribute:ClientExclude" => $"[ClientExclude]{At(location)} leaves it out for this target",
            "Attribute:ClientInclude" => $"[ClientInclude]{At(location)} includes it for this target",
            "Config:Exclude" => $"the pattern '{pattern = config?.Exclude.FirstOrDefault(p => fullName is not null && GlobMatcher.Matches(p, fullName))}' of targets[{target}].exclude matches it",
            "Config:NotInIncludeSet" => $"targets[{target}].include has entries ({string.Join(", ", (config?.Include ?? []).Select(p => $"'{p}'"))}), and none matches it",
            "Config:Include" => $"the pattern '{pattern = config?.Include.FirstOrDefault(p => fullName is not null && GlobMatcher.Matches(p, fullName))}' of targets[{target}].include matches it",
            "Config:IncludeByName" => $"targets[{target}].include names it ('{pattern = fullName}'), which keeps it",
            _ => "no attribute and no entry of signweave.yaml decides, and a symbol is included by default",
        };
        if (decided.Inherited is not null)
            because = $"it follows its {(kind == "action" ? "controller" : "hub")}: {because}";

        return new ExplainedSymbol
        {
            Kind = kind,
            Symbol = "",
            Status = decided.Decision.IsIncluded ? "generated" : "excluded",
            Rule = decided.Inherited is not null ? "Inherited" : decision.Reason,
            Because = because[..1].ToUpperInvariant() + because[1..] + ".",
            Pattern = pattern,
            Location = location,
            RenamedTo = decided.Decision.IsIncluded ? decided.Decision.RenamedTo : null,
            RenameSource = decided.Decision.IsIncluded && decided.Decision.RenamedTo is not null ? decided.RenameSource : null,
        };
    }

    /// <summary>What left out a symbol that the filters keep: the warnings about it, or what the kind says.</summary>
    /// <summary>A streaming action of the TypeScript family (#272): generated, as a member that has only its URL.</summary>
    private static ExplainedSymbol UrlOnly(ExplainedSymbol entry, ISymbol symbol, IReadOnlyList<SignWeaveDiagnostic> warnings)
        => entry with
        {
            Because = $"{entry.Because.TrimEnd('.')}. It streams its response, so its member has only its URL and cannot be called (SW2019).",
            Diagnostics = warnings.Where(w => IsAbout(w.Subject, symbol)).Select(w => $"{w.Code}: {w.Message}").Distinct().ToList(),
        };

    private static ExplainedSymbol LeftOut(ExplainedSymbol entry, string kind, ISymbol symbol, IReadOnlyList<SignWeaveDiagnostic> warnings)
    {
        var about = warnings.Where(w => IsAbout(w.Subject, symbol)).Select(w => $"{w.Code}: {w.Message}").Distinct().ToList();
        if (about.Count > 0)
        {
            return entry with
            {
                Status = "left out",
                Rule = "Diagnostic",
                Because = $"The filters keep it ({Lower(entry.Because)}), and the extraction leaves it out with {string.Join(", ", about.Select(a => a[..a.IndexOf(':')]))}.",
                Diagnostics = about,
            };
        }

        var (rule, why) = kind switch
        {
            "type" => ("Unreferenced", "nothing generated for the target references it (#176): [ClientInclude], or an include entry that is its full name, keeps it"),
            "controller" => ("Empty", "none of its actions is left for the target, and a controller without operations gets no client"),
            "hub" => ("Empty", "nothing to call and nothing to receive is left for the target, and such a hub gets no client"),
            _ => ("Empty", "the extraction did not generate it; its controller or hub may be left out, or the warnings of the run say why"),
        };
        return entry with
        {
            Status = "left out",
            Rule = rule,
            Because = $"The filters keep it ({Lower(entry.Because)}), but {why}.",
        };
    }

    /// <summary>Whether a warning's subject names the symbol: its full name, or its type's simple name (with or without Controller and Hub) and its name.</summary>
    private static bool IsAbout(string subject, ISymbol symbol)
    {
        if (symbol is INamedTypeSymbol type)
            return subject == type.ToDisplayString() || subject == type.ToDisplayString(FilterFormat);

        var owner = symbol.ContainingType;
        var suffix = "." + symbol.Name;
        if (!subject.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        var head = subject[..^suffix.Length];
        return head == owner.ToDisplayString() || head == owner.Name || head == Trim(owner.Name, "Controller") || head == Trim(owner.Name, "Hub")
            || head.EndsWith("." + owner.Name, StringComparison.Ordinal);
    }

    /// <summary>A sentence of an entry inside another one: without its capital and its full stop.</summary>
    private static string Lower(string sentence)
        => char.ToLowerInvariant(sentence[0]) + sentence[1..].TrimEnd('.');

    private static string Trim(string name, string suffix)
        => name.EndsWith(suffix, StringComparison.Ordinal) && name.Length > suffix.Length ? name[..^suffix.Length] : name;

    private static string KindOf(ISymbol symbol, HashSet<ISymbol> controllers, HashSet<ISymbol> hubs) => symbol switch
    {
        INamedTypeSymbol when controllers.Contains(symbol) => "controller",
        INamedTypeSymbol when hubs.Contains(symbol) => "hub",
        INamedTypeSymbol => "type",
        _ when symbol.ContainingType.TypeKind == TypeKind.Interface => "event",
        _ when IsHub(symbol.ContainingType) => "hub method",
        _ => "action",
    };

    private static bool IsHub(INamedTypeSymbol type)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.Name == "Hub" && t.ContainingNamespace.ToDisplayString() == "Microsoft.AspNetCore.SignalR")
                return true;
        }
        return false;
    }

    private static string NameOf(ISymbol symbol) => symbol is INamedTypeSymbol type
        ? type.ToDisplayString(FilterFormat)
        : $"{symbol.ContainingType.ToDisplayString(FilterFormat)}.{symbol.Name}";

    /// <summary>Where an attribute of the SignWeave attributes stands on the symbol, as <c>File.cs:line</c>.</summary>
    public string? AttributeLocation(ISymbol symbol, string attributeName)
    {
        var attribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.Name == attributeName && a.AttributeClass.ContainingNamespace.ToDisplayString() == "SignWeave");
        var span = attribute?.ApplicationSyntaxReference?.GetSyntax().GetLocation().GetLineSpan();
        if (span is not { } s || string.IsNullOrEmpty(s.Path))
            return null;
        // Relative to the backend project, with "/" on every system; a file of a referenced project starts with "../".
        var path = _projectDirectory is not null && Path.IsPathRooted(s.Path) ? Path.GetRelativePath(_projectDirectory, s.Path) : s.Path;
        return $"{path.Replace('\\', '/')}:{s.StartLinePosition.Line + 1}";
    }

    /// <summary>The project a symbol is declared in, where it is not the backend's own.</summary>
    private static string? ProjectOf(ISymbol symbol, IAssemblySymbol entryAssembly)
        => SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, entryAssembly) ? null : symbol.ContainingAssembly.Name;

    private static string At(string? location) => location is null ? "" : $" at {location}";

    /// <summary>The id the registry gives a type (<see cref="TypeRegistry.GetOrCreateId"/>), without registering it.</summary>
    private static string TypeIdOf(INamedTypeSymbol type) => type.OriginalDefinition.ToDisplayString(IdFormat);

    private static readonly SymbolDisplayFormat IdFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    /// <summary>The name the filters match a type by (<see cref="FilterContext"/>).</summary>
    private static readonly SymbolDisplayFormat FilterFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
