using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// The framework's problem types every client provides (ADR 0016): <c>ProblemDetails</c>,
/// <c>HttpValidationProblemDetails</c> and <c>ValidationProblemDetails</c>.
/// </summary>
/// <remarks>
/// A .NET client has no "absent": a member the server leaves out arrives as null. A reference
/// member of one of these types that the server may leave out, and that is neither required nor
/// nullable (<c>errors</c> where a validation problem may arrive without it, #343), is therefore
/// nullable in the record. Only these types: a member of the backend's own type keeps the
/// nullability its source gives it.
/// </remarks>
internal static class FrameworkProblems
{
    private static readonly HashSet<string> Ids = new(StringComparer.Ordinal)
    {
        "Microsoft.AspNetCore.Mvc.ProblemDetails",
        "Microsoft.AspNetCore.Http.HttpValidationProblemDetails",
        "Microsoft.AspNetCore.Mvc.ValidationProblemDetails",
    };

    /// <summary>The model, with the members of the framework's problem types the server may leave out nullable.</summary>
    public static Model WithOmittedMembersNullable(Model model)
    {
        if (!model.Types.Any(t => t is RecordType record && Ids.Contains(record.Id.Value) && record.Fields.Any(f => IsOmittedReference(f, model))))
            return model;

        return model with
        {
            Types = [.. model.Types.Select(t => t is RecordType record && Ids.Contains(record.Id.Value)
                ? record with { Fields = [.. record.Fields.Select(f => IsOmittedReference(f, model) ? f with { IsNullable = true } : f)] }
                : t)],
        };
    }

    /// <summary>
    /// The framework's <c>ProblemDetails</c> of an error arm whose bodies are it and a validation
    /// problem, which no client tells apart (no forms, <c>SW2038</c>, #358); null for any other arm.
    /// The validation problem derives from it, and its <c>errors</c> arrive in the extension data
    /// of <c>ProblemDetails</c>, so the arm is read as that type and not as a <c>JsonElement</c>.
    /// </summary>
    public static NamedTypeRef? UntoldPairBase(RestResponse response)
    {
        if (response.Forms is not null || response.StatusCode is < 400 or > 599
            || response.BodyTypes is not [NamedTypeRef { TypeArguments.Count: 0 } first, NamedTypeRef { TypeArguments.Count: 0 } second])
        {
            return null;
        }
        return first.Target.Value == ProblemDetails && IsValidationProblem(second) ? first
            : second.Target.Value == ProblemDetails && IsValidationProblem(first) ? second
            : null;

        static bool IsValidationProblem(NamedTypeRef type)
            => Ids.Contains(type.Target.Value) && type.Target.Value != ProblemDetails;
    }

    private const string ProblemDetails = "Microsoft.AspNetCore.Mvc.ProblemDetails";

    private static bool IsOmittedReference(FieldShape field, Model model)
        => field.MayBeOmittedByServer && !field.IsRequired && !field.IsNullable && !UrlValue.IsValueType(field.Type, model);
}
