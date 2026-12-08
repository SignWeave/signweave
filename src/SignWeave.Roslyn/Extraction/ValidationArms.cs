using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The 400 arm of <c>[ApiController]</c>'s automatic model validation (ADR 0035): MVC answers a
/// request that model binding refuses with status 400 and a <c>ValidationProblemDetails</c>,
/// before the action runs. No return type and no annotation shows it, so it is a derived arm.
/// </summary>
internal static class ValidationArms
{
    private const string ValidationAttribute = "System.ComponentModel.DataAnnotations.ValidationAttribute";
    private const string BindRequiredAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindRequiredAttribute";

    private const string ValidatableObject = "System.ComponentModel.DataAnnotations.IValidatableObject";

    /// <summary>
    /// Whether a parameter that is read from the route, the query or a header gives its
    /// operation the validation arm (a body and a form always do).
    /// </summary>
    /// <remarks>
    /// What the framework answers with its automatic 400 was established against a hosted
    /// backend (<c>ModelValidationResponseTests</c>). <paramref name="mode"/> says how much of
    /// it is an arm (ADR 0035):
    /// <list type="bullet">
    ///   <item><c>validation</c>: what is validated. A validation attribute or
    ///   <c>[BindRequired]</c> on the parameter, a type that validates itself
    ///   (<c>IValidatableObject</c>), a query object, and a text (<c>string</c>) from the query
    ///   or a header that may not be null and has no default value: the framework requires it
    ///   and refuses a missing, an empty and a blank one. Not a value that is only converted
    ///   from text (a number, a flag, an enum, a <c>Guid</c>, a date), and not a text of the
    ///   route: a caller that gets those wrong has a bug, for which an exception fits.</item>
    ///   <item><c>all</c>: everything that can be refused. Also what is converted from text,
    ///   and a required text of the route, except a route value behind a constraint that only
    ///   lets through what the parameter's type holds (<c>{id:int}</c> for an <c>int</c>): there
    ///   the route does not match, which is a 404. Never a nullable or defaulted text, or a
    ///   collection of texts.</item>
    /// </list>
    /// </remarks>
    /// <param name="parameter">The action's parameter.</param>
    /// <param name="location">Where it is read from.</param>
    /// <param name="placeholder">The route placeholder its value comes from; null for the query and a header.</param>
    /// <param name="isQueryObject">Whether it is an object that is read from the query member by member.</param>
    /// <param name="mode"><c>validation</c> or <c>all</c>.</param>
    public static bool CanBeRefused(
        IParameterSymbol parameter, RestParameterLocation location, RoutePart? placeholder, bool isQueryObject, InvalidModelStateResponse mode)
    {
        if (mode == InvalidModelStateResponse.None)
            return false;

        if (InheritedAttributes.Of(parameter).Any(a => Derives(a.AttributeClass, ValidationAttribute) || Derives(a.AttributeClass, BindRequiredAttribute)))
            return true;

        var type = parameter.Type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] }
            ? underlying
            : parameter.Type;

        if (isQueryObject || type.AllInterfaces.Any(i => i.ToDisplayString() == ValidatableObject))
            return true;

        if (type.SpecialType == SpecialType.System_String)
        {
            return parameter.NullableAnnotation == NullableAnnotation.NotAnnotated
                && !parameter.HasExplicitDefaultValue
                && (mode == InvalidModelStateResponse.All || location != RestParameterLocation.Path);
        }

        // From here on: values that are converted from text.
        if (mode != InvalidModelStateResponse.All || ElementType(type) is { SpecialType: SpecialType.System_String })
            return false;

        var constraints = placeholder?.Constraints ?? [];
        var holdsWhatPasses = constraints.Any(c => ConstraintType(c) is { } special && special == type.SpecialType)
            || (type.ToDisplayString() == "System.Guid" && constraints.Contains("guid", StringComparer.OrdinalIgnoreCase));
        return !holdsWhatPasses;
    }

    /// <summary>
    /// Adds the validation arm to an operation's arms, which are still to be merged by status.
    /// <list type="bullet">
    ///   <item>No other arm for 400: the arm is added.</item>
    ///   <item>An arm of the action for 400 without a body shares the status: the merge gives
    ///   one arm whose <c>ValidationProblemDetails</c> body is optional (ADR 0017).</item>
    ///   <item>An arm for 400 with a validation problem (<c>ValidationProblem</c>,
    ///   <c>BadRequest&lt;ValidationProblemDetails&gt;</c>), or with nothing but the framework's
    ///   <c>ProblemDetails</c> of an annotation without a type or of the client error mapping
    ///   (<c>BadRequestResult</c>), describes the framework's response as well: it stays as
    ///   declared.</item>
    ///   <item>A plain <c>ProblemDetails</c> that is declared (a global arm, an annotation with the
    ///   type, <c>BadRequest&lt;ProblemDetails&gt;</c>) is another answer: the arm has it and the
    ///   <c>ValidationProblemDetails</c>, a pair a client tells apart only by a discriminator the
    ///   backend writes (<see cref="BodyForms"/>, #358).</item>
    ///   <item>Any other arm for 400, the action's own with another body
    ///   (<c>BadRequest&lt;string&gt;</c>), a global one (ADR 0032), or the two joined (#261): the
    ///   server answers 400 with those bodies or with the <c>ValidationProblemDetails</c>, so the
    ///   arm has them all. They are combined here and not by the merge, so that <c>SW2004</c> does
    ///   not report what nobody wrote by mistake.</item>
    /// </list>
    /// </summary>
    /// <param name="arms">The operation's arms: its own, the derived and the global ones.</param>
    /// <param name="registry">Notes that the framework writes the validation body as problem JSON (#269).</param>
    public static IReadOnlyList<RestResponse> Add(IReadOnlyList<RestResponse> arms, TypeRegistry registry)
    {
        var validation = new RestResponse
        {
            StatusCode = 400,
            Type = registry.Problem(new NamedTypeRef { Target = WellKnownTypes.ValidationProblemDetailsId }),
            ContentType = "application/problem+json",
        };

        // The action's own arm was joined with a global one (GlobalArms), but several annotations
        // of one status are still arms of their own (#273), merged later: the decision is taken on
        // the bodies of every arm for 400, so that their order changes nothing (#358).
        var declaredArms = arms.Where(a => a.StatusCode == 400 && a.BodyTypes.Count > 0).ToList();
        if (declaredArms.Count == 0)
            return [.. arms, validation];
        var declared = declaredArms[0];
        var bodies = declaredArms.SelectMany(a => a.BodyTypes).ToList();

        // A validation problem, or the framework's own problem of an error status declared without
        // a type or of the client error mapping, describes the framework's response as well. A
        // plain ProblemDetails somebody declares (a global arm, an annotation, a result type) is
        // the other answer of the pair (#358): the arm has both.
        if (bodies.All(IsProblemDetails)
            && (bodies.Any(IsValidationProblem)
                || bodies.All(b => registry.UntypedErrorBodies.Contains(b) || registry.ProblemJson.Contains(b))))
        {
            return arms;
        }

        return arms
            .Select(arm => !ReferenceEquals(arm, declared)
                ? arm
                : new RestResponse
                {
                    StatusCode = 400,
                    BodyTypes = [.. arm.BodyTypes, .. validation.BodyTypes],
                    IsBodyOptional = arm.IsBodyOptional,
                    ContentType = arm.ContentType ?? validation.ContentType,
                })
            .ToList();
    }

    /// <summary><c>ProblemDetails</c>, <c>HttpValidationProblemDetails</c> or <c>ValidationProblemDetails</c> itself.</summary>
    private static bool IsProblemDetails(TypeRef body)
        => body is NamedTypeRef { TypeArguments.Count: 0 } named
            && (named.Target == WellKnownTypes.ProblemDetailsId
                || named.Target == WellKnownTypes.HttpValidationProblemDetailsId
                || named.Target == WellKnownTypes.ValidationProblemDetailsId);

    /// <summary><c>HttpValidationProblemDetails</c> or <c>ValidationProblemDetails</c> itself.</summary>
    private static bool IsValidationProblem(TypeRef body)
        => body is NamedTypeRef { TypeArguments.Count: 0 } named
            && (named.Target == WellKnownTypes.HttpValidationProblemDetailsId || named.Target == WellKnownTypes.ValidationProblemDetailsId);

    /// <summary>The type a route constraint lets through and nothing else of; null for any other constraint.</summary>
    private static SpecialType? ConstraintType(string constraint) => constraint.ToLowerInvariant() switch
    {
        "int" => SpecialType.System_Int32,
        "long" => SpecialType.System_Int64,
        "bool" => SpecialType.System_Boolean,
        "decimal" => SpecialType.System_Decimal,
        "double" => SpecialType.System_Double,
        "float" => SpecialType.System_Single,
        "datetime" => SpecialType.System_DateTime,
        _ => null,
    };

    /// <summary>The element type of an array or of a generic collection; null for any other type.</summary>
    private static ITypeSymbol? ElementType(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol { IsGenericType: true, TypeArguments: [var element] } named
            when named.AllInterfaces.Append(named).Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) => element,
        _ => null,
    };

    private static bool Derives(INamedTypeSymbol? type, string baseName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == baseName)
                return true;
        }
        return false;
    }
}
