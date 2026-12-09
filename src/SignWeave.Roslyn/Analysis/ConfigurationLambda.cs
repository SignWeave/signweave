using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Finds the code an options lambda runs: <c>AddJsonOptions(o =&gt; …)</c>,
/// <c>AddControllers(o =&gt; …)</c> and the like. The detectors of app-wide settings
/// (<see cref="JsonOptionsDetector"/>, <see cref="AppResponsesDetector"/>) share how far a
/// lambda is followed, so they see the same code.
/// </summary>
internal static class ConfigurationLambda
{
    /// <summary>
    /// The body of <paramref name="lambda"/>, then the bodies of the helpers it calls, one level
    /// deep. Empty when the argument is not a lambda.
    /// <list type="bullet">
    ///   <item>A call that binds to a method or local function of the source: its body.</item>
    ///   <item>A call of a lambda-valued variable (it binds to the delegate's <c>Invoke</c>): the
    ///   lambda assigned to that variable.</item>
    ///   <item>A call that binds to anything else, a method of the framework or of a package
    ///   (<c>options.Converters.Add(…)</c>, <c>options.Filters.Add(…)</c>): nothing. It is no
    ///   helper of the backend, and a source method that happens to have its name is not what
    ///   is called (#186).</item>
    ///   <item>A call the semantic model cannot bind (an incomplete reference set): every
    ///   method, local function and lambda-valued variable of that name in the compilation.</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// The name fallback can pick up a same-named helper in another file. That is accepted for
    /// a call that does not bind: two helpers of one name with conflicting settings in one
    /// project are implausible, and without it a build with missing references detects nothing.
    /// </remarks>
    public static IEnumerable<SyntaxNode> Bodies(ExpressionSyntax lambda, SemanticModel semanticModel)
        => BodiesWithCalls(lambda, semanticModel).Select(body => body.Node);

    /// <summary>
    /// <see cref="Bodies"/>, each with the call that runs it, for a detector to which the order
    /// of the statements matters, or the type arguments a helper is called with.
    /// </summary>
    public static IEnumerable<Body> BodiesWithCalls(ExpressionSyntax lambda, SemanticModel semanticModel)
        => LambdaBody(lambda) is { } body ? WithHelpers(body, semanticModel) : [];

    /// <summary>A body an options lambda runs.</summary>
    /// <param name="Node">The body.</param>
    /// <param name="CallSite">The call in the lambda's body that runs it; null for the lambda's own body.</param>
    /// <param name="Call">
    /// The method that call binds to, as it is called (with its type arguments); null for the
    /// lambda's own body, for a delegate and for a call that does not bind.
    /// </param>
    public readonly record struct Body(SyntaxNode Node, InvocationExpressionSyntax? CallSite, IMethodSymbol? Call);

    /// <summary>
    /// <see cref="Bodies"/>, also for a method group in place of the lambda
    /// (<c>Configure&lt;T&gt;(Setup.Apply)</c>): the body of the method it names, where that is in
    /// the source, and the helpers that body calls.
    /// </summary>
    public static IEnumerable<SyntaxNode> BodiesOf(ExpressionSyntax configure, SemanticModel semanticModel)
        => BodiesWithCallsOf(configure, semanticModel).Select(body => body.Node);

    /// <summary>
    /// <see cref="BodiesOf(ExpressionSyntax, SemanticModel)"/>, each with the call that runs it,
    /// as <see cref="BodiesWithCalls"/> gives them. A body that starts a new group (the lambda's
    /// own, or that of the method a method group names) has no call site.
    /// </summary>
    public static IEnumerable<Body> BodiesWithCallsOf(ExpressionSyntax configure, SemanticModel semanticModel)
    {
        if (LambdaBody(configure) is { } lambdaBody)
            return WithHelpers(lambdaBody, semanticModel);

        if (configure is not (IdentifierNameSyntax or MemberAccessExpressionSyntax)
            || semanticModel.GetSymbolInfo(configure).Symbol is not IMethodSymbol method)
        {
            return [];
        }

        return BodiesWithCallsOf(method, semanticModel.Compilation);
    }

    /// <summary>The body of a method, as <see cref="Bodies"/> gives the body of a lambda; null for a method without source.</summary>
    public static IEnumerable<SyntaxNode> BodiesOf(IMethodSymbol method, Compilation compilation)
        => BodiesWithCallsOf(method, compilation).Select(body => body.Node);

