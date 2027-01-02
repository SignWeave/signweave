using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Reads <c>RouteOptions.LowercaseUrls</c> from the backend's source (#361, ADR 0001, addendum).
/// The switch changes the links the framework writes and the paths ApiExplorer describes, never
/// what routing matches; <c>routeOptions.lowercaseUrls</c> in <c>signweave.yaml</c> wins over it.
/// </summary>
/// <remarks>
/// A wrong <c>true</c> would change paths that are right without the switch, silently; a wrong
/// <c>false</c> is what the client had before the switch was read. So the switch is <c>true</c>
/// only where that is certain, and wherever it is doubtful the paths stay as written and
/// <c>SW2039</c> names the key.
/// </remarks>
internal static class RouteOptionsDetector
{
    private const string RouteOptions = "Microsoft.AspNetCore.Routing.RouteOptions";
    private const string OptionsBuilder = "Microsoft.Extensions.Options.OptionsBuilder<TOptions>";
    private const string Configuration = "Microsoft.Extensions.Configuration.IConfiguration";
    private const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";
    private const string DefaultName = "Microsoft.Extensions.Options.Options.DefaultName";
    private const string Key = "routeOptions.lowercaseUrls";

    internal static readonly string[] ConfigureInterfaces =
    [
        "Microsoft.Extensions.Options.IConfigureOptions<TOptions>",
        "Microsoft.Extensions.Options.IConfigureNamedOptions<TOptions>",
        "Microsoft.Extensions.Options.IPostConfigureOptions<TOptions>",
    ];

    /// <summary>What the code that configures <c>RouteOptions</c> says.</summary>
    private sealed class Findings(Compilation compilation)
    {
        public Compilation Compilation { get; } = compilation;

        /// <summary>The constants assigned to the switch.</summary>
        public HashSet<bool> Values { get; } = [];

        /// <summary>The first reason the switch is doubtful; null while it is not.</summary>
        public string? Unread { get; private set; }

        /// <summary>The options classes of the source that a registration names.</summary>
        public HashSet<INamedTypeSymbol> Registered { get; } = new(SymbolEqualityComparer.Default);

        public Dictionary<ISymbol, bool> Referenced { get; } = new(SymbolEqualityComparer.Default);

        /// <summary>Whether a type argument, as it is written in a member, may be an options class.</summary>
        public Dictionary<(SyntaxNode Member, string Text), bool> TypeArguments { get; } = [];

        public void Doubt(string reason) => Unread ??= reason;
    }

