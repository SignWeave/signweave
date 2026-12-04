using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The API convention that declares an action's responses (#307), found the way ASP.NET Core
/// finds it (<c>ApiConventionApplicationModelConvention</c>, <c>ApiConventionResult</c>,
/// <c>ApiConventionMatcher</c>, <c>ApiResponseTypeProvider</c>):
/// <list type="bullet">
///   <item>only for an action of an <c>[ApiController]</c>;</item>
///   <item>only where neither the action, a method it overrides, its controller, a base class nor
///   MVC's global filters have response metadata: an attribute that implements
///   <c>IApiResponseMetadataProvider</c>, except a <c>[Produces]</c> without a type;</item>
///   <item><c>[ApiConventionMethod]</c> on the action, or a method it overrides, names the method,
///   whatever the action's name and parameters;</item>
///   <item>otherwise the convention types of <c>[ApiConventionType]</c> on the controller and its
///   base classes, nearest class first and in the order they are written, or where none of them
///   has one, those on the controller's assembly. The first public static method of the first type
///   whose name and parameters match the action is the convention method.</item>
/// </list>
/// The statuses are the convention method's <c>[ProducesResponseType]</c> attributes.
/// <c>[ProducesDefaultResponseType]</c> declares no status and gives no arm.
/// </summary>
internal static class ApiConventions
{
    private const string ApiConventionMethod = "Microsoft.AspNetCore.Mvc.ApiConventionMethodAttribute";
    private const string ApiConventionType = "Microsoft.AspNetCore.Mvc.ApiConventionTypeAttribute";
    private const string NameMatch = "Microsoft.AspNetCore.Mvc.ApiExplorer.ApiConventionNameMatchAttribute";
    private const string TypeMatch = "Microsoft.AspNetCore.Mvc.ApiExplorer.ApiConventionTypeMatchAttribute";
    private const string ResponseMetadataProvider = "Microsoft.AspNetCore.Mvc.ApiExplorer.IApiResponseMetadataProvider";
    private const string Produces = "Microsoft.AspNetCore.Mvc.ProducesAttribute";
    private const string ProducesResponseType = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute";

    /// <summary>The convention that applies to an action.</summary>
    /// <param name="Method">The convention method, e.g. <c>DefaultApiConventions.Post</c>; null where it cannot be read.</param>
    /// <param name="Statuses">The statuses the method declares, as annotations.</param>
    /// <param name="Unreadable">
    /// Why the convention cannot be read in full, e.g. a convention type that cannot be resolved;
    /// null where it can. The statuses are then those that could be read, and may be fewer than
    /// the framework's.
    /// </param>
    internal sealed record Convention(string? Method, IReadOnlyList<ResponseAnnotations.Annotation> Statuses, string? Unreadable);

    /// <summary>The convention that applies to <paramref name="action"/>, or null where none does.</summary>
    /// <param name="action">The action.</param>
    /// <param name="controller">The controller the action is an action of.</param>
    /// <param name="isApiController">Whether the controller is an <c>[ApiController]</c>.</param>
    /// <param name="responseMetadataFilters">Whether MVC's global filters hold response metadata.</param>
    public static Convention? Of(IMethodSymbol action, INamedTypeSymbol controller, bool isApiController, bool responseMetadataFilters)
    {
        if (!isApiController || responseMetadataFilters || HasResponseMetadata(action, controller))
            return null;

        if (InheritedAttributes.Of(action).FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ApiConventionMethod) is { } named)
        {
            if (named.ConstructorArguments is not [{ Value: INamedTypeSymbol { TypeKind: not TypeKind.Error } type }, { Value: string name }])
                return new Convention(null, [], "the convention method that [ApiConventionMethod] names cannot be resolved");
            // The framework refuses to start unless exactly one public static method has the name.
            return ConventionMethods(type).Where(m => m.Name == name).ToList() is [var only] ? Read(only) : null;
        }

