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
    /// deep: a method or local function the call binds to, or, when the semantic model cannot
    /// bind it (an incomplete reference set), every method, local function and lambda-valued
    /// variable of that name in the compilation. Empty when the argument is not a lambda.
    /// </summary>
    /// <remarks>
    /// The name fallback can pick up a same-named helper in another file. That is accepted: two
    /// helpers of one name with conflicting settings in one project are implausible.
    /// </remarks>
    public static IEnumerable<SyntaxNode> Bodies(ExpressionSyntax lambda, SemanticModel semanticModel)
    {
        if (LambdaBody(lambda) is not { } body)
            yield break;

        yield return body;

        foreach (var nestedInvocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            var resolvedAny = false;
            if (semanticModel.GetSymbolInfo(nestedInvocation).Symbol is IMethodSymbol { DeclaringSyntaxReferences.Length: > 0 } method)
            {
                foreach (var syntaxRef in method.DeclaringSyntaxReferences)
                {
                    if (CallableBody(syntaxRef.GetSyntax()) is { } helperBody)
                    {
                        resolvedAny = true;
                        yield return helperBody;
                    }
                }
            }

            if (resolvedAny)
                continue;

            foreach (var helperBody in BodiesByName(nestedInvocation, semanticModel.Compilation))
                yield return helperBody;
        }
    }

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

    /// <summary>The block or expression body of a method or local function declaration.</summary>
    private static SyntaxNode? CallableBody(SyntaxNode node) => node switch
    {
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
