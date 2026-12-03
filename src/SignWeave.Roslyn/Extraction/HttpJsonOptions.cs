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
    /// <param name="restEnums">The enums <paramref name="rest"/> converts one by one (JsonStringEnumConverter&lt;T&gt;, #233), with their naming.</param>
    /// <param name="httpEnums">The same for the HTTP JSON options.</param>
    public static void Check(
        JsonContext rest, JsonContext? httpResults, IReadOnlyList<string> operations, ICollection<SignWeaveDiagnostic> diagnostics,
        IReadOnlyDictionary<string, NamingConvention>? restEnums = null, IReadOnlyDictionary<string, NamingConvention>? httpEnums = null)
    {
        if (httpResults is null || operations.Count == 0)
            return;

        var differences = new List<string>();
        if (rest.PropertyNaming != httpResults.PropertyNaming)
            differences.Add($"property names are {rest.PropertyNaming} via AddJsonOptions but {httpResults.PropertyNaming} via the HTTP JSON options");
        // An enum with a converter of its own is compared by what the options come to for it,
        // so the same format reached in two ways is no difference.
        var ownConverters = (restEnums?.Keys ?? []).Concat(httpEnums?.Keys ?? []).Distinct(StringComparer.Ordinal)
            .Where(name => EnumFormat(rest, restEnums, name) != EnumFormat(httpResults, httpEnums, name))
            .Order(StringComparer.Ordinal)
            .ToList();
        if (EnumFormat(rest) != EnumFormat(httpResults) || ownConverters.Count > 0)
        {
            differences.Add(
                $"enums are {EnumFormats(rest, restEnums, ownConverters)} via AddJsonOptions but {EnumFormats(httpResults, httpEnums, ownConverters)} via the HTTP JSON options");
        }
        // A key the client's type always has is missing from those responses, or the reverse (ADR 0033).
        if (rest.DefaultIgnoreCondition != httpResults.DefaultIgnoreCondition)
            differences.Add($"the ignore condition is {rest.DefaultIgnoreCondition} via AddJsonOptions but {httpResults.DefaultIgnoreCondition} via the HTTP JSON options");
        // A member the client's type has is missing from those responses, or the reverse (ADR 0042).
        if (rest.IncludeFields != httpResults.IncludeFields)
            differences.Add($"IncludeFields is {Flag(rest.IncludeFields)} via AddJsonOptions but {Flag(httpResults.IncludeFields)} via the HTTP JSON options");
        if (rest.IgnoreReadOnlyFields != httpResults.IgnoreReadOnlyFields)
            differences.Add($"IgnoreReadOnlyFields is {Flag(rest.IgnoreReadOnlyFields)} via AddJsonOptions but {Flag(httpResults.IgnoreReadOnlyFields)} via the HTTP JSON options");
        if (rest.IgnoreReadOnlyProperties != httpResults.IgnoreReadOnlyProperties)
            differences.Add($"IgnoreReadOnlyProperties is {Flag(rest.IgnoreReadOnlyProperties)} via AddJsonOptions but {Flag(httpResults.IgnoreReadOnlyProperties)} via the HTTP JSON options");
        // A number the client's type has as a number is a string in those responses, or the reverse (ADR 0042).
        if (rest.NumberFormat != httpResults.NumberFormat)
            differences.Add($"numbers are written as {NumberFormat(rest.NumberFormat)} via AddJsonOptions but as {NumberFormat(httpResults.NumberFormat)} via the HTTP JSON options");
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

    private static string Flag(bool value) => value ? "true" : "false";

    private static string NumberFormat(NumberWireFormat format) => format switch
    {
        NumberWireFormat.Number => "numbers",
        NumberWireFormat.String => "strings",
        NumberWireFormat.NamedFloatingPointLiterals => "numbers or names (NaN, Infinity)",
        _ => "strings or names (NaN, Infinity)",
    };

    /// <summary>What the options come to for one enum: its own converter's format, or the format of every enum.</summary>
    private static string EnumFormat(JsonContext context, IReadOnlyDictionary<string, NamingConvention>? own, string name)
        => own is not null && own.TryGetValue(name, out var naming) ? $"strings ({naming})" : EnumFormat(context);

    /// <summary>The format of every enum, and behind it the enums whose own converter says otherwise, among <paramref name="named"/>.</summary>
    private static string EnumFormats(JsonContext context, IReadOnlyDictionary<string, NamingConvention>? own, IReadOnlyList<string> named)
        => string.Join(", ", new[] { EnumFormat(context) }.Concat(named
            .Where(name => EnumFormat(context, own, name) != EnumFormat(context))
            .Select(name => $"{name} {EnumFormat(context, own, name)}")));
}
