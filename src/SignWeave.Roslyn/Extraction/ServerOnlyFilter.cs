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
    /// concrete class is a service by its registration: <see cref="IsRegisteredService"/>.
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
        // Collections, and the form types, which are a request's form (ADR 0026): of the
        // interfaces of that namespace MVC binds these three from the request, and no other
        // (RegisteredServiceBindingTests). IHttpContextAccessor is a service.
        if (ns.StartsWith("System.Collections", StringComparison.Ordinal)
            || (ns == "Microsoft.AspNetCore.Http" && type.Name is "IFormFile" or "IFormFileCollection" or "IFormCollection"))
        {
            return false;
        }

        if (type.GetAttributes().Any(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() is { } name
                && (name == JsonPolymorphic || name.StartsWith(JsonDerivedType, StringComparison.Ordinal))))
        {
            return false;
        }

        return !InheritedAttributes.Of(param).Any(a => a.AttributeClass is { } c && c.AllInterfaces.Any(i => i.ToDisplayString() == BindingSource));
    }

    /// <summary>
    /// True when an action's parameter is a service of a concrete type that the container
    /// injects (#229): the controller has <c>[ApiController]</c>, the parameter names no source,
    /// its type is one MVC calls complex, and the source registers that type as a service
    /// (<see cref="Analysis.ServiceRegistrationDetector"/>). That is what the framework asks
    /// before it takes such a parameter for the body (<c>RegisteredServiceBindingTests</c>).
    /// </summary>
    /// <param name="param">The action's parameter.</param>
    /// <param name="isApiController">Whether <c>[ApiController]</c> applies to the controller.</param>
    /// <param name="services">The registrations of the backend.</param>
    /// <param name="doubt">
    /// Set when the parameter is no service by this rule, but something says it may be meant as
    /// one: why it stays a parameter of the request. Null otherwise.
    /// </param>
    /// <param name="couldBeBody">
    /// For a parameter that is a service: whether a request could supply its type as well (a
    /// constructor without parameters and members a request can set). Where the operation then
    /// has no body, the injection is reported, so that a wrong registration is seen.
    /// </param>
    public static bool IsRegisteredService(
        IParameterSymbol param, bool isApiController, Analysis.ServiceRegistrations services, out string? doubt, out bool couldBeBody)
    {
        couldBeBody = false;
        const string BindingSource = "Microsoft.AspNetCore.Mvc.ModelBinding.IBindingSourceMetadata";
        const string ModelBinder = "Microsoft.AspNetCore.Mvc.ModelBinderAttribute";
        const string Mark = "If the container injects it, mark the parameter [FromServices]; if a request supplies it, name its source ([FromBody], [FromQuery]).";

        doubt = null;
        if (param.Type is not INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } type
            || !ComplexTypes.IsComplex(type)
            || InheritedAttributes.Of(param).Any(a => a.AttributeClass is { } c
                && (c.ToDisplayString() == ModelBinder || c.AllInterfaces.Any(i => i.ToDisplayString() == BindingSource))))
        {
            return false;
        }

        var name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        if (services.IsRegistered(type))
        {
            if (isApiController && services.Implicit == Analysis.ImplicitServiceInjection.Enabled)
            {
                couldBeBody = LooksLikeData(type);
                return true;
            }

            doubt = !isApiController
                ? $"'{param.Name}' ({name}) is registered as a service, but its controller has no [ApiController]: only there the framework injects a service that names no source. "
                  + $"Here it binds a new object from the request, so the parameter stays a parameter of the client method. {Mark}"
                : $"'{param.Name}' ({name}) is registered as a service, but ApiBehaviorOptions.DisableImplicitFromServicesParameters is set"
                  + (services.Implicit == Analysis.ImplicitServiceInjection.Unknown ? " to a value that is no constant, so whether the framework injects it is not known. " : ", so the framework does not inject it without an attribute. ")
                  + $"The parameter stays a parameter of the client method. {Mark}";
            return false;
        }

        if (!isApiController)
            return false;

        if (services.RegisteredOtherwise(type) is { } how)
        {
            doubt = $"'{param.Name}' ({name}) is registered {how}, not as a service of its own type, so the framework does not inject it here: it reads it from the request body. "
                + $"The parameter stays a parameter of the client method. {Mark}";
        }
        else if (LooksLikeService(type) is { } why)
        {
            doubt = $"'{param.Name}' ({name}) looks like a service: {why}. No registration of the type was found in the source "
                + "(AddScoped<T>(), AddDbContext<T>() and the like; a registration by a package's own method or by assembly scanning is not read), "
                + $"so the parameter stays a parameter of the client method, as the framework reads it from the request body when the type is not registered. {Mark}";
        }
        return false;
    }

    /// <summary>
    /// True when SignalR takes a hub method's parameter from the container although it has no
    /// attribute (#252): its type is registered as a service, and <c>HubOptions</c> leave the
    /// implicit injection on for the hub (<c>HubServiceParameterTests</c> asks a hosted hub).
    /// Unlike MVC, SignalR asks this of every parameter type, a class or not, with or without
    /// <c>[ApiController]</c>, and it asks the container only: an interface that is not
    /// registered is an argument, for which a caller can pass null.
    /// </summary>
    /// <param name="param">The hub method's parameter.</param>
    /// <param name="hub">The hub whose method it is, whose own options may set the switch.</param>
    /// <param name="services">The registrations of the backend.</param>
    /// <param name="doubt">
    /// Set when the parameter stays an argument although something says it may be meant as a
    /// service: why. Null otherwise.
    /// </param>
    public static bool IsHubService(IParameterSymbol param, INamedTypeSymbol hub, Analysis.ServiceRegistrations services, out string? doubt)
    {
        const string Mark = "If the container injects it, mark the parameter [FromServices]; if the caller sends it, give it a type of its own.";

        doubt = null;
        if (param.Type is not INamedTypeSymbol type)
            return false;

        var name = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        // The hub's own options win over those of every hub (AddHubOptions<THub>).
        var injection = services.HubImplicitFor(hub);
        if (services.IsRegistered(type))
        {
            if (injection == Analysis.ImplicitServiceInjection.Enabled)
                return true;

            doubt = $"'{param.Name}' ({name}) is registered as a service, but HubOptions.DisableImplicitFromServicesParameters is set for {hub.Name}"
                + (injection == Analysis.ImplicitServiceInjection.Unknown ? " to a value that is no constant, so whether SignalR injects it is not known. " : ", so SignalR does not inject it without an attribute. ")
                + $"The parameter stays an argument of the client method. {Mark}";
            return false;
        }

        // SignalR injects what the container resolves, and nothing else: a type that is not found
        // registered is an argument, an interface too (a caller can pass null). Where some
        // registrations are not read, it may be one all the same.
        if (type.TypeKind == TypeKind.Interface || type.IsAbstract)
        {
            if (services.Unread.Count > 0 && injection != Analysis.ImplicitServiceInjection.Disabled)
            {
                doubt = $"'{param.Name}' ({name}) is no type the source registers, but the backend registers services in a way that is not read "
                    + $"({string.Join(", ", services.Unread)}), so SignalR may inject it. The parameter stays an argument of the client method. {Mark}";
            }
            return false;
        }

        if (type.TypeKind != TypeKind.Class)
            return false;

        if (services.RegisteredOtherwise(type) is { } how)
        {
            doubt = $"'{param.Name}' ({name}) is registered {how}, not as a service of its own type, so SignalR does not inject it: the caller sends it as an argument. "
                + $"The parameter stays an argument of the client method. {Mark}";
        }
        else if (ComplexTypes.IsComplex(type) && LooksLikeService(type) is { } why)
        {
            doubt = $"'{param.Name}' ({name}) looks like a service: {why}. No registration of the type was found in the source "
                + "(AddScoped<T>(), AddDbContext<T>() and the like; a registration by a package's own method or by assembly scanning is not read), "
                + $"so the parameter stays an argument of the client method, as SignalR reads it from the invocation when the type is not registered. {Mark}";
        }
        return false;
    }

    /// <summary>
    /// Whether a request could supply the type: a class of the backend's source that is no
    /// <c>DbContext</c>, with a public constructor without parameters and a public member a
    /// request can set.
    /// </summary>
    private static bool LooksLikeData(INamedTypeSymbol type)
    {
        // A type of the framework or of a package (HttpClient) is nobody's request body.
        if (type.DeclaringSyntaxReferences.Length == 0)
            return false;

        for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            if (current.ToDisplayString() == "Microsoft.EntityFrameworkCore.DbContext")
                return false;
        }

        if (!type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0))
            return false;

        for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            if (current.GetMembers().OfType<IPropertySymbol>().Any(p => p is { IsStatic: false, DeclaredAccessibility: Accessibility.Public, SetMethod.DeclaredAccessibility: Accessibility.Public }))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Why a concrete class that is not registered looks like a service all the same; null when
    /// nothing says so. Deliberately narrow: a <c>DbContext</c>, and a class the serializer
    /// cannot create, because a parameter of its constructors is no member of it.
    /// </summary>
    private static string? LooksLikeService(INamedTypeSymbol type)
    {
        const string DbContext = "Microsoft.EntityFrameworkCore.DbContext";
        const string JsonConverter = "System.Text.Json.Serialization.JsonConverterAttribute";

        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == DbContext)
                return "it derives from DbContext";
        }

        if (type.IsRecord || type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == JsonConverter))
            return null;

        var constructors = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToList();
        if (constructors.Count == 0 || constructors.Any(c => c.Parameters.Length == 0))
            return null;

        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            foreach (var member in current.GetMembers().Where(m => m is IPropertySymbol or IFieldSymbol && m.DeclaredAccessibility == Accessibility.Public && !m.IsStatic))
                members.Add(member.Name);
        }

        string? unmatched = null;
        foreach (var constructor in constructors)
        {
            var parameter = constructor.Parameters.FirstOrDefault(p => !members.Contains(p.Name));
            if (parameter is null)
                return null;
            unmatched ??= parameter.Name;
        }
        return $"neither the serializer nor model binding can create it, since the constructor parameter '{unmatched}' is no property of it";
    }

    /// <summary>
    /// True when the parameter is a <see cref="System.Threading.CancellationToken"/>.
    /// On a hub method that does not return a stream it is not injected by SignalR, which
    /// warrants a build-time diagnostic (issue #22).
    /// </summary>
    public static bool IsCancellationToken(IParameterSymbol param)
        => param.Type.OriginalDefinition.ToDisplayString() == CancellationTokenFullName;
}
