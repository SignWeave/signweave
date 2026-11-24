using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Finds the minimal API endpoints of a backend (#60): <c>MapGet</c>, <c>MapPost</c>,
/// <c>MapPut</c>, <c>MapDelete</c>, <c>MapPatch</c>, <c>MapMethods</c> and <c>Map</c> with a
/// handler. They are not read, only controllers and hubs are, so a backend that has some gets
/// one warning that says so. Nothing is extracted from them.
/// </summary>
internal static class MinimalApiDetector
{
    private const string EndpointExtensions = "Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions";

    /// <summary>The routes the warning names before "and n more".</summary>
    private const int Shown = 3;

    /// <summary>
    /// The warning for the backend's minimal API endpoints, or null when it has none. The
    /// endpoints are in the order of their files and of their place in the file, so the text
    /// is the same on every machine; no path is part of it.
    /// </summary>
    public static SignWeaveDiagnostic? Report(Compilation compilation)
    {
        var endpoints = new List<string>();
        foreach (var tree in compilation.SyntaxTrees.OrderBy(t => Path.GetFileName(t.FilePath), StringComparer.Ordinal).ThenBy(t => t.FilePath, StringComparer.Ordinal))
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().OrderBy(i => i.SpanStart))
            {
                if (Endpoint(invocation, semanticModel) is { } endpoint)
                    endpoints.Add(endpoint);
            }
        }

        if (endpoints.Count == 0)
            return null;

        var shown = string.Join(", ", endpoints.Take(Shown));
        var more = endpoints.Count > Shown ? $" and {endpoints.Count - Shown} more" : string.Empty;
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.MinimalApisNotRead,
            "MinimalApis",
            $"The backend maps {endpoints.Count} minimal API {(endpoints.Count == 1 ? "endpoint" : "endpoints")} (MapGet, MapPost, MapGroup …): {shown}{more}. "
            + "Minimal APIs are not part of the generated client: only controllers and hubs are read, and a type that only such an endpoint uses is not generated. "
            + "Move an endpoint a client is to call into a controller; accept the warning in a warnings baseline for the others, such as a health check.");
    }

    /// <summary>The endpoint a call maps, e.g. <c>GET /api/notes/{id}</c>; null for any other call.</summary>
    private static string? Endpoint(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        // By the bound method, whatever the endpoints are mapped on: the application, an
        // IEndpointRouteBuilder or a route group. A method of the backend's own with such a
        // name, MapControllers, MapHub and the framework's own endpoints are declared elsewhere.
        if (invocation.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name, Expression: var receiver }
            || name is not ("Map" or "MapGet" or "MapPost" or "MapPut" or "MapDelete" or "MapPatch" or "MapMethods")
            || semanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method
            || (method.ReducedFrom ?? method).ContainingType?.ToDisplayString() != EndpointExtensions)
        {
            return null;
        }

        var arguments = invocation.ArgumentList.Arguments;
        var pattern = arguments.Count > 0 && semanticModel.GetConstantValue(arguments[0].Expression) is { HasValue: true, Value: string text }
            ? text
            : "…";
        var verb = name switch
        {
            "Map" => "ANY",
            "MapMethods" => arguments.Count > 1 && Verbs(arguments[1].Expression, semanticModel) is { Count: > 0 } verbs ? string.Join("|", verbs) : "ANY",
            _ => name["Map".Length..].ToUpperInvariant(),
        };
        return $"{verb} /{Join(GroupPrefix(receiver, semanticModel), pattern)}";
    }

    /// <summary>The HTTP methods of <c>MapMethods</c>, where they are written as an array of constants.</summary>
    private static List<string>? Verbs(ExpressionSyntax expression, SemanticModel semanticModel)
    {
        var elements = expression switch
        {
            ImplicitArrayCreationExpressionSyntax array => array.Initializer.Expressions.AsEnumerable(),
            ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions,
            CollectionExpressionSyntax collection => collection.Elements.OfType<ExpressionElementSyntax>().Select(e => e.Expression),
            _ => null,
        };
        return elements?
            .Select(e => semanticModel.GetConstantValue(e) is { HasValue: true, Value: string verb } ? verb.ToUpperInvariant() : null)
            .OfType<string>()
            .ToList();
    }

    /// <summary>
    /// The prefix of the route group an endpoint is mapped on, where it is written out:
    /// <c>app.MapGroup("/api").MapGet(…)</c>, also through a local variable and through calls
    /// in between (<c>.RequireAuthorization()</c>). A group that comes from elsewhere (a
    /// parameter, a field) has no known prefix; the endpoint's own pattern is shown then.
    /// </summary>
    private static string GroupPrefix(ExpressionSyntax receiver, SemanticModel semanticModel, int depth = 0)
    {
        if (depth > 8)
            return string.Empty;

        switch (receiver)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return GroupPrefix(parenthesized.Expression, semanticModel, depth + 1);

            case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name, Expression: var inner } } call:
                var before = GroupPrefix(inner, semanticModel, depth + 1);
                return name == "MapGroup"
                    && call.ArgumentList.Arguments.Count > 0
                    && semanticModel.GetConstantValue(call.ArgumentList.Arguments[0].Expression) is { HasValue: true, Value: string prefix }
                        ? Join(before, prefix)
                        : before;

            case IdentifierNameSyntax identifier
                when semanticModel.GetSymbolInfo(identifier).Symbol is ILocalSymbol { DeclaringSyntaxReferences: [var declaration] }
                    && declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } value }
                    && value.SyntaxTree == semanticModel.SyntaxTree:
                return GroupPrefix(value, semanticModel, depth + 1);

            default:
                return string.Empty;
        }
    }

    private static string Join(string prefix, string pattern)
        => string.Join("/", new[] { prefix.Trim('/'), pattern.Trim('/') }.Where(part => part.Length > 0));
}
