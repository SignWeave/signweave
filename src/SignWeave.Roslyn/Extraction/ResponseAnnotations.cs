using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads the response annotations MVC's ApiExplorer reads (ADR 0019): <c>[ProducesResponseType]</c>
/// (every constructor form, and the generic <c>[ProducesResponseType&lt;T&gt;]</c>) on the action and
/// on the controller and its base classes, plus <c>[ProducesErrorResponseType]</c>, and the type
/// of a <c>[Produces(typeof(T))]</c> for an untyped result. They describe
/// responses the return type can't: a <c>ProblemHttpResult</c>'s runtime status, or the
/// statuses of an untyped <c>IActionResult</c>.
/// </summary>
internal static class ResponseAnnotations
{
    private const string ProducesResponseType = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute";
    private const string ProducesResponseTypeOfT = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute<T>";
    private const string ProducesErrorResponseType = "Microsoft.AspNetCore.Mvc.ProducesErrorResponseTypeAttribute";
    private const string Produces = "Microsoft.AspNetCore.Mvc.ProducesAttribute";
    private const string ProducesOfT = "Microsoft.AspNetCore.Mvc.ProducesAttribute<T>";
    private const string ApiController = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
    private static readonly TypeId ProblemDetailsId = new("Microsoft.AspNetCore.Mvc.ProblemDetails");

    /// <summary>
    /// One <c>[ProducesResponseType]</c>: its status, its type (null without one or for
    /// <c>typeof(void)</c>), its content type, and the content types it names after that one
    /// (<c>additionalContentTypes</c>), which the arm does not take but which say how the body may
    /// be written (#334).
    /// </summary>
    internal sealed record Annotation(int StatusCode, ITypeSymbol? Type, bool ExplicitlyVoid, string? ContentType, IReadOnlyList<string>? AdditionalContentTypes = null)
    {
        /// <summary>Every content type the annotation names.</summary>
        public IEnumerable<string> ContentTypes
            => (ContentType is null ? [] : new[] { ContentType }).Concat(AdditionalContentTypes ?? []);
    }

    /// <summary>
    /// The annotated arms of <paramref name="action"/>; for a status declared on both the action
    /// and the controller, the action wins. An untyped annotation takes the declared success
    /// body — every body the return type's success arm carries — for a success status, and the
    /// default error type for an error status (ApiExplorer rules). A file type is a binary arm
    /// with the annotation's content type, else <c>binaryContentType</c> (ADR 0026).
    /// </summary>
    /// <remarks>
    /// <paramref name="untypedSuccess"/> is the placeholder arm of a result that declares no body
    /// (<c>IActionResult</c>, <c>OkObjectResult</c>), or null: an untyped success annotation of a
    /// status no other annotation types keeps the placeholder's untyped body (#321, see
    /// <see cref="KeepsUntypedBody"/>).
    /// </remarks>
    public static IReadOnlyList<RestResponse> Read(
        IMethodSymbol action,
        INamedTypeSymbol controller,
        RestResponse? declaredSuccess,
        TypeRegistry registry,
        string binaryContentType,
        RestResponse? untypedSuccess = null,
        IReadOnlyList<Annotation>? ofReturnType = null)
    {
        var annotations = Effective(action, controller, ofReturnType);
        if (annotations.Count == 0)
            return [];

        // Whether an annotation keeps the untyped body is decided by the annotations alone: what
        // a result type declares adds its body next to it and takes nothing away (#333).
        var attributes = Effective(action, controller);
        var defaultError = DefaultErrorBody(action, controller, registry);
        return annotations
            .Select(a => ToArm(a, untypedSuccess is not null && KeepsUntypedBody(a, attributes) ? untypedSuccess : declaredSuccess, defaultError, registry, binaryContentType))
            .ToList();
    }

