using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using OperationKind = SignWeave.Core.IR.OperationKind;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Classifies the actions of the backend's controllers as queries or mutations (ADR 0039):
/// <c>[ClientQuery]</c> or <c>[ClientMutation]</c> on the action, else a pattern of
/// <c>operations.queries</c> or <c>operations.mutations</c>, else the HTTP method
/// (<see cref="OperationKinds.ByMethod"/>), but a safe method's action that answers only with a
/// redirect, a challenge, a sign-in or a sign-out is a mutation (#335, <see cref="NavigationResults"/>).
/// </summary>
/// <remarks>
/// The classification is the backend's and the same for every target, so it is settled over every
/// action of every controller, whatever a target's filters leave out; each target's extraction
/// reports the same diagnostics, which a run reports once. An action is named by the controller
/// it is served under, as an operation is: an action of a base class is
/// <c>MyApp.Api.ItemsController.List</c> under <c>ItemsController</c>.
/// </remarks>
internal sealed class OperationClassifier
{
    private const string QueryAttribute = "SignWeave.ClientQueryAttribute";
    private const string MutationAttribute = "SignWeave.ClientMutationAttribute";

    /// <summary>How one action is classified and why.</summary>
    /// <param name="Controller">The controller the action is served under.</param>
    /// <param name="Action">The action's method.</param>
    /// <param name="Method">The HTTP method of its operation.</param>
    /// <param name="Kind">The classification.</param>
    /// <param name="Rule">
    /// <c>Default</c>, <c>Navigation</c> (a safe method's action that answers only with
    /// navigations, a mutation: #335), <c>Attribute:ClientQuery</c>, <c>Attribute:ClientMutation</c>,
    /// <c>Config:Queries</c> or <c>Config:Mutations</c>.
    /// </param>
    /// <param name="Pattern">The pattern that decided it, for a <c>Config:</c> rule.</param>
    /// <param name="Navigates">
    /// Whether the <c>Navigation</c> rule applies to the action (#335), whatever classifies it: on
    /// such an action <c>[ClientMutation]</c> and a pattern of <c>operations.mutations</c> pin the
    /// kind, and <c>[ClientQuery]</c> and a pattern of <c>operations.queries</c> change it, so none
    /// of them is reported as without effect.
    /// </param>
    public sealed record Classified(INamedTypeSymbol Controller, IMethodSymbol Action, RestMethod Method, OperationKind Kind, string Rule, string? Pattern, bool Navigates);

    private readonly Dictionary<ISymbol, Dictionary<ISymbol, Classified>> _byController = new(SymbolEqualityComparer.Default);

    private OperationClassifier()
    {
    }

    /// <summary>Nothing classified otherwise than by the HTTP method: a model built without the classifier.</summary>
    public static OperationClassifier None { get; } = new();

    /// <summary>
    /// The classification of an action's operation, or null where the HTTP method decides,
    /// which is <see cref="OperationKinds.ByMethod"/> of the operation's method. A safe method's
    /// action that answers only with navigations is a mutation (#335).
    /// </summary>
    public OperationKind? KindOf(INamedTypeSymbol controller, IMethodSymbol action)
        => _byController.TryGetValue(controller.OriginalDefinition, out var actions)
            && actions.TryGetValue(action.OriginalDefinition, out var classified)
            && classified.Rule != "Default"
                ? classified.Kind
                : null;

    /// <summary>
    /// Whether the action is a mutation only because it answers with nothing but navigations on a
    /// safe method (#335): no attribute and no pattern classifies it.
    /// </summary>
    public bool IsNavigation(INamedTypeSymbol controller, IMethodSymbol action)
        => _byController.TryGetValue(controller.OriginalDefinition, out var actions)
            && actions.TryGetValue(action.OriginalDefinition, out var classified)
            && classified.Rule == "Navigation";

