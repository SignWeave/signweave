using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Finds actions whose success response is a file: <c>TypedResults.File</c>/<c>Stream</c>
/// (<c>File*HttpResult</c>, <c>PushStreamHttpResult</c>), an MVC <c>FileResult</c> or a returned
/// <c>Stream</c> — as the return type, a <c>Results&lt;…&gt;</c> arm, the <c>T</c> of
/// <c>ActionResult&lt;T&gt;</c>, or a 2xx <c>[ProducesResponseType]</c>. The generated clients read
/// JSON or text bodies only, so such an operation is left out rather than given a body type the
/// client can neither compile nor parse.
/// </summary>
internal static class FileResponses
{
    private const string HttpResultsNamespace = "Microsoft.AspNetCore.Http.HttpResults";

    private static readonly HashSet<string> HttpResultFileTypes =
    [
        "FileContentHttpResult",
        "FileStreamHttpResult",
        "PhysicalFileHttpResult",
        "VirtualFileHttpResult",
        "PushStreamHttpResult",
    ];

    /// <summary>The name of the file type <paramref name="action"/> answers with, or null.</summary>
    public static string? Find(IMethodSymbol action, INamedTypeSymbol controller)
        => ReturnedTypes(action.ReturnType)
            .Concat(ResponseAnnotations.SuccessTypes(action, controller))
            .FirstOrDefault(IsFile)?.Name;

    private static IEnumerable<ITypeSymbol> ReturnedTypes(ITypeSymbol returnType)
    {
        var type = returnType;
        if (type is INamedTypeSymbol { TypeArguments.Length: 1 } task
            && task.OriginalDefinition.ToDisplayString() is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>")
        {
            type = task.TypeArguments[0];
        }

        if (type is not INamedTypeSymbol named)
            return [type];

        var openName = named.OriginalDefinition.ToDisplayString();
        if (named.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace && named.OriginalDefinition.Name == "Results")
            return named.TypeArguments;
        if (openName == "Microsoft.AspNetCore.Mvc.ActionResult<TValue>")
            return named.TypeArguments;
        return [named];
    }

    private static bool IsFile(ITypeSymbol type)
    {
        for (var current = type as INamedTypeSymbol; current is not null; current = current.BaseType)
        {
            var ns = current.ContainingNamespace?.ToDisplayString();
            if ((ns == HttpResultsNamespace && HttpResultFileTypes.Contains(current.Name))
                || (ns == "Microsoft.AspNetCore.Mvc" && current.Name == "FileResult")
                || (ns == "System.IO" && current.Name == "Stream"))
            {
                return true;
            }
        }
        return false;
    }
}
