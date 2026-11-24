using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Predicates that decide whether a property or parameter should be stripped
/// from the IR because it never crosses the wire (CancellationToken, the
/// framework's request objects, services). Which properties cross it, and in which direction,
/// is <see cref="Analysis.JsonMemberAccess"/>'s to say.
/// </summary>
internal static class ServerOnlyFilter
{
    private const string CancellationTokenFullName = "System.Threading.CancellationToken";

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

    /// <summary>Whether the attribute makes the container supply the value: <c>[FromServices]</c>, <c>[FromKeyedServices]</c>.</summary>
    public static bool IsServiceAttribute(INamedTypeSymbol attribute) => ServiceAttributes.Contains(attribute.ToDisplayString());

    /// <summary>
    /// True when the parameter is server-only and must NOT appear in the IR.
    /// </summary>
    public static bool IsServerOnly(IParameterSymbol param)
        => ServerOnlyTypes.Contains(param.Type.OriginalDefinition.ToDisplayString())
           || InheritedAttributes.Of(param).Any(a => a.AttributeClass is { } c && ServiceAttributes.Contains(c.ToDisplayString()));

    /// <summary>
    /// True when an action's parameter can only be a service the container injects (#229):
    /// its type is an interface or an abstract class, nothing says that it is polymorphic
    /// (<c>[JsonPolymorphic]</c>, <c>[JsonDerivedType]</c>), and no attribute names a source for
    /// it. Since .NET 7 a registered service needs no <c>[FromServices]</c>, and neither the
    /// serializer nor model binding can create such a type, so a request cannot supply it.
    /// </summary>
    /// <remarks>
    /// A collection interface is no service: the serializer and model binding create it. A
    /// concrete class is not told from a contract here; the container's registrations are not
    /// read.
    /// </remarks>
    public static bool IsInjectedService(IParameterSymbol param)
    {
        const string BindingSource = "Microsoft.AspNetCore.Mvc.ModelBinding.IBindingSourceMetadata";
        const string JsonPolymorphic = "System.Text.Json.Serialization.JsonPolymorphicAttribute";
        const string JsonDerivedType = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";

        if (param.Type is not INamedTypeSymbol { TypeKind: TypeKind.Interface } and not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: true })
            return false;

        var type = (INamedTypeSymbol)param.Type;
        var ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        // Collections, and the form types, which are a request's form (ADR 0026).
        if (ns.StartsWith("System.Collections", StringComparison.Ordinal) || ns == "Microsoft.AspNetCore.Http")
            return false;

        if (type.GetAttributes().Any(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() is { } name
                && (name == JsonPolymorphic || name.StartsWith(JsonDerivedType, StringComparison.Ordinal))))
        {
            return false;
        }

        return !InheritedAttributes.Of(param).Any(a => a.AttributeClass is { } c && c.AllInterfaces.Any(i => i.ToDisplayString() == BindingSource));
    }

    /// <summary>
    /// True when the parameter is a <see cref="System.Threading.CancellationToken"/>.
    /// On a hub method that does not return a stream it is not injected by SignalR, which
    /// warrants a build-time diagnostic (issue #22).
    /// </summary>
    public static bool IsCancellationToken(IParameterSymbol param)
        => param.Type.OriginalDefinition.ToDisplayString() == CancellationTokenFullName;
}
