using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Predicates that decide whether a property or parameter should be stripped
/// from the IR because it never crosses the wire (CancellationToken, the
/// framework's request objects, services, [JsonIgnore]).
/// </summary>
internal static class ServerOnlyFilter
{
    private const string CancellationTokenFullName = "System.Threading.CancellationToken";
    private const string JsonIgnoreFullName = "System.Text.Json.Serialization.JsonIgnoreAttribute";

    /// <summary>
    /// Parameter types the framework supplies (ADR 0026). An explicit list: any other framework type
    /// is an ordinary parameter, so a wire-carrying one can't vanish silently (#132).
    /// </summary>
    private static readonly HashSet<string> ServerOnlyTypes =
    [
        CancellationTokenFullName,
        "Microsoft.AspNetCore.Http.HttpContext",
        "Microsoft.AspNetCore.Http.HttpRequest",
        "Microsoft.AspNetCore.Http.HttpResponse",
        "System.Security.Claims.ClaimsPrincipal",
        "Microsoft.AspNetCore.SignalR.HubCallerContext",
    ];

    /// <summary>Attributes that make the container supply a parameter.</summary>
    private static readonly HashSet<string> ServiceAttributes =
    [
        "Microsoft.AspNetCore.Mvc.FromServicesAttribute",
        "Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute",
    ];

    /// <summary>
    /// True when the parameter is server-only and must NOT appear in the IR.
    /// </summary>
    public static bool IsServerOnly(IParameterSymbol param)
        => ServerOnlyTypes.Contains(param.Type.OriginalDefinition.ToDisplayString())
           || param.GetAttributes().Any(a => a.AttributeClass is { } c && ServiceAttributes.Contains(c.ToDisplayString()));

    /// <summary>
    /// True when the parameter is a <see cref="System.Threading.CancellationToken"/>.
    /// Used to distinguish the (correct) streaming-method stripping from the (invalid)
    /// non-streaming case, which warrants a build-time diagnostic (issue #22).
    /// </summary>
    public static bool IsCancellationToken(IParameterSymbol param)
        => param.Type.OriginalDefinition.ToDisplayString() == CancellationTokenFullName;

    /// <summary>
    /// True when the property is server-only and must NOT appear in the IR.
    /// </summary>
    public static bool IsServerOnly(IPropertySymbol prop)
    {
        foreach (var attr in prop.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == JsonIgnoreFullName)
                return true;
        }
        return false;
    }
}
