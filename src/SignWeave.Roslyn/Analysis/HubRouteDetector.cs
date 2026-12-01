using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Where a hub is mapped, read from the <c>MapHub&lt;THub&gt;(pattern)</c> calls of the source
/// (#64): the pattern as a constant (a literal, a <c>const</c>, a constant concatenation), with
/// the overload that takes options as well, behind the prefixes of the route groups it is
/// called on (<c>app.MapGroup("/rt").MapHub&lt;T&gt;("/x")</c>, in one chain, through local
/// variables, nested, from a helper of the backend that returns a group), behind the path of a
/// branch of the pipeline (<c>app.Map("/branch", b =&gt; b.UseEndpoints(…))</c>), and in a
/// helper that takes the endpoint builder as a parameter, through the calls of that helper.
/// </summary>
/// <remarks>
/// Only calls in the code that runs at startup count, as for the service registrations
/// (<see cref="ServiceRegistrationDetector.ReachableCode"/>): a <c>MapHub</c> in a method nobody
/// calls maps nothing. Every project the backend references is read, each tree with the semantic
/// model of the compilation that owns it, as <see cref="ConfigurationLambda.ModelFor"/> does. A
/// path that cannot be read soundly is not guessed: it is reported with why, and the client
/// gets no URL for the hub.
/// </remarks>
internal static class HubRouteDetector
{
    private const string MapHubContainer = "Microsoft.AspNetCore.Builder.HubEndpointRouteBuilderExtensions";
    private const int MaxHelperDepth = 4;

    /// <summary>
    /// The route of each hub that a <c>MapHub</c> call in the code that runs maps, keyed by the
    /// hub's full name. Of several calls for one hub the first in the source whose path can be
    /// read counts (the hub is served at each); the paths of the others are kept for the warning.
    /// </summary>
    public static IReadOnlyDictionary<string, HubRoute> Detect(Compilation compilation) => DetectWithHubs(compilation).Routes;