    /// <summary>How an action is classified under each controller that serves it, for <c>inspect --explain</c>.</summary>
    public IReadOnlyList<Classified> Of(ISymbol action)
        => _byController.Values
            .SelectMany(actions => actions.TryGetValue(action.OriginalDefinition, out var classified) ? [classified] : Array.Empty<Classified>())
            .OrderBy(c => FullName(c.Controller), StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// What the classification of an action says about its operation in a target's run (SW2034,
    /// SW2035), under the operation's label in that run: <c>RestExtractor</c> reports it for each
    /// action of a controller the target generates, as it reports its other warnings.
    /// </summary>
    public IEnumerable<SignWeaveDiagnostic> About(INamedTypeSymbol controller, IMethodSymbol action, string label)
    {
        if (!_byController.TryGetValue(controller.OriginalDefinition, out var actions)
            || !actions.TryGetValue(action.OriginalDefinition, out var classified)
            || classified.Rule is "Default" or "Navigation")
        {
            yield break;
        }

        var verb = classified.Method.ToString().ToUpperInvariant();
        var source = classified.Rule switch
        {
            "Attribute:ClientQuery" => "[ClientQuery]",
            "Attribute:ClientMutation" => "[ClientMutation]",
            _ => $"the pattern '{classified.Pattern}' of operations.{(classified.Kind == OperationKind.Query ? "queries" : "mutations")}",
        };
        var byMethod = OperationKinds.ByMethod(classified.Method);
        // On an action that answers only with navigations (#335), [ClientMutation] pins the kind
        // and [ClientQuery] changes it: neither is without effect.
        if (classified.Rule.StartsWith("Attribute:", StringComparison.Ordinal) && classified.Kind == byMethod && !classified.Navigates)
        {
            yield return new SignWeaveDiagnostic(
                DiagnosticCatalog.ClassificationRepeatsMethod,
                label,
                $"{source} has no effect: a {verb} action is a {Word(classified.Kind)} by default. Remove the attribute.");
        }
        else if (classified.Kind == OperationKind.Query && IsUnsafeForQuery(classified.Method))
        {
            yield return UnsafeQuery(label, verb, source);
        }
    }

    /// <summary>
    /// Classifies every action of the controllers and reports what the patterns and the attributes
    /// say about it beyond a single operation (SW5002, SW5005, SW5006, SW5007, SW4005).
    /// </summary>
    /// <exception cref="ExtractionException">
    /// An action has both attributes, or a pattern of each list matches it.
    /// </exception>
    public static OperationClassifier Classify(
        IEnumerable<INamedTypeSymbol> controllers,
        IEnumerable<IAssemblySymbol> assemblies,
        OperationsConfig? config,
        ICollection<SignWeaveDiagnostic> diagnostics,
        Analysis.SemanticModels? models = null)
    {
        var classifier = new OperationClassifier();
        var patterns = (config?.Queries ?? []).Select(p => new Pattern("queries", p, OperationKind.Query))
            .Concat((config?.Mutations ?? []).Select(p => new Pattern("mutations", p, OperationKind.Mutation)))
            .ToList();
        var actionNames = new SortedSet<string>(StringComparer.Ordinal);
        var controllerNames = new HashSet<string>(StringComparer.Ordinal);
        // The actions that are operations: they are classified, and the attributes have an effect on them.
        var candidates = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var overrides = new List<(INamedTypeSymbol Controller, IMethodSymbol Action)>();

        foreach (var controller in controllers.Select(c => c.OriginalDefinition).Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).OrderBy(FullName, StringComparer.Ordinal))
        {
            var controllerName = FullName(controller);
            controllerNames.Add(controllerName);
            var classified = new Dictionary<ISymbol, Classified>(SymbolEqualityComparer.Default);
            classifier._byController[controller] = classified;

            foreach (var action in ControllerActions.Methods(controller))
            {
                var name = $"{controllerName}.{action.Name}";
                var isQuery = Has(action, QueryAttribute);
                var isMutation = Has(action, MutationAttribute);
                var matching = patterns.Where(p => GlobMatcher.Matches(p.Text, name)).ToList();

                if (isQuery && isMutation)
                {
                    throw new ExtractionException(
                        $"The action {name} has [ClientQuery] and [ClientMutation]. An action is a query or a mutation: remove one of the two attributes.");
                }

                if (matching.FirstOrDefault(p => p.Kind == OperationKind.Query) is { } query
                    && matching.FirstOrDefault(p => p.Kind == OperationKind.Mutation) is { } mutation)
                {
                    throw new ExtractionException(
                        $"The action {name} is matched by '{query.Text}' of operations.queries and by '{mutation.Text}' of operations.mutations. "
                        + "An action is a query or a mutation: change the patterns so that one of the two lists matches it, or classify the action with [ClientQuery] or [ClientMutation].");
                }

                // Only an action that is an operation has an HTTP method to be classified against.
                // One that is none (no HTTP method a client sends, or reached by a conventional
                // route only) is not matched, and an attribute on it has no effect (SW4005).
                if (HttpMethodOf(controller, action) is not { } method)
                {
                    foreach (var pattern in matching)
                        pattern.NoOperation.Add(name);
                    continue;
                }

                candidates.Add(action.OriginalDefinition);
                actionNames.Add(name);
                foreach (var pattern in matching)
                    pattern.Matched = true;
                if (!isQuery && !isMutation && action.OverriddenMethod is not null)
                    overrides.Add((controller, action));

                var byMethod = OperationKinds.ByMethod(method);
                // A safe method's action that answers only with navigations is a mutation (#335):
                // a client must not send it again by itself.
                var navigation = byMethod == OperationKind.Query && NavigationResults.IsOnly(action, controller, models);
                var verb = method.ToString().ToUpperInvariant();
                if (isQuery || isMutation)
                {
                    var kind = isQuery ? OperationKind.Query : OperationKind.Mutation;
                    var attribute = isQuery ? "[ClientQuery]" : "[ClientMutation]";
                    classified[action.OriginalDefinition] = new Classified(controller, action, method, kind, isQuery ? "Attribute:ClientQuery" : "Attribute:ClientMutation", null, navigation);
                    foreach (var pattern in matching)
                        (pattern.Kind == kind ? pattern.Redundant : pattern.Overruled).Add($"{attribute} on {name}");
                    continue;
                }

                if (matching.FirstOrDefault() is { } decisive)
                {
                    classified[action.OriginalDefinition] = new Classified(
                        controller, action, method, decisive.Kind, decisive.Kind == OperationKind.Query ? "Config:Queries" : "Config:Mutations", decisive.Text, navigation);
                    foreach (var pattern in matching)
                    {
                        pattern.Effective++;
                        // On an action that answers only with navigations (#335), a pattern of
                        // mutations pins the kind and one of queries changes it: neither repeats.
                        if (pattern.Kind == byMethod && !navigation)
                            pattern.Repeating.Add($"{name} ({verb})");
                    }
                    continue;
                }

                classified[action.OriginalDefinition] = navigation
                    ? new Classified(controller, action, method, OperationKind.Mutation, "Navigation", null, true)
                    : new Classified(controller, action, method, byMethod, "Default", null, false);
            }
        }

        foreach (var pattern in patterns)
            Report(pattern, actionNames, controllerNames, diagnostics);

        ReportUnreachedOverrides(overrides, candidates, diagnostics);
        ReportMisplaced(assemblies, candidates, diagnostics);
        return classifier;
    }