    /// <summary>
    /// True only where every place that configures the default <c>RouteOptions</c> in code that
    /// is read assigns <c>LowercaseUrls</c> the constant <c>true</c>, unconditionally, and nothing
    /// that configures them is unread. False otherwise; where it is doubtful, <c>SW2039</c> says
    /// why (see <c>docs/reference/routes-and-url-values.md</c> for the rule).
    /// </summary>
    public static bool LowercaseUrls(Compilation compilation, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var findings = new Findings(compilation);

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                // Whether the call is reached is asked only of a call that configures the options:
                // the answer walks every tree, once per method.
                ReadRegistration(invocation, semanticModel, findings);
                ReadConfiguration(invocation, semanticModel, findings);
            }
        }

        // An options class of the backend's own counts where a registration of it is read.
        foreach (var type in findings.Registered)
        {
            foreach (var method in ConfigureMethods(type))
                Read(ConfigurationLambda.BodiesWithCallsOf(method, compilation).ToList(), findings);
        }

        if (findings.Unread is null && findings.Values.Count > 1)
            findings.Doubt("LowercaseUrls is set to true in one place and to false in another, and which runs last is not read");

        if (findings.Unread is not null)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.RouteOptionsUnread,
                Key,
                $"RouteOptions are configured in a way that could not be read ({findings.Unread}), so whether the backend sets LowercaseUrls is not known, "
                + "and the client writes its paths as the routes are written. Routing matches paths without regard to case, so every request arrives either way; "
                + "where the case matters (request mocks, logs, caches, proxy rules), the paths may differ from the links the backend writes. "
                + $"Set {Key} in signweave.yaml to true or false, as the backend sets RouteOptions.LowercaseUrls."));
            return false;
        }

        return findings.Values.Contains(true);
    }

    // ── Calls that configure the options ──

    private static void ReadConfiguration(InvocationExpressionSyntax invocation, SemanticModel semanticModel, Findings findings)
    {
        var name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };
        if (name is null || Classify(name, invocation, semanticModel) is not { } call)
            return;
        if (!IsReached(invocation, semanticModel, findings))
            return;

        var text = name.Identifier.ValueText;
        if (InConditionalDirective(invocation))
        {
            findings.Doubt($"{text}(…) is inside #if");
            return;
        }
        if (Conditional(invocation, Enclosing(invocation)))
        {
            findings.Doubt($"{text}(…) is called under a condition");
            return;
        }

        switch (OptionsName(call, invocation, semanticModel))
        {
            case NameKind.Other:
                // Named options of another name: routing reads the default instance.
                return;
            case NameKind.Unknown:
                findings.Doubt($"the name of the options {text}(…) configures is not read");
                return;
        }

        if (call.Bound)
        {
            findings.Doubt($"{text}(…) binds them from configuration");
            return;
        }

        foreach (var argument in invocation.ArgumentList.Arguments)
        {
            var type = semanticModel.GetTypeInfo(argument.Expression).ConvertedType;
            if (type is { SpecialType: SpecialType.System_String })
                continue;
            if (type is not null && IsConfiguration(type))
            {
                findings.Doubt($"{text}(…) binds them from configuration");
                continue;
            }

            var bodies = ConfigurationLambda.BodiesWithCallsOf(argument.Expression, semanticModel).ToList();
            // Neither a lambda nor a method of the source: a delegate from elsewhere.
            if (bodies.Count == 0 && type is { TypeKind: TypeKind.Delegate })
                findings.Doubt($"the argument of {text}(…)");
            Read(bodies, findings);
        }
    }

    /// <summary>A call that configures <c>RouteOptions</c>.</summary>
    /// <param name="Method">What it binds to; null for a call that does not bind.</param>
    /// <param name="Bound">It binds them from configuration (<c>Bind</c>, <c>BindConfiguration</c> of the options builder).</param>
    /// <param name="OfBuilder">It is a method of the options builder <c>AddOptions&lt;RouteOptions&gt;(…)</c> returns.</param>
    /// <param name="ForAll">It configures every name (<c>ConfigureAll</c>, <c>PostConfigureAll</c>).</param>
    private sealed record Call(IMethodSymbol? Method, bool Bound, bool OfBuilder, bool ForAll);

    private static Call? Classify(SimpleNameSyntax name, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        var text = name.Identifier.ValueText;
        if (text is not ("AddRouting" or "Configure" or "PostConfigure" or "ConfigureAll" or "PostConfigureAll" or "Bind" or "BindConfiguration"))
            return null;
        var forAll = text is "ConfigureAll" or "PostConfigureAll";

        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol symbol)
        {
            // A method of the source is no registration of the framework; its calls are read where they are.
            if (symbol.DeclaringSyntaxReferences.Length > 0)
                return null;

            // services.AddOptions<RouteOptions>().Configure(…): a method of the options builder.
            if (symbol.ContainingType is { TypeArguments: [var built] } builder
                && builder.OriginalDefinition.ToDisplayString() == OptionsBuilder)
            {
                return built.ToDisplayString() == RouteOptions ? new Call(symbol, text is "Bind" or "BindConfiguration", true, false) : null;
            }

            // .Bind(…) and .BindConfiguration(…): extensions of the options builder.
            if (text is "Bind" or "BindConfiguration")
            {
                return symbol.TypeArguments is [var options] && options.ToDisplayString() == RouteOptions
                    && symbol.ReducedFrom?.Parameters is [{ Type: INamedTypeSymbol receiver }, ..]
                    && receiver.OriginalDefinition.ToDisplayString() == OptionsBuilder
                        ? new Call(symbol, true, true, false)
                        : null;
            }

            // services.AddRouting(o => …): the options are the parameter of its delegate.
            if (text == "AddRouting")
            {
                return symbol.Parameters.Any(p => p.Type is INamedTypeSymbol { DelegateInvokeMethod.Parameters: [{ Type: var options }] } && options.ToDisplayString() == RouteOptions)
                    ? new Call(symbol, false, false, false)
                    : null;
            }

            // services.Configure<RouteOptions>(…) and its relatives, also with the type argument
            // inferred from a delegate.
            return symbol.TypeArguments is [var configured] && configured.ToDisplayString() == RouteOptions ? new Call(symbol, false, false, forAll) : null;
        }

        // The call does not bind (an incomplete reference set): the written names.
        if (text == "AddRouting")
            return invocation.ArgumentList.Arguments.Count > 0 ? new Call(null, false, false, false) : null;
        if (text is "Bind" or "BindConfiguration")
            return null;
        if (name is GenericNameSyntax { TypeArgumentList.Arguments: [var typeArgument] })
            return typeArgument.ToString() is "RouteOptions" or RouteOptions ? new Call(null, false, false, forAll) : null;
        return invocation.Expression is MemberAccessExpressionSyntax member && member.Expression.ToString().Contains("AddOptions<RouteOptions>", StringComparison.Ordinal)
            ? new Call(null, false, true, false)
            : null;
    }

    internal enum NameKind { Default, Other, Unknown }

    /// <summary>
    /// Which named options the call configures: the default ones (no name, <c>""</c>,
    /// <c>Options.DefaultName</c>, or every name), others (a constant name), or unknown.
    /// </summary>
    private static NameKind OptionsName(Call call, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (call.ForAll)
            return NameKind.Default;

        if (call.OfBuilder)
        {
            // The builder's name is the argument of the AddOptions call it comes from.
            return invocation.Expression is MemberAccessExpressionSyntax { Expression: InvocationExpressionSyntax creation }
                && creation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddOptions" } or GenericNameSyntax { Identifier.ValueText: "AddOptions" }
                    ? NameOf(creation.ArgumentList.Arguments.Select(a => a.Expression), semanticModel)
                    : NameKind.Unknown;
        }

        return NameOf(
            invocation.ArgumentList.Arguments.Select(a => a.Expression)
                .Where(e => semanticModel.GetTypeInfo(e).ConvertedType is { SpecialType: SpecialType.System_String }),
            semanticModel);
    }

    /// <summary>Which options the names of a call stand for: the default ones where there is none.</summary>
    internal static NameKind NameOf(IEnumerable<ExpressionSyntax> names, SemanticModel semanticModel)
    {
        foreach (var name in names)
        {
            if (semanticModel.GetConstantValue(name) is { HasValue: true } constant)
            {
                // null names every instance, "" is the default name.
                if (constant.Value is string { Length: > 0 })
                    return NameKind.Other;
                continue;
            }
            if (semanticModel.GetSymbolInfo(name).Symbol is IFieldSymbol field && $"{field.ContainingType.ToDisplayString()}.{field.Name}" == DefaultName)
                continue;
            return NameKind.Unknown;
        }
        return NameKind.Default;
    }

    // ── Registrations of an options class ──

    /// <summary>
    /// A call of the framework that names a type implementing <c>IConfigureOptions&lt;RouteOptions&gt;</c>
    /// or a relative: <c>AddSingleton&lt;IConfigureOptions&lt;RouteOptions&gt;, Setup&gt;()</c>,
    /// <c>ConfigureOptions&lt;Setup&gt;()</c>, <c>ServiceDescriptor.Singleton&lt;…&gt;()</c>, an instance
    /// as the argument. A class of the source is read; anything else is unread.
    /// </summary>
    private static void ReadRegistration(InvocationExpressionSyntax invocation, SemanticModel semanticModel, Findings findings)
    {
        if (!MayRegister(invocation, semanticModel, findings.TypeArguments)
            || semanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol { DeclaringSyntaxReferences.Length: 0 } method)
        {
            return;
        }

        var named = method.TypeArguments.OfType<INamedTypeSymbol>().Where(ConfiguresRouteOptions).ToList();
        if (named.Count == 0)
            return;
        if (!IsReached(invocation, semanticModel, findings))
            return;

        var label = $"{method.Name}(…) registers an IConfigureOptions<RouteOptions>";
        if (InConditionalDirective(invocation))
        {
            findings.Doubt(label + " inside #if");
            return;
        }
        if (Conditional(invocation, Enclosing(invocation)))
        {
            findings.Doubt(label + " under a condition");
            return;
        }

        var implementations = named.Where(t => t.TypeKind == TypeKind.Class).ToList();
        if (implementations.Count == 0)
        {
            // Only the interface: the implementation is the argument, an instance or a factory.
            implementations = invocation.ArgumentList.Arguments
                .Select(a => semanticModel.GetTypeInfo(a.Expression).Type)
                .OfType<INamedTypeSymbol>()
                .Where(t => t.TypeKind == TypeKind.Class && ConfiguresRouteOptions(t))
                .ToList();
            if (implementations.Count == 0)
            {
                findings.Doubt(label + " that is not a class of the source");
                return;
            }
        }

        foreach (var implementation in implementations)
        {
            if (implementation.DeclaringSyntaxReferences.Length > 0)
                findings.Registered.Add(implementation);
            else
                findings.Doubt($"{label}, {implementation.Name}, whose source is not read");
        }
    }

    /// <summary>
    /// Whether the call may name an options class, decided without binding it: a call is bound with
    /// the whole body it is in, and the migrations of a database alone can be several hundred
    /// thousand calls. Written type arguments are resolved by themselves, each once per member.
    /// Where they are inferred, the method's name has to be one of a registration
    /// (<c>AddSingleton</c>, <c>TryAddScoped</c>, <c>ServiceDescriptor.Transient</c>, and
    /// <c>Register…</c> and <c>Decorate…</c> of other containers).
    /// </summary>
    /// <param name="invocation">The call.</param>
    /// <param name="semanticModel">The model of its file.</param>
    /// <param name="typeArguments">What was resolved before: by the member and the text of the type argument, whether it may be an options class.</param>
    internal static bool MayRegister(
        InvocationExpressionSyntax invocation, SemanticModel semanticModel, Dictionary<(SyntaxNode Member, string Text), bool> typeArguments)
    {
        SimpleNameSyntax? name = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            MemberBindingExpressionSyntax binding => binding.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };
        // Called in another form, (services.ConfigureOptions<Setup>)(): rare, so it is bound.
        if (name is null)
            return true;
        if (name is GenericNameSyntax generic)
            return generic.TypeArgumentList.Arguments.Any(a => a is not PredefinedTypeSyntax && MayBeOptionsClass(a, semanticModel, typeArguments));

        // Add itself takes a ServiceDescriptor, which is a call of its own.
        var text = name.Identifier.ValueText;
        return text != "Add"
            && (text.StartsWith("Add", StringComparison.Ordinal) || text.StartsWith("TryAdd", StringComparison.Ordinal)
                || text.StartsWith("Register", StringComparison.Ordinal) || text.StartsWith("Decorate", StringComparison.Ordinal)
                || text.EndsWith("Singleton", StringComparison.Ordinal) || text.EndsWith("Scoped", StringComparison.Ordinal) || text.EndsWith("Transient", StringComparison.Ordinal));
    }

    private static bool MayBeOptionsClass(TypeSyntax argument, SemanticModel semanticModel, Dictionary<(SyntaxNode Member, string Text), bool> typeArguments)
    {
        // T? of a class is T, and of a struct no options class; that is left to the call.
        if (argument is NullableTypeSyntax nullable)
            argument = nullable.ElementType;
        var member = argument.FirstAncestorOrSelf<MemberDeclarationSyntax>() ?? argument.SyntaxTree.GetRoot();
        var key = (member, argument.ToString());
        if (typeArguments.TryGetValue(key, out var known))
            return known;

        // At the start of the member, where no body has to be bound. A type is the member only for
        // the arguments of its base class, which see its nested types: there it is the argument's
        // own place. A name that does not resolve is left to the call.
        var position = member is TypeDeclarationSyntax ? argument.SpanStart : member.SpanStart;
        var type = semanticModel.GetSpeculativeTypeInfo(position, argument, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
        return typeArguments[key] = type is null or IErrorTypeSymbol || (type is INamedTypeSymbol named && ConfiguresRouteOptions(named));
    }

    private static bool ConfiguresRouteOptions(INamedTypeSymbol type)
        => type.AllInterfaces.Prepend(type).Any(i => i.TypeArguments is [var options]
            && options.ToDisplayString() == RouteOptions
            && ConfigureInterfaces.Contains(i.OriginalDefinition.ToDisplayString()));

    /// <summary>The <c>Configure</c> and <c>PostConfigure</c> methods of an options class.</summary>
    private static IEnumerable<IMethodSymbol> ConfigureMethods(INamedTypeSymbol type)
        => type.GetMembers().OfType<IMethodSymbol>().Where(m => (m.Name is "Configure" or "PostConfigure" || m.ExplicitInterfaceImplementations.Length > 0)
            && m.Parameters.Any(p => p.Type.ToDisplayString() == RouteOptions));

    // ── The bodies ──

    /// <summary>
    /// Reads the assignments to the switch in the bodies. A body without a call site starts a
    /// group (a lambda's own body, a method's); the bodies after it are the helpers it calls.
    /// </summary>
    private static void Read(IReadOnlyList<ConfigurationLambda.Body> bodies, Findings findings)
    {
        SyntaxNode? root = null;
        foreach (var body in bodies)
        {
            if (body.CallSite is null)
                root = body.Node;

            // A body of another compilation is read with that compilation's model, never with ours.
            var model = ConfigurationLambda.ModelFor(body.Node, findings.Compilation);
            // A helper whose call is conditional sets the switch conditionally.
            var callConditional = body.CallSite is { } site && root is not null && (Conditional(site, root) || InConditionalDirective(site));

            foreach (var assignment in body.Node.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
            {
                if (!AssignsSwitch(assignment, model))
                    continue;
                if (assignment.Parent is InitializerExpressionSyntax)
                    findings.Doubt("LowercaseUrls is set in an object initializer");
                else if (callConditional || Conditional(assignment, body.Node) || InConditionalDirective(assignment))
                    findings.Doubt("LowercaseUrls is set under a condition");
                else if (model?.GetConstantValue(assignment.Right) is { HasValue: true, Value: bool constant })
                    findings.Values.Add(constant);
                else
                    findings.Doubt("LowercaseUrls is set to a value that is no constant");
            }

            // The options handed on to a method that has no source: what it sets is not known.
            if (body.CallSite is null && model is not null && HandsOptionsOn(body.Node, model) is { } unread)
                findings.Doubt(unread);
        }
    }

    /// <summary>Whether the assignment sets <c>LowercaseUrls</c> of a <c>RouteOptions</c>.</summary>
    private static bool AssignsSwitch(AssignmentExpressionSyntax assignment, SemanticModel? model)
    {
        var member = assignment.Left switch
        {
            MemberAccessExpressionSyntax access => access.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null,
        };
        if (member != "LowercaseUrls")
            return false;

        // The member of another type with the same name is none of this; where the reference does
        // not bind, the written name is taken.
        return model?.GetSymbolInfo(assignment.Left).Symbol is not IPropertySymbol property
            || property.ContainingType.ToDisplayString() == RouteOptions;
    }

    /// <summary>Whether something between <paramref name="node"/> and <paramref name="root"/> may keep it from running.</summary>
    private static bool Conditional(SyntaxNode node, SyntaxNode root)
    {
        // An expression-bodied lambda's body is the node itself.
        if (node == root)
            return false;
        for (var current = node.Parent; current is not null && current != root; current = current.Parent)
        {
            if (current is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax || IsConditional(current))
                return true;
        }
        return false;
    }

    /// <summary>Whether what is written inside the node may not run, or not once.</summary>
    internal static bool IsConditional(SyntaxNode node)
        => node is IfStatementSyntax or ElseClauseSyntax or ConditionalExpressionSyntax or ConditionalAccessExpressionSyntax
                or SwitchStatementSyntax or SwitchExpressionSyntax
                or ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax
                or TryStatementSyntax or CatchClauseSyntax or FinallyClauseSyntax
            || node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression)
            || node.IsKind(SyntaxKind.CoalesceExpression) || node.IsKind(SyntaxKind.CoalesceAssignmentExpression);

    /// <summary>The statement of the top-level statements, or the method or local function, the call is in.</summary>
    private static SyntaxNode Enclosing(SyntaxNode node)
    {
        for (var current = node.Parent; current is not null; current = current.Parent)
        {
            if (current is GlobalStatementSyntax or BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax)
                return current;
        }
        return node.SyntaxTree.GetRoot();
    }

    /// <summary>Whether the node is inside an <c>#if</c> … <c>#endif</c> region that is compiled.</summary>
    internal static bool InConditionalDirective(SyntaxNode node)
    {
        var open = new Stack<int>();
        foreach (var directive in node.SyntaxTree.GetRoot().DescendantTrivia().Where(t => t.IsDirective).Select(t => t.GetStructure()))
        {
            if (directive is IfDirectiveTriviaSyntax)
            {
                open.Push(directive.SpanStart);
            }
            else if (directive is EndIfDirectiveTriviaSyntax && open.Count > 0)
            {
                var start = open.Pop();
                if (node.SpanStart > start && node.SpanStart < directive.SpanStart)
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// A call in the body that passes the options object itself to a method without source that
    /// is not ASP.NET Core's own (a package, a referenced assembly, the configuration binder);
    /// null when there is none. A call to a method of the source is followed instead.
    /// </summary>
    private static string? HandsOptionsOn(SyntaxNode body, SemanticModel model)
    {
        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol { DeclaringSyntaxReferences.Length: 0, MethodKind: not MethodKind.DelegateInvoke } method
                || method.ContainingNamespace?.ToDisplayString().StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true)
            {
                continue;
            }

            var passesOptions = call.ArgumentList.Arguments.Any(a => model.GetTypeInfo(a.Expression).Type?.ToDisplayString() == RouteOptions)
                || (method.IsExtensionMethod && call.Expression is MemberAccessExpressionSyntax receiver
                    && model.GetTypeInfo(receiver.Expression).Type?.ToDisplayString() == RouteOptions);
            if (passesOptions)
                return $"{method.ContainingType?.Name}.{method.Name}(…) is handed the options";
        }
        return null;
    }

    private static bool IsConfiguration(ITypeSymbol type)
        => type.ToDisplayString() == Configuration || type.AllInterfaces.Any(i => i.ToDisplayString() == Configuration);

    // ── Code that runs ──

    /// <summary>
    /// Whether the call is in code that is taken to run: the top-level statements, a method or
    /// local function the source refers to by name, or a method ASP.NET Core calls by convention
    /// (<c>ConfigureServices</c>, <c>Configure{Environment}Services</c> with an
    /// <c>IServiceCollection</c>). Whether the referring code runs is not followed.
    /// </summary>
    private static bool IsReached(InvocationExpressionSyntax invocation, SemanticModel semanticModel, Findings findings)
    {
        for (var current = invocation.Parent; current is not null; current = current.Parent)
        {
            switch (current)
            {
                case GlobalStatementSyntax:
                    return true;
                case LocalFunctionStatementSyntax or MethodDeclarationSyntax:
                    return semanticModel.GetDeclaredSymbol(current) is not IMethodSymbol method
                        || CalledByConvention(method)
                        || IsReferenced(method, findings);
                case BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or BaseTypeDeclarationSyntax:
                    return true;
            }
        }
        return true;
    }

    private static bool CalledByConvention(IMethodSymbol method)
        => method.Name.StartsWith("Configure", StringComparison.Ordinal) && method.Name.EndsWith("Services", StringComparison.Ordinal)
            && method.Parameters.Any(p => p.Type.ToDisplayString() == ServiceCollection);

    /// <summary>Whether a name in the source, other than the declaration itself, refers to the method.</summary>
    private static bool IsReferenced(IMethodSymbol method, Findings findings)
    {
        if (findings.Referenced.TryGetValue(method, out var known))
            return known;

        var found = false;
        foreach (var tree in findings.Compilation.SyntaxTrees)
        {
            var names = tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>().Where(n => n.Identifier.ValueText == method.Name).ToList();
            if (names.Count == 0)
                continue;
            var model = findings.Compilation.GetSemanticModel(tree);
            found = names.Any(n => model.GetSymbolInfo(n) is var info
                && (info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols.AsEnumerable())
                    .OfType<IMethodSymbol>()
                    .Any(m => SymbolEqualityComparer.Default.Equals((m.ReducedFrom ?? m).OriginalDefinition, method.OriginalDefinition)));
            if (found)
                break;
        }

        findings.Referenced[method] = found;
        return found;
    }
}