    /// <summary>
    /// The statuses for which an annotation on the action or its controller chain, a result type
    /// of the backend's own (<paramref name="ofReturnType"/>) or an API convention
    /// (<paramref name="convention"/>) declares a body that is no framework problem
    /// (<c>ProblemDetails</c>, <c>ValidationProblemDetails</c>, <c>HttpValidationProblemDetails</c>)
    /// with the content type <c>application/problem+json</c>, as its content type or as one of
    /// the additional ones (#334). Such a body may be written with the content type of the
    /// problems the framework writes, so that content type does not tell it from them (ADR 0038,
    /// evidence 4).
    /// </summary>
    public static IReadOnlySet<int> ProblemJsonStatuses(
        IMethodSymbol action, INamedTypeSymbol controller, IReadOnlyList<Annotation> ofReturnType, IReadOnlyList<Annotation>? convention)
        => Effective(action, controller, ofReturnType).Concat(convention ?? [])
            .Where(a => a.Type is { } type && !IsFrameworkProblem(type) && a.ContentTypes.Any(IsProblemJson))
            .Select(a => a.StatusCode)
            .ToHashSet();

    /// <summary>
    /// Whether a <c>[Produces]</c> on the action or its controller chain names
    /// <c>application/problem+json</c> among its content types (#334): MVC then writes the
    /// action's objects, its error bodies included, with that content type.
    /// </summary>
    public static bool ProducesProblemJson(IMethodSymbol action, INamedTypeSymbol controller)
        => new ISymbol[] { action }.Concat(ClassChain(controller))
            .SelectMany(s => InheritedAttributes.Of(s))
            .Where(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() is Produces or ProducesOfT)
            .SelectMany(a => a.ConstructorArguments)
            .SelectMany(c => c.Kind == TypedConstantKind.Array ? c.Values : [c])
            .Select(c => c.Value)
            .OfType<string>()
            .Any(IsProblemJson);