    /// <summary>
    /// SW4005 for an attribute on an action that an override replaces under some controller while
    /// another controller serves the action itself (#265): the attributes are not inherited, as
    /// <c>[ClientExclude]</c> and <c>[ClientRename]</c> are not, so the override is classified by
    /// its own. Where no controller serves the overridden action, <see cref="ReportMisplaced"/> says so.
    /// </summary>
    private static void ReportUnreachedOverrides(
        List<(INamedTypeSymbol Controller, IMethodSymbol Action)> overrides, HashSet<ISymbol> actions, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, action) in overrides)
        {
            for (var below = action.OverriddenMethod; below is not null; below = below.OverriddenMethod)
            {
                var attribute = Has(below, QueryAttribute) ? "[ClientQuery]" : Has(below, MutationAttribute) ? "[ClientMutation]" : null;
                if (attribute is null || !actions.Contains(below.OriginalDefinition))
                    continue;

                var subject = $"{below.OriginalDefinition.ContainingType.ToDisplayString()}.{below.Name}";
                var overrider = action.ContainingType.OriginalDefinition.ToDisplayString();
                if (reported.Add(subject + "\n" + overrider))
                {
                    diagnostics.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.AttributeWithoutEffect,
                        subject,
                        $"{attribute} on this method does not reach its override in {overrider}, which is classified by its own attributes: "
                        + "the attributes are not inherited, as [ClientExclude] and [ClientRename] are not. Put the attribute on the override as well."));
                }
                break;
            }
        }
    }

    /// <summary>What a pattern of the config did, gathered over every action.</summary>
    private sealed class Pattern(string list, string text, OperationKind kind)
    {
        public string List { get; } = list;
        public string Text { get; } = text;
        public OperationKind Kind { get; } = kind;
        public bool Matched { get; set; }

        /// <summary>The actions with an HTTP method that it classifies, no attribute overruling it.</summary>
        public int Effective { get; set; }

        /// <summary>Those of them whose HTTP method says the same.</summary>
        public List<string> Repeating { get; } = [];

        /// <summary>The actions an attribute classifies otherwise.</summary>
        public List<string> Overruled { get; } = [];

        /// <summary>The actions an attribute classifies the same way already.</summary>
        public List<string> Redundant { get; } = [];

        /// <summary>The methods it matches that are no operation.</summary>
        public List<string> NoOperation { get; } = [];

        public string Path => OperationsConfig.PathOf(List, Text);
    }

    private static void Report(Pattern pattern, SortedSet<string> actionNames, HashSet<string> controllerNames, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        if (!pattern.Matched)
        {
            var suggestion = controllerNames.Contains(pattern.Text)
                ? $"{pattern.Text}.*"
                : OperationsConfig.HasWildcard(pattern.Text) ? null : Spelling.Suggest(pattern.Text, actionNames);
            var why = pattern.NoOperation.Count == 0
                ? string.Empty
                : $" {string.Join(", ", pattern.NoOperation)} {(pattern.NoOperation.Count == 1 ? "is" : "are")} no operation: no route through attribute routing "
                  + "with an HTTP method a client sends reaches it (SW2015, SW2031).";
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.UnmatchedOperationPattern,
                pattern.Path,
                $"the pattern matches no action of the backend, so it classifies nothing.{why} A pattern is the full name of a controller, a '.' and the action's method name "
                + "(MyApp.Api.ItemsController.Search); '*' stands for one part between dots, '**' for any number of parts."
                + (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?")));
            return;
        }

        if (pattern.Overruled.Count > 0)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.IneffectiveConfigKey,
                pattern.Path,
                $"has no effect where an attribute classifies the action otherwise, and the attribute wins over the config: {string.Join(", ", pattern.Overruled)}. "
                + "Delete the entry or the attribute, or narrow the pattern."));
        }

        if (pattern.Overruled.Count == 0 && pattern.Effective == 0 && pattern.Redundant.Count > 0)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.IneffectiveConfigKey,
                pattern.Path,
                $"has no effect: {string.Join(", ", pattern.Redundant)} already {(pattern.Redundant.Count == 1 ? "says" : "say")} so, and the attribute wins over the config. Delete the entry."));
        }

        if (pattern.Repeating.Count == 0)
            return;

        var word = Word(pattern.Kind);
        if (!OperationsConfig.HasWildcard(pattern.Text) && pattern.Repeating.Count == pattern.Effective)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.OperationPatternRepeatsMethod,
                pattern.Path,
                $"has no effect: {string.Join(", ", pattern.Repeating)} {(pattern.Repeating.Count == 1 ? "is" : "are")} a {word} by its HTTP method already. Delete the entry."));
            return;
        }

        diagnostics.Add(new SignWeaveDiagnostic(
            DiagnosticCatalog.OperationPatternPartlyRepeatsMethod,
            pattern.Path,
            pattern.Effective == 1
                ? $"the only action the pattern classifies, {pattern.Repeating[0]}, is a {word} by its HTTP method already."
                : $"{pattern.Repeating.Count} of the {pattern.Effective} actions the pattern classifies {(pattern.Repeating.Count == 1 ? "is" : "are")} a {word} by {(pattern.Repeating.Count == 1 ? "its" : "their")} HTTP method already: "
                  + $"{string.Join(", ", pattern.Repeating)}."));
    }

    /// <summary>
    /// SW4005 for <c>[ClientQuery]</c> and <c>[ClientMutation]</c> on a method that is no operation
    /// of a controller: a hub method (hub methods are not classified), an overridden method (the
    /// attributes are not inherited), an action no attribute route with an HTTP method reaches,
    /// any other method.
    /// </summary>
    private static void ReportMisplaced(IEnumerable<IAssemblySymbol> assemblies, HashSet<ISymbol> actions, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        foreach (var type in assemblies.SelectMany(a => Types(a.GlobalNamespace)).OrderBy(t => t.ToDisplayString(), StringComparer.Ordinal))
        {
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>().OrderBy(m => m.Name, StringComparer.Ordinal))
            {
                if (actions.Contains(method.OriginalDefinition) || !(Has(method, QueryAttribute) || Has(method, MutationAttribute)))
                    continue;

                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AttributeWithoutEffect,
                    $"{type.ToDisplayString()}.{method.Name}",
                    "[ClientQuery] and [ClientMutation] have no effect on this method: it is no operation of a controller. Hub methods are not classified; "
                    + "an action needs a route through attribute routing and an HTTP method a client sends; and the attributes are not inherited: "
                    + "on an overridden method, put them on the override."));
            }
        }
    }

    private static SignWeaveDiagnostic UnsafeQuery(string subject, string verb, string source)
        => new(
            DiagnosticCatalog.QueryWithUnsafeMethod,
            subject,
            $"{source} classifies a {verb} action as a query, and it is one in the model. A client may send a query again by itself and keep its result, "
            + $"which a {verb} rarely allows. Check that the action only reads; if it does, consider making it a GET or a POST.");

    /// <summary>The methods a query is suspicious on: <c>POST</c> is the usual method of a query with a body.</summary>
    private static bool IsUnsafeForQuery(RestMethod method) => method is RestMethod.Put or RestMethod.Patch or RestMethod.Delete;

    private static string Word(OperationKind kind) => kind == OperationKind.Query ? "query" : "mutation";

    /// <summary>
    /// The HTTP method of the action's operation, as <see cref="RestExtractor"/> picks it: that of
    /// its first route with a method a client sends. Null for an action that is no operation:
    /// without such a route, or reached by a conventional route only (#230).
    /// </summary>
    private static RestMethod? HttpMethodOf(INamedTypeSymbol controller, IMethodSymbol action)
    {
        if (ControllerActions.RoutePrefix(controller) is null && !ControllerActions.HasTemplate(action))
            return null;

        foreach (var route in ControllerActions.Routes(action))
        {
            if (route.Method is not null && Enum.TryParse<RestMethod>(route.Method, ignoreCase: true, out var method))
                return method;
        }
        return null;
    }

    private static bool Has(IMethodSymbol method, string attribute)
        => method.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute);

    /// <summary>The full name of a type as the patterns of <c>signweave.yaml</c> match it.</summary>
    internal static string FullName(INamedTypeSymbol type) => type.ToDisplayString(FilterFormat);

    private static IEnumerable<INamedTypeSymbol> Types(INamespaceSymbol @namespace)
        => @namespace.GetTypeMembers().SelectMany(WithNested).Concat(@namespace.GetNamespaceMembers().SelectMany(Types));

    private static IEnumerable<INamedTypeSymbol> WithNested(INamedTypeSymbol type)
        => type.GetTypeMembers().SelectMany(WithNested).Prepend(type);

    /// <summary>The name the filters match a type by (<see cref="FilterContext"/>).</summary>
    private static readonly SymbolDisplayFormat FilterFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.None,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);
}
