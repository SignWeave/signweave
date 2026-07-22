using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Predicates that decide whether a property or parameter should be stripped
/// from the IR because it never crosses the wire (CancellationToken,
/// [FromServices], framework types, [JsonIgnore]).
/// </summary>
internal static class ServerOnlyFilter
{
    private const string CancellationTokenFullName = "System.Threading.CancellationToken";
    private const string HttpContextFullName = "Microsoft.AspNetCore.Http.HttpContext";
    private const string HubCallerContextFullName = "Microsoft.AspNetCore.SignalR.HubCallerContext";
    private const string FromServicesFullName = "Microsoft.AspNetCore.Mvc.FromServicesAttribute";
    private const string JsonIgnoreFullName = "System.Text.Json.Serialization.JsonIgnoreAttribute";
    private const string AspNetCoreNamespacePrefix = "Microsoft.AspNetCore.";

    /// <summary>
    /// True when the parameter is server-only and must NOT appear in the IR.
    /// </summary>
    public static bool IsServerOnly(IParameterSymbol param)
    {
        var typeName = param.Type.OriginalDefinition.ToDisplayString();
        if (typeName == CancellationTokenFullName)
            return true;
        if (typeName == HttpContextFullName)
            return true;
        if (typeName == HubCallerContextFullName)
            return true;

        if (typeName.StartsWith(AspNetCoreNamespacePrefix, StringComparison.Ordinal))
            return true;

        foreach (var attr in param.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == FromServicesFullName)
                return true;
        }

        return false;
    }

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