        foreach (var attribute in ConventionTypeAttributes(controller))
        {
            if (attribute.ConstructorArguments is not [{ Value: INamedTypeSymbol { TypeKind: not TypeKind.Error } type }])
                return new Convention(null, [], "a convention type of [ApiConventionType] cannot be resolved");
            if (ConventionMethods(type).FirstOrDefault(m => IsMatch(action, m)) is { } method)
                return Read(method);
        }
        return null;
    }

    /// <summary>
    /// The arms of the convention's statuses. They are read as annotations of the action are
    /// (ADR 0019, decision 2), with what ApiExplorer does for a convention where that differs:
    /// <list type="bullet">
    ///   <item>200 and 201 with <c>typeof(void)</c> have the body the return type declares for its
    ///   success, as without a type: ApiExplorer gives them the return type.</item>
    ///   <item>400 without a type has the <c>ValidationProblemDetails</c> of the automatic
    ///   validation where that applies to the action and nothing names another error type: the
    ///   framework writes it, with its <c>errors</c>.</item>
    /// </list>
    /// </summary>
    /// <param name="convention">The convention.</param>
    /// <param name="success">The success arm the return type declares; null for an untyped result.</param>
    /// <param name="defaultError">The body of an untyped error status.</param>
    /// <param name="validationError">The body of the automatic validation's 400 where it applies and is the default error's; else null.</param>
    /// <param name="registry">The type registry.</param>
    /// <param name="binaryContentType">The content type of a file.</param>
    public static IReadOnlyList<RestResponse> Arms(
        Convention convention, RestResponse? success, TypeRef? defaultError, TypeRef? validationError, TypeRegistry registry, string binaryContentType)
        => convention.Statuses
            .Select(s => s is { Type: null, StatusCode: 200 or 201 } ? s with { ExplicitlyVoid = false } : s)
            .Select(s => ResponseAnnotations.ToArm(
                s, success, s is { Type: null, ExplicitlyVoid: false, StatusCode: 400 } && validationError is not null ? validationError : defaultError, registry, binaryContentType))
            .ToList();

    /// <summary>
    /// The types the statuses of the convention that applies to the action name, so the type-graph
    /// walker can reach them. A type no arm uses is not emitted (an untyped result takes no arm).
    /// </summary>
    public static IEnumerable<ITypeSymbol> ReferencedTypes(IMethodSymbol action, INamedTypeSymbol controller, bool isApiController, bool responseMetadataFilters)
        => Of(action, controller, isApiController, responseMetadataFilters)?.Statuses
            .Select(s => s.Type)
            .OfType<ITypeSymbol>()
            .Where(t => !FileResponses.IsFile(t)) ?? [];

    private static Convention Read(IMethodSymbol method)
    {
        var name = $"{method.ContainingType.Name}.{method.Name}";
        var statuses = new List<ResponseAnnotations.Annotation>();
        string? unreadable = null;
        // The framework reads them with inherit: false, and a static method overrides nothing.
        foreach (var attribute in method.GetAttributes())
        {
            if (ResponseAnnotations.FromAttribute(attribute) is { } status)
            {
                statuses.Add(status);
                continue;
            }

            // A class derived from [ProducesResponseType] sets its status in its constructor, which is not read.
            if (!ResponseAnnotations.IsResponseType(attribute) && DerivesFrom(attribute.AttributeClass, ProducesResponseType))
                unreadable ??= $"{name} has [{attribute.AttributeClass!.Name}], a class derived from ProducesResponseTypeAttribute, whose status SignWeave cannot read";
        }
        return new Convention(name, statuses, unreadable);
    }

    /// <summary>
    /// The <c>[ApiConventionType]</c> attributes that apply: those of the controller and its base
    /// classes, nearest first, as <c>GetCustomAttributes(inherit: true)</c> lists them; where there
    /// are none, those of the controller's assembly.
    /// </summary>
    private static IReadOnlyList<AttributeData> ConventionTypeAttributes(INamedTypeSymbol controller)
    {
        var attributes = new List<AttributeData>();
        for (var type = controller; type is not null; type = type.BaseType)
            attributes.AddRange(type.GetAttributes().Where(IsConventionType));
        return attributes.Count > 0 ? attributes : controller.ContainingAssembly.GetAttributes().Where(IsConventionType).ToList();

        static bool IsConventionType(AttributeData a) => a.AttributeClass?.ToDisplayString() == ApiConventionType;
    }

    /// <summary>The public static methods a convention type declares, in the order of its declaration, as reflection lists them.</summary>
    private static IEnumerable<IMethodSymbol> ConventionMethods(INamedTypeSymbol type)
        => type.GetMembers().OfType<IMethodSymbol>()
            .Where(m => m is { MethodKind: MethodKind.Ordinary, IsStatic: true, DeclaredAccessibility: Accessibility.Public });

    /// <summary>
    /// Whether the action matches the convention method (<c>ApiConventionMatcher.IsMatch</c>): its
    /// name by the method's <c>[ApiConventionNameMatch]</c>, exact by default; each parameter by
    /// position, its name by the convention parameter's <c>[ApiConventionNameMatch]</c> (exact by
    /// default) and its type by its <c>[ApiConventionTypeMatch]</c> (assignable to the convention
    /// parameter's type by default). A <c>params</c> array matches every parameter from its
    /// position on; otherwise both have as many parameters.
    /// </summary>
    private static bool IsMatch(IMethodSymbol action, IMethodSymbol convention)
    {
        if (!IsNameMatch(action.Name, convention.Name, Behavior(convention, NameMatch) ?? "Exact"))
            return false;

        for (var i = 0; i < convention.Parameters.Length; i++)
        {
            var parameter = convention.Parameters[i];
            if (parameter is { IsParams: true, Type: IArrayTypeSymbol })
                return true;
            if (action.Parameters.Length <= i)
                return false;

            var typeMatches = (Behavior(parameter, TypeMatch) ?? "AssignableFrom") switch
            {
                "Any" => true,
                "AssignableFrom" => IsAssignable(parameter.Type, action.Parameters[i].Type),
                _ => false,
            };
            if (!typeMatches || !IsNameMatch(action.Parameters[i].Name, parameter.Name, Behavior(parameter, NameMatch) ?? "Exact"))
                return false;
        }
        return action.Parameters.Length == convention.Parameters.Length;
    }

    /// <summary>The name of the enum member that a match attribute on the symbol names, e.g. <c>Prefix</c>; null without one.</summary>
    private static string? Behavior(ISymbol symbol, string attributeName)
    {
        var attribute = symbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == attributeName);
        if (attribute?.ConstructorArguments is not [{ Type: INamedTypeSymbol { TypeKind: TypeKind.Enum } behavior, Value: { } value }])
            return null;
        return behavior.GetMembers().OfType<IFieldSymbol>().FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, value))?.Name ?? "";
    }

    /// <summary><c>ApiConventionMatcher.IsNameMatch</c>.</summary>
    private static bool IsNameMatch(string name, string conventionName, string behavior)
    {
        switch (behavior)
        {
            case "Any":
                return true;
            case "Exact":
                return string.Equals(name, conventionName, StringComparison.Ordinal);
            case "Prefix":
                // "PostItem" for "Post": what follows the prefix starts with a capital.
                if (name.Length < conventionName.Length)
                    return false;
                if (name.Length == conventionName.Length)
                    return string.Equals(name, conventionName, StringComparison.Ordinal);
                return name.StartsWith(conventionName, StringComparison.Ordinal) && char.IsUpper(name[conventionName.Length]);
            case "Suffix":
                // "itemId" for "id": a lower-case letter, then the suffix with a capital first letter.
                if (name.Length < conventionName.Length)
                    return false;
                if (name.Length == conventionName.Length)
                    return string.Equals(name, conventionName, StringComparison.Ordinal);
                var index = name.Length - conventionName.Length - 1;
                if (!char.IsLower(name[index]))
                    return false;
                index++;
                if (name[index] != char.ToUpperInvariant(conventionName[0]))
                    return false;
                index++;
                return string.CompareOrdinal(name, index, conventionName, 1, conventionName.Length - 1) == 0;
            default:
                return false;
        }
    }

    /// <summary>
    /// <c>Type.IsAssignableFrom</c> read from the symbols: the same type, <c>object</c>, a base
    /// class or an interface (with the variance of a generic one), the nullable form of a value
    /// type, and an array of a reference type that is assignable.
    /// </summary>
    private static bool IsAssignable(ITypeSymbol target, ITypeSymbol source)
    {
        if (source is IDynamicTypeSymbol)
            return target.SpecialType == SpecialType.System_Object || target is IDynamicTypeSymbol;
        if (SymbolEqualityComparer.Default.Equals(target, source))
            return true;
        if (target is IPointerTypeSymbol or IFunctionPointerTypeSymbol || source is IPointerTypeSymbol or IFunctionPointerTypeSymbol)
            return false;
        if (target.SpecialType == SpecialType.System_Object || target is IDynamicTypeSymbol)
            return true;
        if (target is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] })
            return SymbolEqualityComparer.Default.Equals(underlying, source);
        if (target is IArrayTypeSymbol targetArray && source is IArrayTypeSymbol sourceArray)
        {
            return targetArray.Rank == sourceArray.Rank
                && sourceArray.ElementType.IsReferenceType
                && IsAssignable(targetArray.ElementType, sourceArray.ElementType);
        }

        for (var type = source.BaseType; type is not null; type = type.BaseType)
        {
            if (IsVariantOf(target, type))
                return true;
        }
        return source.AllInterfaces.Any(i => IsVariantOf(target, i));
    }

    /// <summary>Whether <paramref name="candidate"/> is <paramref name="target"/>, or converts to it by the variance of its type parameters.</summary>
    private static bool IsVariantOf(ITypeSymbol target, INamedTypeSymbol candidate)
    {
        if (SymbolEqualityComparer.Default.Equals(target, candidate))
            return true;
        if (target is not INamedTypeSymbol { IsGenericType: true } named
            || !SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, candidate.OriginalDefinition))
        {
            return false;
        }

        for (var i = 0; i < named.TypeArguments.Length; i++)
        {
            var (to, from) = (named.TypeArguments[i], candidate.TypeArguments[i]);
            var fits = SymbolEqualityComparer.Default.Equals(to, from) || named.OriginalDefinition.TypeParameters[i].Variance switch
            {
                VarianceKind.Out => from.IsReferenceType && IsAssignable(to, from),
                VarianceKind.In => to.IsReferenceType && IsAssignable(from, to),
                _ => false,
            };
            if (!fits)
                return false;
        }
        return true;
    }

    /// <summary>
    /// Whether the action has response metadata of its own, which switches conventions off: an
    /// attribute implementing <c>IApiResponseMetadataProvider</c> on the action, a method it
    /// overrides, its controller or a base class, except a <c>[Produces]</c> (or a class derived
    /// from it) without a type.
    /// </summary>
    private static bool HasResponseMetadata(IMethodSymbol action, INamedTypeSymbol controller)
    {
        // The framework reads an action's attributes with those of the methods it overrides.
        var methodAttributes = new List<AttributeData>();
        for (IMethodSymbol? m = action; m is not null; m = m.OverriddenMethod)
            methodAttributes.AddRange(m.GetAttributes());
        if (methodAttributes.Any(IsResponseMetadata))
            return true;

        for (var type = controller; type is not null; type = type.BaseType)
        {
            if (type.GetAttributes().Any(IsResponseMetadata))
                return true;
        }
        return false;
    }

    private static bool IsResponseMetadata(AttributeData attribute)
        => attribute.AttributeClass is { } type
            && type.AllInterfaces.Any(i => i.ToDisplayString() == ResponseMetadataProvider)
            && (!DerivesFrom(type, Produces)
                || attribute.ConstructorArguments.Any(c => c.Kind == TypedConstantKind.Type)
                || attribute.NamedArguments.Any(n => n.Key == "Type" && n.Value.Value is not null)
                || type.IsGenericType);

    private static bool DerivesFrom(INamedTypeSymbol? type, string name)
    {
        for (var t = type; t is not null; t = t.BaseType)
        {
            if (t.ToDisplayString() == name)
                return true;
        }
        return false;
    }
}
