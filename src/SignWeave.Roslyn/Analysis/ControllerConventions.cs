using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>A <c>RequireAuthorization(…)</c> that applies to the controllers.</summary>
/// <param name="Call">The call.</param>
/// <param name="NamesPolicies">Its arguments are names of policies, also where a parameter passes them on.</param>
/// <param name="NamesNone">It passes on the policies of a <c>params</c> parameter that is given none: the default policy.</param>
internal sealed record ControllerConvention(InvocationExpressionSyntax Call, bool NamesPolicies, bool NamesNone);

/// <summary>
/// Finds the <c>RequireAuthorization(…)</c> calls that apply to the controllers (ADR 0032): on
/// what <c>MapControllers()</c> returns, and on the route groups it is called on, which hand
/// their conventions down. The startup code is walked for it as it runs (<see cref="StartupWalk"/>).
/// </summary>
internal sealed class ControllerConventions
{
    private readonly BackendSource _source;
    private readonly StartupWalk _walk;

    /// <param name="compilation">The backend.</param>
    /// <param name="source">Its source.</param>
    /// <param name="running">The code that runs at startup (<see cref="ServiceRegistrationDetector.ReachableCode"/>).</param>
    public ControllerConventions(Compilation compilation, BackendSource source, IReadOnlyList<(SyntaxNode Body, SemanticModel Model)> running)
    {
        _source = source;
        _walk = new StartupWalk(_source);
        WalkFromStarts(compilation, running);
        _walk.RunHandedOut();

        // Where the walk finds no MapControllers(), something it does not see maps them (a class
        // the container makes, reflection): then each one in the source counts.
        var isSeen = _walk.Controllers.Count > 0;
        if (!isSeen)
        {
            WalkEveryMapping();
            _walk.RunHandedOut();
        }

        var requires = running.SelectMany(r => r.Body.DescendantNodes().OfType<InvocationExpressionSyntax>().Select(call => Secured(call, r.Model))).ToHashSet();
        if (!isSeen || _walk.IsIncomplete)
            requires.UnionWith(Invocations().Select(call => _source.ModelOf(call) is { } model ? Secured(call, model) : BuilderKind.None));
        GroupRequiresAuthorization = _walk.GroupRequiresAuthorization || requires.Contains(BuilderKind.Group);

        var groups = new HashSet<EndpointBuilder>();
        foreach (var controllers in _walk.Controllers)
            Collect(controllers, groups);
        // A group is in doubt where the code that maps on it may as well never run only if one requires authorization.
        UnfollowableGroup = groups.Any(g => g is { Kind: BuilderKind.Group, IsUnseen: true }) && (isSeen || GroupRequiresAuthorization);
        // The parameter of code whose caller is not seen is a group in doubt where a secured one is given to code that is not followed.
        UnfollowableBuilder = groups.Any(g => g is { Kind: BuilderKind.Endpoints, IsUnseen: true } && (!g.IsGiven || _walk.SecuredGroupEscapes));
        // What is secured and could not be followed may be the group the controllers are on.
        if (Found.Count == 0 && _walk.UnseenGroupRequiresAuthorization && groups.Any(g => g.Kind == BuilderKind.Group))
            UnfollowableGroup = true;
        UnfollowableConvention = Found.Count == 0 && (_walk.UnseenConventionRequiresAuthorization || _walk.MayBeSecuredOutside(groups));
        IsIncomplete = _walk.IsIncomplete && requires.Any(r => r is BuilderKind.Group or BuilderKind.Convention);
    }

    /// <summary>The calls that apply to the controllers.</summary>
    public HashSet<ControllerConvention> Found { get; } = [];

    /// <summary>The controllers are mapped on a route group whose origin is not visible, or one that could not be followed is secured.</summary>
    public bool UnfollowableGroup { get; }

    /// <summary>The controllers are mapped on an endpoint builder whose origin is not visible, which may be a route group.</summary>
    public bool UnfollowableBuilder { get; }

