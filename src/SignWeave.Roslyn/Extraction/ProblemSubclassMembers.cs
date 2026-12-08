using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The members of a <c>ProblemDetails</c> subclass of the backend that the server may leave out
/// (#352, ADR 0035, addendum of 2026-12-08). Under <c>AddProblemDetails()</c>, registered after
/// <c>AddControllers()</c>, MVC writes a problem that a controller action hands to the problem
/// writer as a plain <c>ProblemDetails</c>: the standard members and the extensions arrive, the
/// members of the subclass do not. Where an arm of such an operation has the subclass
/// (<see cref="TypeRegistry.ProblemMembersDropped"/>), the members it and its bases declare beyond
/// the framework's problem types are optional in its response shape, for every use of the type.
/// A polymorphic subclass is written so whichever variant the object is, without a
/// discriminator: the members of every variant are optional as well.
/// </summary>
/// <remarks>
/// Only what the server writes changes: <see cref="FieldShape.MayBeOmittedByServer"/>, and
/// <see cref="FieldShape.MayBeDroppedByServer"/>, which tells a target without an absent value
/// that a missing key is no default. What a request needs (<see cref="FieldShape.IsRequired"/>,
/// <see cref="FieldShape.IsExplicitlyRequired"/>) stays, so a request shape still demands what
/// the server demands. A member the server does not write, and one an ignore condition already
/// leaves out, is left as it is. The framework's <c>errors</c> of a validation problem is its
/// catalog's (<see cref="TypeRegistry.ValidationErrorsMayBeOmitted"/>).
/// </remarks>
internal static class ProblemSubclassMembers
{
    public static void Apply(TypeRegistry registry)
    {
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in registry.ProblemMembersDropped.OrderBy(i => i.Value, StringComparer.Ordinal))
        {
            Drop(registry, id, done);
            if (registry.DefinitionFor(new TypeId(id.Value + TypeGraphWalker.UnionIdSuffix)) is UnionType union)
            {
                foreach (var variant in union.Variants)
                    Drop(registry, variant.Target, done);
            }
        }
    }

    /// <summary>Marks the members of the record of <paramref name="id"/> and of its bases up to the framework's problem types.</summary>
    private static void Drop(TypeRegistry registry, TypeId id, HashSet<string> done)
    {
        for (var current = registry.DefinitionFor(id) as RecordType; current is not null && done.Add(current.Id.Value);)
        {
            if (current.Id == WellKnownTypes.ProblemDetailsId
                || current.Id == WellKnownTypes.HttpValidationProblemDetailsId
                || current.Id == WellKnownTypes.ValidationProblemDetailsId)
            {
                break;
            }

            registry.Register(current with
            {
                Fields = [.. current.Fields.Select(f => f.IsWrittenByServer && !f.MayBeOmittedByServer
                    ? f with { MayBeOmittedByServer = true, MayBeDroppedByServer = true }
                    : f)],
            });
            current = current.BaseType is { } baseId ? registry.DefinitionFor(baseId) as RecordType : null;
        }
    }
}
