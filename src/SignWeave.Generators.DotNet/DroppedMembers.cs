using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// The members the server may drop whatever their value (<see cref="FieldShape.MayBeDroppedByServer"/>):
/// the own members of a <c>ProblemDetails</c> subclass that the problem writer writes as a plain
/// <c>ProblemDetails</c> (#352).
/// </summary>
/// <remarks>
/// A .NET client has no "absent": a missing key arrives as null, or as the default of a value
/// type. Where an ignore condition leaves the key out, that default is what the server meant;
/// here it is not, so such a member is nullable in the record, a value type too
/// (<c>int?</c>), and a caller tells a dropped member from a value. One record per type: where
/// the type is also sent, its parameter is nullable there as well, and the server still refuses
/// a request without a member it demands.
/// </remarks>
internal static class DroppedMembers
{
    /// <summary>The model, with the members the server may drop nullable.</summary>
    public static Model WithDroppedMembersNullable(Model model)
    {
        if (!model.Types.Any(t => t is RecordType record && record.Fields.Any(IsDroppedNotNull)))
            return model;

        return model with
        {
            Types = [.. model.Types.Select(t => t is RecordType record && record.Fields.Any(IsDroppedNotNull)
                ? record with { Fields = [.. record.Fields.Select(f => IsDroppedNotNull(f) ? f with { IsNullable = true } : f)] }
                : t)],
        };
    }

    private static bool IsDroppedNotNull(FieldShape field) => field.MayBeDroppedByServer && !field.IsNullable;
}