    /// <summary><c>RequireAuthorization(…)</c> is called on a builder that could not be followed and may be that of the controllers.</summary>
    public bool UnfollowableConvention { get; }

    /// <summary><c>RequireAuthorization(…)</c> is called on a route group, also where the code has it under another type.</summary>
    public bool GroupRequiresAuthorization { get; }

    /// <summary>The startup code was not followed to its end, and some of it requires authorization.</summary>
    public bool IsIncomplete { get; }

    private void Collect(EndpointBuilder builder, HashSet<EndpointBuilder> seen)
    {
        if (builder.IsAnonymous || !seen.Add(builder))
            return;
        Found.UnionWith(builder.Conventions);
        foreach (var parent in builder.Parents)
            Collect(parent, seen);
    }

    /// <summary>What a <c>RequireAuthorization(…)</c> is called on, as its type says: the controllers, a route group or something else.</summary>
    private static BuilderKind Secured(InvocationExpressionSyntax call, SemanticModel model)
        => call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RequireAuthorization", Expression: var receiver }
            ? model.GetTypeInfo(receiver).Type?.Name switch
            {
                "RouteGroupBuilder" => BuilderKind.Group,
                "ControllerActionEndpointConventionBuilder" or "IEndpointConventionBuilder" => BuilderKind.Convention,
                _ => BuilderKind.None,
            }
            : BuilderKind.None;