    /// <summary>Whether a content type is <c>application/problem+json</c>, parameters aside.</summary>
    internal static bool IsProblemJson(string contentType)
        => contentType.Split(';')[0].Trim().Equals("application/problem+json", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the type is one of the problems the framework writes itself.</summary>
    internal static bool IsFrameworkProblem(ITypeSymbol type)
        => type.ToDisplayString() is "Microsoft.AspNetCore.Mvc.ProblemDetails" or "Microsoft.AspNetCore.Mvc.ValidationProblemDetails"
            or "Microsoft.AspNetCore.Http.HttpValidationProblemDetails";

    /// <summary>
    /// The success statuses whose annotation keeps the untyped body of a result that declares
    /// none (#321), in ascending order: what <c>SW2006</c> names, since their body is still untyped.
    /// </summary>
    public static IReadOnlyList<int> UntypedSuccessStatuses(IMethodSymbol action, INamedTypeSymbol controller)
    {
        var annotations = Effective(action, controller);
        return annotations.Where(a => KeepsUntypedBody(a, annotations)).Select(a => a.StatusCode).Distinct().Order().ToList();
    }

    /// <summary>
    /// Whether an annotation, on a result that declares no body, keeps the untyped body the action
    /// had without it (#321): a success status without a type, not 204 (which never has a body),
    /// and no other annotation of its status names a type or <c>typeof(void)</c>, which then says
    /// what the body is.
    /// </summary>
    internal static bool KeepsUntypedBody(Annotation a, IReadOnlyList<Annotation> annotations)
        => a is { Type: null, ExplicitlyVoid: false, StatusCode: >= 200 and < 300 and not 204 }
            && !annotations.Any(o => o.StatusCode == a.StatusCode && (o.Type is not null || o.ExplicitlyVoid));

    /// <summary>
    /// Every annotation of a status on the nearest holder that declares it: two annotations of
    /// one status are two bodies the server may write (#273), which the arms of that status
    /// merge into one arm with both (ADR 0017, ADR 0038).
    /// <paramref name="ofReturnType"/> is what the return type's own results say about themselves
    /// (#333, <see cref="OwnResultMetadata"/>). It adds to what the annotations give without it and
    /// never takes anything away: an annotation of the controller of its status stays, as the
    /// server may write either. One that says what an annotation says already adds nothing.
    /// </summary>
    private static List<Annotation> Effective(IMethodSymbol action, INamedTypeSymbol controller, IReadOnlyList<Annotation>? ofReturnType = null)
    {
        var annotations = new List<Annotation>();
        var declared = new HashSet<int>();
        foreach (var holder in new ISymbol[] { action }.Concat(ClassChain(controller)))
        {
            var own = Annotations(holder).ToList();
            annotations.AddRange(own.Where(a => !declared.Contains(a.StatusCode)));
            declared.UnionWith(own.Select(a => a.StatusCode));
        }
        foreach (var metadata in ofReturnType ?? [])
        {
            if (!annotations.Any(a => Same(a, metadata)))
                annotations.Add(metadata);
        }
        return annotations;
    }

    private static bool Same(Annotation a, Annotation b)
        => a.StatusCode == b.StatusCode && a.ExplicitlyVoid == b.ExplicitlyVoid && SymbolEqualityComparer.Default.Equals(a.Type, b.Type);

    /// <summary>
    /// The arm of one annotation (ADR 0019, decision 2): its type; no body for <c>typeof(void)</c>;
    /// without a type, the declared success body for 200 and 201, an optional one for another
    /// success status, none for 204, and the default error body for an error status. On a result
    /// that declares no body, the declared success body is the placeholder's untyped, optional
    /// one (#321).
    /// </summary>
    internal static RestResponse ToArm(Annotation a, RestResponse? declaredSuccess, TypeRef? defaultError, TypeRegistry registry, string binaryContentType)
        => a switch
        {
            { ExplicitlyVoid: true } => new RestResponse { StatusCode = a.StatusCode },
            { Type: { } type } when FileResponses.IsFile(type) => new RestResponse
            {
                StatusCode = a.StatusCode,
                Type = new BinaryRef(),
                ContentType = a.ContentType ?? binaryContentType,
            },
            { Type: { } type } => new RestResponse { StatusCode = a.StatusCode, Type = TypeRefBuilder.BuildJson(type, registry) },
            // 204 never has a body: the server writes none, and a client that expects one fails.
            { StatusCode: 204 } => new RestResponse { StatusCode = a.StatusCode },
            // 200 and 201 have the declared success body. Any other 2xx (202, 207) may come
            // without one (Accepted()), so its body is optional.
            { StatusCode: >= 200 and < 300 } => new RestResponse
            {
                StatusCode = a.StatusCode,
                BodyTypes = declaredSuccess?.BodyTypes ?? [],
                IsBodyOptional = (declaredSuccess?.IsBodyOptional ?? false) || a.StatusCode is not (200 or 201),
                IsBodyNullable = declaredSuccess?.IsBodyNullable ?? false,
                ContentType = declaredSuccess?.ContentType,
            },
            { StatusCode: >= 400 } => new RestResponse { StatusCode = a.StatusCode, Type = defaultError },
            _ => new RestResponse { StatusCode = a.StatusCode },
        };

    /// <summary>The types that success (2xx) annotations on the action or its controller chain name.</summary>
    public static IEnumerable<ITypeSymbol> SuccessTypes(IMethodSymbol action, INamedTypeSymbol controller)
        => Annotations(action).Concat(ClassChain(controller).SelectMany(Annotations))
            .Where(a => a.StatusCode is >= 200 and < 300 && a.Type is not null)
            .Select(a => a.Type!);

    /// <summary>
    /// Whether an annotation on the action or its controller chain declares a success (2xx)
    /// status, or <c>[Produces]</c> names a type for the success (#335).
    /// </summary>
    public static bool DeclaresSuccess(IMethodSymbol action, INamedTypeSymbol controller)
        => Annotations(action).Concat(ClassChain(controller).SelectMany(Annotations)).Any(a => a.StatusCode is >= 200 and < 300)
            || ProducedSuccessType(action, controller) is not null;

    /// <summary>The types that annotations on the action or its controller chain name, for whatever status.</summary>
    public static IEnumerable<ITypeSymbol> NamedTypes(IMethodSymbol action, INamedTypeSymbol controller)
        => Annotations(action).Concat(ClassChain(controller).SelectMany(Annotations))
            .Where(a => a.Type is not null)
            .Select(a => a.Type!);

    /// <summary>
    /// The first content type of <c>[Produces]</c> on the action or its controller chain, or null.
    /// </summary>
    public static string? ProducedContentType(IMethodSymbol action, INamedTypeSymbol controller)
        => new ISymbol[] { action }.Concat(ClassChain(controller))
            .SelectMany(s => InheritedAttributes.Of(s))
            .Where(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() is Produces or ProducesOfT)
            .Select(ProducesContentType)
            .FirstOrDefault(c => !string.IsNullOrEmpty(c));

    /// <summary>
    /// The type of <c>[Produces(typeof(T))]</c>, <c>[Produces("…", Type = typeof(T))]</c> or
    /// <c>[Produces&lt;T&gt;]</c> on the action, else on its controller chain (#204); null without
    /// one. It says what an untyped result writes on success and nothing else: the attribute
    /// changes neither the status nor the body the server writes, so it is no annotation that
    /// could replace what a return type declares.
    /// </summary>
    /// <remarks>
    /// Null as well when the attribute names a content type that is no JSON
    /// (<c>[Produces("text/plain", Type = typeof(string))]</c>): the body is then not what a
    /// client parses.
    /// </remarks>
    public static ITypeSymbol? ProducedSuccessType(IMethodSymbol action, INamedTypeSymbol controller)
    {
        foreach (var attribute in new ISymbol[] { action }.Concat(ClassChain(controller)).SelectMany(s => InheritedAttributes.Of(s)))
        {
            if (attribute.AttributeClass?.OriginalDefinition.ToDisplayString() is not (Produces or ProducesOfT)
                || ProducedType(attribute) is not { SpecialType: not SpecialType.System_Void } type)
            {
                continue;
            }

            var contentTypes = attribute.ConstructorArguments
                .SelectMany(argument => argument.Kind == TypedConstantKind.Array ? argument.Values.Select(v => v.Value) : [argument.Value])
                .OfType<string>()
                .ToList();
            return contentTypes.All(IsJson) ? type : null;
        }
        return null;
    }

    private static bool IsJson(string contentType)
    {
        var mediaType = contentType.Split(';')[0].Trim();
        return mediaType.EndsWith("/json", StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first content type a <c>[Produces]</c> names, or null.</summary>
    /// <summary>
    /// Every content type that <c>[Produces]</c> or <c>[ProducesResponseType]</c> names on the
    /// action or its controller chain, the additional ones included, as written (#268).
    /// </summary>
    public static IEnumerable<string> DeclaredContentTypes(IMethodSymbol action, INamedTypeSymbol controller)
        => new ISymbol[] { action }.Concat(ClassChain(controller))
            .SelectMany(s => InheritedAttributes.Of(s))
            .Where(a => a.AttributeClass?.OriginalDefinition.ToDisplayString() is Produces or ProducesOfT or ProducesResponseType or ProducesResponseTypeOfT)
            .SelectMany(a => a.ConstructorArguments)
            .SelectMany(c => c.Kind == TypedConstantKind.Array ? c.Values : [c])
            .Select(c => c.Value)
            .OfType<string>();

    private static string? ProducesContentType(AttributeData attribute)
        => attribute.ConstructorArguments.FirstOrDefault(c => c.Kind != TypedConstantKind.Array && c.Value is string).Value as string;

    /// <summary>The types the annotations name, so the type-graph walker can emit them.</summary>
    public static IEnumerable<ITypeSymbol> ReferencedTypes(IMethodSymbol action, INamedTypeSymbol controller)
    {
        // Same holders as DefaultErrorBody, including an assembly-level [ProducesErrorResponseType].
        var symbols = new ISymbol[] { action }.Concat(ClassChain(controller)).Append(controller.ContainingAssembly);
        foreach (var attribute in symbols.SelectMany(s => InheritedAttributes.Of(s)))
        {
            if (ProducedType(attribute) is { } produced && !FileResponses.IsFile(produced))
                yield return produced;
            if (attribute.AttributeClass?.ToDisplayString() == ProducesErrorResponseType
                && attribute.ConstructorArguments is [{ Value: ITypeSymbol errorType }])
            {
                yield return errorType;
            }
        }
    }

    private static IEnumerable<Annotation> Annotations(ISymbol symbol)
        => InheritedAttributes.Of(symbol).Select(FromAttribute).OfType<Annotation>();

    /// <summary>
    /// The annotation of a <c>[ProducesResponseType]</c> or <c>[ProducesResponseType&lt;T&gt;]</c>;
    /// null for any other attribute, also a class derived from them, and for one without a status.
    /// </summary>
    internal static Annotation? FromAttribute(AttributeData attribute)
    {
        if (!IsResponseType(attribute))
            return null;

        // TypedConstant.Value throws for arrays (the params content-type list), so skip them.
        var status = attribute.ConstructorArguments.FirstOrDefault(a => a.Kind != TypedConstantKind.Array && a.Value is int).Value as int?;
        if (attribute.NamedArguments.FirstOrDefault(n => n.Key == "StatusCode").Value.Value is int namedStatus)
            status = namedStatus;
        if (status is not { } statusCode)
            return null;

        var type = ProducedType(attribute);
        var explicitlyVoid = type?.SpecialType == SpecialType.System_Void;
        // The content type is the string argument after the status: (Type, int, string, params string[]).
        var contentType = attribute.ConstructorArguments
            .FirstOrDefault(a => a.Kind != TypedConstantKind.Array && a.Value is string).Value as string;
        var additional = attribute.ConstructorArguments
            .Where(a => a.Kind == TypedConstantKind.Array)
            .SelectMany(a => a.Values.Select(v => v.Value))
            .OfType<string>()
            .ToList();
        return new Annotation(statusCode, explicitlyVoid ? null : type, explicitlyVoid, contentType, additional);
    }

    /// <summary>Whether the attribute is <c>[ProducesResponseType]</c> or <c>[ProducesResponseType&lt;T&gt;]</c> itself.</summary>
    internal static bool IsResponseType(AttributeData attribute)
        => attribute.AttributeClass?.OriginalDefinition.ToDisplayString() is ProducesResponseType or ProducesResponseTypeOfT;

    private static ITypeSymbol? ProducedType(AttributeData attribute)
    {
        if (attribute.AttributeClass is not { } attributeClass)
            return null;
        if (attributeClass.OriginalDefinition.ToDisplayString() is ProducesResponseTypeOfT or ProducesOfT)
            return attributeClass.TypeArguments[0];
        if (attributeClass.ToDisplayString() is not (ProducesResponseType or Produces))
            return null;

        return attribute.NamedArguments.FirstOrDefault(n => n.Key == "Type").Value.Value as ITypeSymbol
            ?? attribute.ConstructorArguments.Where(a => a.Kind != TypedConstantKind.Array).Select(a => a.Value).OfType<ITypeSymbol>().FirstOrDefault();
    }

    /// <summary>
    /// The body of an untyped error annotation: <c>[ProducesErrorResponseType]</c> on the action,
    /// the controller chain or the assembly; otherwise <c>ProblemDetails</c> under
    /// <c>[ApiController]</c>; otherwise none.
    /// </summary>
    public static TypeRef? DefaultErrorBody(IMethodSymbol action, INamedTypeSymbol controller, TypeRegistry registry)
    {
        var holders = new ISymbol[] { action }.Concat(ClassChain(controller)).Append(controller.ContainingAssembly);
        foreach (var attribute in holders.SelectMany(h => InheritedAttributes.Of(h)))
        {
            if (attribute.AttributeClass?.ToDisplayString() == ProducesErrorResponseType
                && attribute.ConstructorArguments is [{ Value: ITypeSymbol errorType }])
            {
                return Untyped(TypeRefBuilder.BuildJson(errorType, registry));
            }
        }

        var isApiController = ClassChain(controller).Cast<ISymbol>().Append(controller.ContainingAssembly)
            .SelectMany(s => s.GetAttributes())
            .Any(a => a.AttributeClass?.ToDisplayString() == ApiController);
        return isApiController ? Untyped(registry.Problem(new NamedTypeRef { Target = ProblemDetailsId })) : null;

        // Noted, so that the validation arm does not join it (#358).
        TypeRef Untyped(TypeRef body)
        {
            registry.UntypedErrorBodies.Add(body);
            return body;
        }
    }

    private static IEnumerable<INamedTypeSymbol> ClassChain(INamedTypeSymbol controller)
    {
        for (var current = controller; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            yield return current;
    }
}
