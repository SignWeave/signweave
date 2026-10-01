using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Recognises the types written as a file: <c>TypedResults.File</c>/<c>Stream</c>
/// (<c>File*HttpResult</c>, <c>PushStreamHttpResult</c>), an MVC <c>FileResult</c> or a returned
/// <c>Stream</c>. As a return type, a <c>Results&lt;…&gt;</c> arm, the <c>T</c> of
/// <c>ActionResult&lt;T&gt;</c> or an annotated type, such a response is a binary arm
/// (<see cref="SignWeave.Core.IR.BinaryRef"/>, ADR 0026).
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

    /// <summary>Whether a value of <paramref name="type"/> is written as a binary body.</summary>
    public static bool IsFile(ITypeSymbol type)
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
