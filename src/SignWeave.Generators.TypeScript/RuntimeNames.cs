using System.Text;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Names of the runtime that more than one template writes (#292): the helpers and types of a
/// result, which the entry point of every TypeScript target exports. The helper that lets the
/// named statuses through is called expectStatus, not expect, so that a test file can import it
/// next to the expect of Vitest, Jest or Playwright (ADR 0040).
/// </summary>
internal static class RuntimeNames
{
    /// <summary>The helper that resolves to the arms of the statuses named and throws an ApiError for every other arm.</summary>
    public const string ExpectStatus = "expectStatus";

    /// <summary>
    /// The values an entry point exports: the error and the helpers, and what a hook returns for a
    /// response it has dealt with and what asks for it (handled, isHandled, #362).
    /// </summary>
    private static readonly string[] Values = ["ApiError", ExpectStatus, "handled", "isErrorOf", "isHandled", "ok"];

    /// <summary>
    /// The types an entry point exports: the arms of a result, SuccessStatus (every 2xx status, the
    /// status of a success nothing declares, ADR 0040), ResponseOf to name the arms of a method, and
    /// HttpOperation, the operation an arm and an ApiError came from (#406), and ApiProblem, the
    /// problem of an ApiError (#404). The types the helpers
    /// are typed with (DeclaredResponse, AnyApiResponse, DeclaredStatus, SuccessBody) stay in the
    /// runtime: a caller's code does not name them, and the declarations of a caller's module do not
    /// need them, since a call resolves them (#292).
    /// </summary>
    private static readonly string[] Types =
    [
        "ApiProblem", "ApiResponse", "ApiResponseNoBody", "ApiResponseNullWithoutKind", "ApiResponseOptionalBody",
        "ApiResponseWithKind", "ApiResponseWithoutKind", "HttpOperation", "ResponseOf", "SuccessStatus", "UnexpectedResponse",
    ];

    /// <summary>
    /// The types of the shipped adapter an entry point exports: what its hooks get, so that a hook
    /// written on its own is typed without an import from the runtime (#362).
    /// </summary>
    private static readonly string[] HttpClientTypes = ["ResponseContext"];

    /// <summary>
    /// The export of the result's helpers and types from <paramref name="module"/>, and of the
    /// hooks' types from <paramref name="httpClientModule"/>, each line ending in a line break: the
    /// entry point's re-export of what a caller of the REST clients needs.
    /// </summary>
    public static string Exports(string module, string httpClientModule)
    {
        var sb = new StringBuilder();
        sb.Append("export { ").Append(string.Join(", ", Values.Order(StringComparer.Ordinal))).Append(" } from \"").Append(module).AppendLine("\";");
        sb.AppendLine("export type {");
        foreach (var type in Types.Order(StringComparer.Ordinal))
            sb.Append("    ").Append(type).AppendLine(",");
        sb.Append("} from \"").Append(module).AppendLine("\";");
        sb.Append("export type { ").Append(string.Join(", ", HttpClientTypes)).Append(" } from \"").Append(httpClientModule).AppendLine("\";");
        // EmittedFile makes the line endings LF.
        return sb.ToString();
    }
}
