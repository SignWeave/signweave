using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// A controller has two JSON option sets (#138, ADR 0025): request bodies and <c>ActionResult&lt;T&gt;</c>
/// / <c>T</c> responses use <c>AddJsonOptions</c>, while the responses of actions that return
/// <c>IResult</c> (TypedResults, Results&lt;…&gt;) use the HTTP JSON options
/// (<c>ConfigureHttpJsonOptions</c>). The client is typed with the first set; when the second
/// differs, those responses don't match it, and SW1002 names them.
/// </summary>
internal static class HttpJsonOptions
{
    private const int ListedOperations = 5;

    /// <param name="rest">The REST context the client is typed with (AddJsonOptions, or the serialization.rest override).</param>
    /// <param name="httpResults">The HTTP JSON options' context; null when there is nothing to compare (SW1001).</param>
    /// <param name="operations">The operations that return an IResult with a response body, as <c>Resource.Action</c>.</param>
    /// <param name="diagnostics">Receives SW1002.</param>
    public static void Check(
        JsonContext rest, JsonContext? httpResults, IReadOnlyList<string> operations, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        if (httpResults is null || operations.Count == 0)
            return;

        var differences = new List<string>();
        if (rest.PropertyNaming != httpResults.PropertyNaming)
            differences.Add($"property names are {rest.PropertyNaming} via AddJsonOptions but {httpResults.PropertyNaming} via the HTTP JSON options");
        if (EnumFormat(rest) != EnumFormat(httpResults))
            differences.Add($"enums are {EnumFormat(rest)} via AddJsonOptions but {EnumFormat(httpResults)} via the HTTP JSON options");
        // A key the client's type always has is missing from those responses, or the reverse (ADR 0033).
        if (rest.DefaultIgnoreCondition != httpResults.DefaultIgnoreCondition)
            differences.Add($"the ignore condition is {rest.DefaultIgnoreCondition} via AddJsonOptions but {httpResults.DefaultIgnoreCondition} via the HTTP JSON options");
        if (differences.Count == 0)
            return;

        var listed = string.Join(", ", operations.Order(StringComparer.Ordinal).Take(ListedOperations));
        var more = operations.Count > ListedOperations ? $" and {operations.Count - ListedOperations} more" : string.Empty;
        diagnostics.Add(new SignWeaveDiagnostic(
            DiagnosticCatalog.HttpJsonOptionsDiffer,
            "serialization.rest",
            "Controller actions that return IResult (TypedResults, Results<…>) write their responses with the HTTP JSON options "
            + $"(ConfigureHttpJsonOptions), and those differ from AddJsonOptions: {string.Join("; ", differences)}. "
            + "The client is typed with AddJsonOptions (or serialization.rest), and request bodies always use them, "
            + $"so the responses of {listed}{more} won't match. Configure both from one helper."));
    }

    private static string EnumFormat(JsonContext context)
        => context.StringEnumsEnabled ? $"strings ({context.DefaultEnumNaming})" : "numbers";
}