    /// <summary>
    /// <see cref="Detect"/>, and the hubs the calls map, as the compilation of the call sees them,
    /// once each in the order of the calls: a hub of a referenced project is among them (#254).
    /// </summary>
    public static (IReadOnlyDictionary<string, HubRoute> Routes, IReadOnlyList<INamedTypeSymbol> Hubs) DetectWithHubs(Compilation compilation)
    {
        var hubs = new List<INamedTypeSymbol>();
        var reachable = ServiceRegistrationDetector.ReachableCode(compilation)
            .GroupBy(r => r.Body.SyntaxTree)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Body.Span).ToList());
        var found = new Dictionary<string, List<HubRoute>>(StringComparer.Ordinal);
        foreach (var owner in WithReferencedProjects(compilation))
        {
            foreach (var tree in owner.SyntaxTrees)
            {
                var model = owner.GetSemanticModel(tree);
                foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (!Runs(invocation, reachable) || MapHub(invocation, model) is not { } call)
                        continue;

                    var key = call.Hub.ToDisplayString();
                    if (!found.TryGetValue(key, out var routes))
                    {
                        found[key] = routes = [];
                        hubs.Add(call.Hub);
                    }
                    routes.Add(Read(call, model, new Context(compilation, reachable)));
                }
            }
        }

        var detected = found.ToDictionary(
            f => f.Key,
            f =>
            {
                var readable = f.Value.Where(r => r.Path is not null).ToList();
                if (readable.Count == 0)
                    return f.Value[0];
                var paths = readable.Select(r => r.Path!).Distinct(StringComparer.Ordinal).ToList();
                return readable[0] with { OtherPaths = paths.Skip(1).ToList() };
            },
            StringComparer.Ordinal);
        return (detected, hubs);
    }

    /// <summary>
    /// Whether the node is in a body of the code that runs at startup. Top-level statements are
    /// the program, also where the compilation is a library (as in a test).
    /// </summary>
    internal static bool Runs(SyntaxNode node, IReadOnlyDictionary<SyntaxTree, List<Microsoft.CodeAnalysis.Text.TextSpan>> reachable)
        => (reachable.TryGetValue(node.SyntaxTree, out var spans) && spans.Any(s => s.Contains(node.Span)))
            || node.Ancestors().Any(a => a is GlobalStatementSyntax);

    private sealed record Context(Compilation Compilation, IReadOnlyDictionary<SyntaxTree, List<Microsoft.CodeAnalysis.Text.TextSpan>> Reachable);

    /// <summary>
    /// What a helper's parameters stand for while its body is read for one call of it: the
    /// arguments of that call, read with the caller's model and the caller's own scope.
    /// </summary>
    private sealed record Scope(IReadOnlyDictionary<IParameterSymbol, ExpressionSyntax> Arguments, SemanticModel Model, Scope? Outer);

    private sealed record MapHubCall(INamedTypeSymbol Hub, ExpressionSyntax? Builder, ExpressionSyntax? Pattern);

    /// <summary>A call of SignalR's <c>MapHub&lt;THub&gt;</c>, or null.</summary>
    private static MapHubCall? MapHub(InvocationExpressionSyntax invocation, SemanticModel model)
    {
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic,
            GenericNameSyntax generic => generic,
            _ => null,
        };
        if (name is not { Identifier.ValueText: "MapHub", TypeArgumentList.Arguments.Count: 1 })
            return null;

        var method = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
        // A method of that name on anything else is not SignalR's. A call that does not bind (an
        // incomplete reference set) is taken by its name.
        if (method is not null && (method.ReducedFrom ?? method).ContainingType.ToDisplayString() != MapHubContainer)
            return null;
        if (model.GetTypeInfo(name.TypeArgumentList.Arguments[0]).Type is not INamedTypeSymbol hub)
            return null;

        var arguments = invocation.ArgumentList.Arguments;
        // An extension call has its builder in front of it; the static form passes it first.
        var reduced = invocation.Expression is MemberAccessExpressionSyntax && (method is null || method.ReducedFrom is not null);
        var builder = reduced ? ((MemberAccessExpressionSyntax)invocation.Expression).Expression : arguments.FirstOrDefault()?.Expression;
        var positional = arguments.Where(a => a.NameColon is null).Skip(reduced ? 0 : 1);
        var pattern = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "pattern")?.Expression
            ?? positional.FirstOrDefault()?.Expression;
        return new MapHubCall(hub, builder, pattern);
    }

    private static HubRoute Read(MapHubCall call, SemanticModel model, Context context)
    {
        if (call.Pattern is null || model.GetConstantValue(call.Pattern) is not { HasValue: true, Value: string pattern })
            return HubRoute.Unread($"the pattern {Text(call.Pattern)} is no constant");

        var prefixes = call.Builder is null
            ? Prefixes.Unread("the endpoint builder is not written")
            : PrefixesOf(call.Builder, model, context, scope: null, depth: 0);
        if (prefixes.Why is not null)
            return HubRoute.Unread(prefixes.Why);

        var parts = prefixes.Parts.Append(pattern).ToList();
        if (parts.Any(p => p.Contains('{', StringComparison.Ordinal)))
            return HubRoute.Unread($"the route '{string.Join("' + '", parts)}' has a route parameter, whose value a client does not know");

        var path = "/" + string.Join("/", parts.Select(p => p.Trim('/')).Where(p => p.Length > 0));
        return new HubRoute(path, null);
    }

    /// <summary>The prefixes of the route groups the builder stands for, outermost first, or why they cannot be read.</summary>
    private readonly record struct Prefixes(IReadOnlyList<string> Parts, string? Why)
    {
        public static Prefixes Unread(string why) => new([], why);

        /// <summary>These prefixes, then the inner ones (collected innermost first).</summary>
        public Prefixes Then(List<string> innerFirst) => Why is not null ? this : new([.. Parts, .. Enumerable.Reverse(innerFirst)], null);
    }

    private static Prefixes PrefixesOf(ExpressionSyntax builder, SemanticModel model, Context context, Scope? scope, int depth)
    {
        var parts = new List<string>();
        var expression = builder;
        for (var hops = 0; hops < 64; hops++)
        {
            if (IsApplication(model.GetTypeInfo(expression).Type))
                return new Prefixes([], null).Then(parts);

            switch (expression)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expression = parenthesized.Expression;
                    break;

                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation:
                    var method = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
                    var definition = method?.ReducedFrom ?? method;
                    if (member.Name.Identifier.ValueText == "MapGroup" && (definition is null || definition.DeclaringSyntaxReferences.IsEmpty))
                    {
                        if (invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not { } prefix
                            || model.GetConstantValue(prefix) is not { HasValue: true, Value: string text })
                        {
                            return Prefixes.Unread($"the prefix of the route group {Text(invocation)} is no constant");
                        }
                        parts.Add(text);
                        expression = member.Expression;
                    }
                    else if (definition is { DeclaringSyntaxReferences.IsEmpty: false })
                    {
                        // A helper of the backend that returns the builder: what it returns, read
                        // with this call's arguments for its parameters.
                        return ThroughHelper(invocation, method!, definition, model, context, scope, depth).Then(parts);
                    }
                    else if (method is not null && SymbolEqualityComparer.Default.Equals(method.ReturnType, model.GetTypeInfo(member.Expression).Type))
                    {
                        // A convention of the framework (RequireAuthorization(), WithMetadata(…))
                        // returns the builder it is called on.
                        expression = member.Expression;
                    }
                    else
                    {
                        return Prefixes.Unread($"the endpoint builder comes from {Text(invocation)}, which is not read");
                    }
                    break;

                case IdentifierNameSyntax identifier:
                    switch (model.GetSymbolInfo(identifier).Symbol)
                    {
                        case ILocalSymbol local when AssignedAgain(local, identifier, model):
                            return Prefixes.Unread($"the endpoint builder '{local.Name}' is assigned more than once");
                        case ILocalSymbol local
                            when local.DeclaringSyntaxReferences is [var declaration]
                                && declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } initializer }
                                && initializer.SyntaxTree == model.SyntaxTree:
                            expression = initializer;
                            break;
                        case IParameterSymbol parameter when scope is not null && scope.Arguments.TryGetValue(parameter, out var argument):
                            return PrefixesOf(argument, scope.Model, context, scope.Outer, depth + 1).Then(parts);
                        case IParameterSymbol parameter:
                            return ThroughCallers(parameter, identifier, context, depth).Then(parts);
                        default:
                            return Prefixes.Unread($"the endpoint builder '{identifier.Identifier.ValueText}' is a variable that is not read");
                    }
                    break;

                default:
                    return Prefixes.Unread($"the endpoint builder {Text(expression)} is not read");
            }
        }
        return Prefixes.Unread($"the endpoint builder {Text(builder)} is not read");
    }

    /// <summary>Whether a local is assigned anywhere but in its declaration (or passed by reference), so that its initializer may not be what it holds.</summary>
    private static bool AssignedAgain(ILocalSymbol local, SyntaxNode use, SemanticModel model)
    {
        var body = use.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax or CompilationUnitSyntax);
        if (body is null)
            return true;
        foreach (var node in body.DescendantNodes())
        {
            var target = node switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left,
                ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.RefKeyword or (int)SyntaxKind.OutKeyword } argument => argument.Expression,
                _ => null,
            };
            if (target is IdentifierNameSyntax && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(target).Symbol, local))
                return true;
        }
        return false;
    }

    /// <summary>
    /// A helper of the backend that returns a route builder (<c>MapApi(this IEndpointRouteBuilder e)
    /// =&gt; e.MapGroup("/api")</c>): the prefixes of what it returns. Followed where its body is one
    /// returned expression, an expression body or a block with one <c>return</c>; anything else is
    /// not read.
    /// </summary>
    private static Prefixes ThroughHelper(
        InvocationExpressionSyntax call, IMethodSymbol called, IMethodSymbol definition, SemanticModel model, Context context, Scope? scope, int depth)
    {
        if (depth >= MaxHelperDepth)
            return Prefixes.Unread($"the endpoint builder comes from {Text(call)}, which is too many helpers deep");
        if (definition.DeclaringSyntaxReferences is not [var reference] || reference.GetSyntax() is not MethodDeclarationSyntax declaration)
            return Prefixes.Unread($"the endpoint builder comes from {Text(call)}, which is not read");

        var returned = declaration switch
        {
            { ExpressionBody.Expression: { } expression } => expression,
            { Body: { } block } when block.DescendantNodes().OfType<ReturnStatementSyntax>().ToList() is [{ Expression: { } only }]
                && !block.DescendantNodes().Any(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax) => only,
            _ => null,
        };
        if (returned is null || ConfigurationLambda.ModelFor(returned, context.Compilation) is not { } helperModel)
            return Prefixes.Unread($"the endpoint builder comes from {Text(call)}, whose body is not one returned expression");

        var arguments = new Dictionary<IParameterSymbol, ExpressionSyntax>(SymbolEqualityComparer.Default);
        foreach (var parameter in definition.Parameters)
        {
            if (Argument(call, called, parameter) is { } argument)
                arguments[parameter] = argument;
        }
        return PrefixesOf(returned, helperModel, context, new Scope(arguments, model, scope), depth + 1);
    }

    /// <summary>
    /// The prefixes of a builder that is a parameter. That of <c>UseEndpoints(e =&gt; …)</c> is the
    /// builder <c>UseEndpoints</c> is called on, and that of a branch <c>Map("/branch", b =&gt; …)</c>
    /// adds the branch's path to the builder <c>Map</c> is called on. That of a helper method is
    /// what its calls in the code that runs pass, through <see cref="MaxHelperDepth"/> helpers.
    /// Calls that pass different groups map the hub at each; the first counts.
    /// </summary>
    private static Prefixes ThroughCallers(IParameterSymbol parameter, IdentifierNameSyntax use, Context context, int depth)
    {
        if (parameter.ContainingSymbol is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction })
            return ThroughLambda(parameter, use, context, depth);
        if (parameter.ContainingSymbol is not IMethodSymbol helper || depth >= MaxHelperDepth)
            return Prefixes.Unread($"the endpoint builder '{parameter.Name}' is a parameter that is not followed");

        Prefixes? first = null;
        foreach (var owner in WithReferencedProjects(context.Compilation))
        {
            foreach (var tree in owner.SyntaxTrees)
            {
                var model = owner.GetSemanticModel(tree);
                foreach (var call in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    if (!Runs(call, context.Reachable)
                        || model.GetSymbolInfo(call).Symbol is not IMethodSymbol called
                        || !SymbolEqualityComparer.Default.Equals((called.ReducedFrom ?? called).OriginalDefinition, helper.OriginalDefinition))
                    {
                        continue;
                    }
                    if (Argument(call, called, parameter) is not { } passed)
                        continue;

                    var prefixes = PrefixesOf(passed, model, context, scope: null, depth + 1);
                    if (prefixes.Why is null)
                        return prefixes;
                    first ??= prefixes;
                }
            }
        }
        return first ?? Prefixes.Unread($"the endpoint builder '{parameter.Name}' is a parameter of '{helper.Name}', and no call of it is read");
    }

    /// <summary>The prefixes of the parameter of a lambda: of <c>UseEndpoints</c> or of a branch's <c>Map</c>.</summary>
    private static Prefixes ThroughLambda(IParameterSymbol parameter, IdentifierNameSyntax use, Context context, int depth)
    {
        var lambda = use.Ancestors().OfType<AnonymousFunctionExpressionSyntax>()
            .FirstOrDefault(l => l is SimpleLambdaExpressionSyntax s ? s.Parameter.Identifier.ValueText == parameter.Name
                : l is ParenthesizedLambdaExpressionSyntax p && p.ParameterList.Parameters.Any(x => x.Identifier.ValueText == parameter.Name));
        if (lambda?.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation } }
            && ConfigurationLambda.ModelFor(invocation, context.Compilation) is { } model)
        {
            switch (member.Name.Identifier.ValueText)
            {
                case "UseEndpoints":
                    return PrefixesOf(member.Expression, model, context, scope: null, depth + 1);
                case "Map" when invocation.ArgumentList.Arguments is [{ Expression: var path }, _]:
                    // A branch of the pipeline: its endpoints are behind its path.
                    return model.GetConstantValue(path) is { HasValue: true, Value: string branch }
                        ? PrefixesOf(member.Expression, model, context, scope: null, depth + 1).Then([branch])
                        : Prefixes.Unread($"the path of the branch {Text(invocation)} is no constant");
            }
        }
        return Prefixes.Unread($"the endpoint builder '{parameter.Name}' is a parameter of a lambda, which is not followed");
    }

    /// <summary>What a call passes for the parameter: the receiver of an extension call, else the argument.</summary>
    private static ExpressionSyntax? Argument(InvocationExpressionSyntax call, IMethodSymbol called, IParameterSymbol parameter)
    {
        var ordinal = parameter.Ordinal;
        if (called.ReducedFrom is not null)
        {
            if (ordinal == 0)
                return (call.Expression as MemberAccessExpressionSyntax)?.Expression;
            ordinal--;
        }
        var arguments = call.ArgumentList.Arguments;
        return arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == parameter.Name)?.Expression
            ?? (ordinal < arguments.Count && arguments[ordinal].NameColon is null ? arguments[ordinal].Expression : null);
    }

    /// <summary>The application: its endpoints have no prefix.</summary>
    private static bool IsApplication(ITypeSymbol? type)
        => type?.ToDisplayString() == "Microsoft.AspNetCore.Builder.WebApplication";

    private static string Text(SyntaxNode? node)
    {
        var text = node?.ToString() ?? "";
        return text.Length > 80 ? text[..77] + "…" : text;
    }

    /// <summary>
    /// The compilation and those of the projects it references, as the detector of the service
    /// registrations reads them: a tree is only ever asked of the compilation that owns it.
    /// </summary>
    private static IEnumerable<Compilation> WithReferencedProjects(Compilation compilation)
        => ServiceRegistrationDetector.WithReferencedProjects(compilation);
}

/// <summary>Where a <c>MapHub</c> call maps a hub: its path, or why the path cannot be read.</summary>
/// <param name="Path">The path from the application's root, with a leading <c>/</c>; null when it cannot be read.</param>
/// <param name="Why">Why the path cannot be read; null when it can.</param>
internal sealed record HubRoute(string? Path, string? Why)
{
    /// <summary>The other paths the hub is mapped at, where the source maps it more than once.</summary>
    public IReadOnlyList<string> OtherPaths { get; init; } = [];

    public static HubRoute Unread(string why) => new(null, why);
}