    private IEnumerable<InvocationExpressionSyntax> Invocations() => _source.Trees.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>());

    private void WalkEveryMapping()
    {
        var callers = new Lazy<ILookup<SyntaxNode, SyntaxNode>>(ReadCallers);
        foreach (var call in Invocations().Where(StartupWalk.MapsControllers))
        {
            // From the methods nobody in the source calls, as those may make the group. Then the method, the
            // lambda and the expression alone: one that is not called or is under a condition that does not hold.
            var around = call.Ancestors().Where(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax).Reverse().ToList();
            if (around.Count > 0 && !_walk.Reached.Contains(call))
            {
                foreach (var outermost in OutermostCallers(around[0], callers.Value))
                    _walk.Start(outermost, InstanceOf(outermost));
                _walk.RunHandedOut();
            }
            foreach (var part in around)
            {
                if (!_walk.Reached.Contains(call))
                    _walk.Start(part, InstanceOf(part));
            }
            if (!_walk.Reached.Contains(call))
                _walk.Evaluate(call);
        }
    }

    private MadeInstance? InstanceOf(SyntaxNode declaration) => TypeAround(declaration) is { } type ? new MadeInstance(type, IsSeen: false) : null;

    /// <summary>The methods that have to do with the endpoints, by what they call.</summary>
    private ILookup<SyntaxNode, SyntaxNode> ReadCallers()
        => _source.Trees
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
            .Where(_walk.Concerns)
            .SelectMany(caller => _source.ModelOf(caller) is { } model ? Callees(caller, model).Where(callee => callee != caller).Distinct().Select(callee => (callee, caller)) : [])
            .ToLookup(c => c.callee, c => (SyntaxNode)c.caller);

    private static List<SyntaxNode> OutermostCallers(SyntaxNode method, ILookup<SyntaxNode, SyntaxNode> callers)
    {
        var outermost = new List<SyntaxNode>();
        var seen = new HashSet<SyntaxNode>();
        var pending = new Queue<SyntaxNode>([method]);
        while (pending.TryDequeue(out var current))
        {
            if (!seen.Add(current))
                continue;
            if (!callers.Contains(current))
                outermost.Add(current);
            foreach (var caller in callers[current])
                pending.Enqueue(caller);
        }
        return outermost;
    }

    /// <summary>The methods that code calls, or passes on by their name, with what runs for a virtual one and for one of an interface.</summary>
    private IEnumerable<SyntaxNode> Callees(SyntaxNode body, SemanticModel model)
        => ServiceRegistrationDetector.CallsIn(body, model)
            .SelectMany(called => BackendSource.IsVirtual(called) ? _source.Implementations(called).Select(i => i.Member).Append(called) : [called])
            .Select(BackendSource.Declaration)
            .OfType<SyntaxNode>();

    private INamedTypeSymbol? TypeAround(SyntaxNode declaration)
        => declaration.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } type and not ExtensionBlockDeclarationSyntax
            && _source.ModelOf(type)?.GetDeclaredSymbol(type) is INamedTypeSymbol { IsStatic: false, IsAbstract: false } symbol ? symbol : null;

    // ── Where the code begins ──

    /// <summary>
    /// Walks the program, and what the host calls of a startup class: its constructor and its
    /// <c>Configure…</c> methods, those for the services first. Of a library every method. One
    /// that another of them calls is walked from there only, with what it is given.
    /// </summary>
    private void WalkFromStarts(Compilation compilation, IReadOnlyList<(SyntaxNode Body, SemanticModel Model)> running)
    {
        var starts = new List<(MadeInstance? Startup, List<SyntaxNode> Methods)>();
        if (compilation.GetEntryPoint(default) is { } program && BackendSource.Declaration(program) is { } entry)
            starts.Add((null, [entry]));

        var startups = ServiceRegistrationDetector.StartupClasses(compilation);
        foreach (var startup in startups)
        {
            // The methods of a base class are walked as those of the class that is made.
            if (startup.IsAbstract && startups.Any(s => !s.IsAbstract && BackendSource.BasesOf(s).Contains(startup, SymbolEqualityComparer.Default)))
                continue;
            starts.Add((startup.IsAbstract ? null : new MadeInstance(startup, IsSeen: true), MethodsOf(startup).Select(BackendSource.Declaration).OfType<SyntaxNode>().ToList()));
        }

        if (starts.Count == 0)
        {
            starts.AddRange(compilation.SyntaxTrees
                .SelectMany(t => t.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>())
                .Select(m => (InstanceOf(m), new List<SyntaxNode> { m })));
        }

        var called = CalledFrom(starts.SelectMany(s => s.Methods), running);
        foreach (var (startup, methods) in starts)
        {
            if (startup is { IsSeen: true })
                _walk.Make(startup);
            foreach (var method in methods.Where(m => !called.Contains(m)))
                _walk.Start(method, startup);
        }
    }

    private static IEnumerable<IMethodSymbol> MethodsOf(INamedTypeSymbol startup)
    {
        var all = BackendSource.BasesOf(startup).SelectMany(t => t.GetMembers().OfType<IMethodSymbol>()).ToList();
        var methods = all.Where(m => m.MethodKind == MethodKind.Ordinary && !all.Exists(o => SymbolEqualityComparer.Default.Equals(o.OverriddenMethod, m))).ToList();
        var configuring = methods.Where(m => m.Name.StartsWith("Configure", StringComparison.Ordinal)).ToList();
        return configuring.Count > 0
            ? configuring.OrderBy(m => !m.Name.EndsWith("Services", StringComparison.Ordinal))
            : methods.Where(m => m.DeclaredAccessibility == Accessibility.Public);
    }

    /// <summary>The methods that code running from the starts calls, or passes on by their name.</summary>
    private HashSet<SyntaxNode> CalledFrom(IEnumerable<SyntaxNode> starts, IReadOnlyList<(SyntaxNode Body, SemanticModel Model)> running)
    {
        var bodies = running.ToLookup(r => r.Body is GlobalStatementSyntax ? r.Body.Parent! : r.Body);
        var called = new HashSet<SyntaxNode>();
        var pending = new Queue<SyntaxNode>(starts);
        var seen = new HashSet<SyntaxNode>();
        while (pending.TryDequeue(out var declaration))
        {
            if (!seen.Add(declaration))
                continue;
            foreach (var callee in bodies[declaration].SelectMany(b => Callees(b.Body, b.Model)).Where(callee => callee != declaration))
            {
                called.Add(callee);
                pending.Enqueue(callee);
            }
        }
        return called;
    }
}