    /// <summary><see cref="BodiesOf(IMethodSymbol, Compilation)"/>, each with the call that runs it.</summary>
    public static IEnumerable<Body> BodiesWithCallsOf(IMethodSymbol method, Compilation compilation)
        => method.DeclaringSyntaxReferences
            .Select(declaration => CallableBody(declaration.GetSyntax()))
            .OfType<SyntaxNode>()
            .SelectMany(body => ModelFor(body, compilation) is { } model ? WithHelpers(body, model) : [new Body(body, null, null)]);

    /// <summary>
    /// The semantic model for a body <see cref="Bodies"/> returned. A helper of a referenced
    /// project has its syntax in that project's compilation, and a compilation must never be
    /// asked for a tree it does not own: the model then comes from the compilation that does,
    /// where it is at hand as a project reference. Null when none has the tree.
    /// </summary>
    public static SemanticModel? ModelFor(SyntaxNode node, Compilation compilation)
    {
        var seen = new HashSet<Compilation>();
        var pending = new Queue<Compilation>([compilation]);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (!seen.Add(current))
                continue;
            if (current.ContainsSyntaxTree(node.SyntaxTree))
                return current.GetSemanticModel(node.SyntaxTree);
            foreach (var reference in current.References.OfType<CompilationReference>())
                pending.Enqueue(reference.Compilation);
        }
        return null;
    }

    private static IEnumerable<Body> WithHelpers(SyntaxNode body, SemanticModel semanticModel)
    {
        yield return new Body(body, null, null);

        foreach (var nestedInvocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (semanticModel.GetSymbolInfo(nestedInvocation).Symbol is IMethodSymbol method)
            {
                // The call binds: only what it binds to is followed, and only in the source.
                var declarations = method.MethodKind == MethodKind.DelegateInvoke
                    ? DelegateDeclarations(nestedInvocation, semanticModel)
                    : method.DeclaringSyntaxReferences;
                foreach (var declaration in declarations)
                {
                    if (CallableBody(declaration.GetSyntax()) is { } helperBody)
                        yield return new Body(helperBody, nestedInvocation, method.MethodKind == MethodKind.DelegateInvoke ? null : method);
                }
                continue;
            }

            foreach (var helperBody in BodiesByName(nestedInvocation, semanticModel.Compilation))
                yield return new Body(helperBody, nestedInvocation, null);
        }
    }

    /// <summary>
    /// Where the variable is declared whose value a delegate call runs:
    /// <c>configure(o.X)</c> for <c>Action&lt;T&gt; configure = o =&gt; …;</c>, a local or a field.
    /// </summary>
    private static IEnumerable<SyntaxReference> DelegateDeclarations(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
        => semanticModel.GetSymbolInfo(invocation.Expression).Symbol is (ILocalSymbol or IFieldSymbol) and { } variable
            ? variable.DeclaringSyntaxReferences
            : [];

    private static IEnumerable<SyntaxNode> BodiesByName(InvocationExpressionSyntax invocation, Compilation compilation)
    {
        var name = invocation.Expression switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            _ => null,
        };
        if (string.IsNullOrEmpty(name))
            yield break;

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            foreach (var declaration in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (declaration.Identifier.ValueText == name && CallableBody(declaration) is { } body)
                    yield return body;
            }
            foreach (var local in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            {
                if (local.Identifier.ValueText == name && CallableBody(local) is { } body)
                    yield return body;
            }
            // Lambda-valued helpers: `Action<JsonSerializerOptions> configure = o => ...;`
            // invoked as `configure(o.X)`. The invocation binds to a delegate (no source
            // declaration), so the lambda assigned to the matching local or field is walked.
            foreach (var declarator in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (declarator.Identifier.ValueText == name && LambdaBody(declarator.Initializer?.Value) is { } body)
                    yield return body;
            }
        }
    }

    /// <summary>
    /// The block or expression body of a method or local function declaration, or the body of
    /// the lambda a variable is initialized with.
    /// </summary>
    private static SyntaxNode? CallableBody(SyntaxNode node) => node switch
    {
        VariableDeclaratorSyntax { Initializer.Value: { } value } => LambdaBody(value),
        MethodDeclarationSyntax { Body: { } body } => body,
        MethodDeclarationSyntax { ExpressionBody.Expression: { } expression } => expression,
        LocalFunctionStatementSyntax { Body: { } body } => body,
        LocalFunctionStatementSyntax { ExpressionBody.Expression: { } expression } => expression,
        _ => null,
    };

    private static SyntaxNode? LambdaBody(ExpressionSyntax? expression) => expression switch
    {
        SimpleLambdaExpressionSyntax simple => simple.Body,
        ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.Body,
        _ => null,
    };
}
