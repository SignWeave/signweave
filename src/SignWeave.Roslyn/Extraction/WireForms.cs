using SignWeave.Core.IR;
using SignWeave.WireNaming;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Whether two declarations of a response body are one form on the wire (#273, ADR 0019,
/// addendum): the JSON a server writes for one is the JSON it writes for the other, so a client
/// reads both alike and needs one form. Used where an annotation joins the arm the return type
/// declares for its status.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>A sequence is a JSON array whatever its .NET type: an array, a list, a set, an
///   <c>IEnumerable&lt;T&gt;</c>, <c>IReadOnlyList&lt;T&gt;</c>, <c>ICollection&lt;T&gt;</c>, an
///   <c>IAsyncEnumerable&lt;T&gt;</c> typed as a list: one form over the same element form, the
///   elements' nullability alike.</item>
///   <item>A dictionary of any shape is one form over the same key and value forms.</item>
///   <item>Two records are one form when they are structurally identical: the same members the
///   server writes, by wire name in any order, each of the same form (recursively) and enum wire
///   format (a converter on the member counts), with the same
///   nullability and the same optionality on the wire (<see cref="FieldShape.MayBeOmittedByServer"/>);
///   neither polymorphic (no union, no base that is one), neither with extension data; a base's
///   members count as the record's own. A generic record is one form with another use of the same
///   definition whose type arguments are one form each, whether they may be null or not: it is
///   one type for the server, and <see cref="ResponseMerger.WithNullsOf"/> keeps the null
///   (#320). In a member of two records they must be alike in that too. Two different generic
///   definitions are not compared.</item>
///   <item>Two enums are one form when they have the same wire format and the same members on
///   the wire.</item>
///   <item>Nothing else is, except the same reference.</item>
/// </list>
/// </remarks>
internal static class WireForms
{
    /// <param name="a">One declared body.</param>
    /// <param name="b">The other.</param>
    /// <param name="definitionFor">The model's definition of a type id, or null.</param>
    /// <param name="naming">The property naming policy of the surface, which names a member without an explicit wire name.</param>
    public static bool Same(TypeRef a, TypeRef b, Func<TypeId, TypeDefinition?> definitionFor, NamingConvention naming)
        => Same(a, b, definitionFor, naming, [], isMember: false);

    // isMember: the two are of members of two records. Which of their type arguments may be null
    // counts there, since only the null of a body itself is kept by the merge.
    private static bool Same(TypeRef a, TypeRef b, Func<TypeId, TypeDefinition?> definitionFor, NamingConvention naming, HashSet<(string, string)> assumed, bool isMember)
    {
        if (a == b)
            return true;
        switch (a, b)
        {
            case (PrimitiveRef pa, PrimitiveRef pb):
                return pa.Kind == pb.Kind;
            case (ArrayTypeRef or ListTypeRef, ArrayTypeRef or ListTypeRef):
                var (ea, na) = Element(a);
                var (eb, nb) = Element(b);
                return na == nb && Same(ea, eb, definitionFor, naming, assumed, isMember);
            case (MapTypeRef ma, MapTypeRef mb):
                return ma.ValueNullable == mb.ValueNullable
                    && Same(ma.Key, mb.Key, definitionFor, naming, assumed, isMember)
                    && Same(ma.Value, mb.Value, definitionFor, naming, assumed, isMember);
            case (TypeParameterRef ta, TypeParameterRef tb):
                return ta.Name == tb.Name;
            case (NamedTypeRef ra, NamedTypeRef rb):
                return SameNamed(ra, rb, definitionFor, naming, assumed, isMember);
            default:
                return false;
        }
    }

    private static (TypeRef Element, bool Nullable) Element(TypeRef sequence) => sequence switch
    {
        ArrayTypeRef array => (array.Element, array.ElementNullable),
        ListTypeRef list => (list.Element, list.ElementNullable),
        _ => throw new ArgumentException("No sequence.", nameof(sequence)),
    };

    private static bool SameNamed(NamedTypeRef a, NamedTypeRef b, Func<TypeId, TypeDefinition?> definitionFor, NamingConvention naming, HashSet<(string, string)> assumed, bool isMember)
    {
        if (a.Target == b.Target)
        {
            return a.TypeArguments.Count == b.TypeArguments.Count
                && (!isMember || a.NullableArguments.SequenceEqual(b.NullableArguments))
                && a.TypeArguments.Zip(b.TypeArguments).All(p => Same(p.First, p.Second, definitionFor, naming, assumed, isMember));
        }
        // Different generic definitions are not compared: their members are typed by parameters.
        if (a.TypeArguments.Count > 0 || b.TypeArguments.Count > 0)
            return false;

        // A pair that is being compared already is assumed to be one form: a member that refers
        // back to its record decides nothing on its own.
        if (!assumed.Add((a.Target.Value, b.Target.Value)))
            return true;

        return (definitionFor(a.Target), definitionFor(b.Target)) switch
        {
            (RecordType ra, RecordType rb) => SameRecord(ra, rb, definitionFor, naming, assumed),
            (EnumType ea, EnumType eb) => ea.WireFormat == eb.WireFormat && ea.IsFlags == eb.IsFlags
                && ea.Members.Select(m => (m.WireName, m.IntegerValue)).ToHashSet().SetEquals(eb.Members.Select(m => (m.WireName, m.IntegerValue))),
            _ => false,
        };
    }

    private static bool SameRecord(RecordType a, RecordType b, Func<TypeId, TypeDefinition?> definitionFor, NamingConvention naming, HashSet<(string, string)> assumed)
    {
        if (IsPolymorphic(a, definitionFor) || IsPolymorphic(b, definitionFor)
            || Chain(a, definitionFor).Any(r => r.AdditionalProperties is not null)
            || Chain(b, definitionFor).Any(r => r.AdditionalProperties is not null))
        {
            return false;
        }

        var fa = Written(a, definitionFor, naming);
        var fb = Written(b, definitionFor, naming);
        if (fa.Count != fb.Count || !fa.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(fb.Keys))
            return false;
        // What each FieldShape property means for the JSON the server writes:
        // - Name, WireName: the key the member is matched by (above).
        // - Type: compared (Same). A PrimitiveRef compares its kind, so byte[] (Bytes, one Base64
        //   text) is no sequence of bytes (an array of numbers). A sequence's shape (array, list,
        //   set) is not compared: each is a JSON array.
        // - IsNullable, MayBeOmittedByServer, MayBeDroppedByServer: compared; they say whether null
        //   or no key arrives.
        // - EnumWireFormat: compared (EnumFormat); a converter on the member writes names or numbers.
        // - IsWrittenByServer: decides whether the member is part of the body at all (Written).
        // - IsRequired, IsExplicitlyRequired, IsReadByServer, DefaultValue: what the server reads
        //   in a request; a response body does not depend on them.
        // - XmlDoc, ClientName, Filter: the client's own; nothing on the wire.
        // The IR carries no number handling, date format or other converter of a member, so none
        // can be compared; a type the IR does not know is the any-type, which is no record here.
        foreach (var (name, field) in fa)
        {
            var other = fb[name];
            if (field.IsNullable != other.IsNullable
                || field.MayBeOmittedByServer != other.MayBeOmittedByServer
                || field.MayBeDroppedByServer != other.MayBeDroppedByServer
                || EnumFormat(field, definitionFor) != EnumFormat(other, definitionFor)
                || !Same(field.Type, other.Type, definitionFor, naming, assumed, isMember: true))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// How the server writes the enum of a member, also an element of a collection: the member's
    /// own format where a converter on it sets one, else the enum's; null for no enum.
    /// </summary>
    private static EnumWireFormat? EnumFormat(FieldShape field, Func<TypeId, TypeDefinition?> definitionFor)
    {
        var type = field.Type;
        while (type is ArrayTypeRef or ListTypeRef)
            type = Element(type).Element;
        if (type is MapTypeRef map)
            type = map.Value;
        return field.EnumWireFormat
            ?? (type is NamedTypeRef named && definitionFor(named.Target) is EnumType enumType ? enumType.WireFormat : null);
    }

    /// <summary>An abstract record, or one that is a polymorphic base or below one (its union has the base's id with <c>:union</c>).</summary>
    private static bool IsPolymorphic(RecordType record, Func<TypeId, TypeDefinition?> definitionFor)
        => record.IsAbstract
           || Chain(record, definitionFor).Any(r => definitionFor(new TypeId(r.Id.Value + ":union")) is UnionType);

    /// <summary>The record and its bases, the record first.</summary>
    private static IEnumerable<RecordType> Chain(RecordType record, Func<TypeId, TypeDefinition?> definitionFor)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (RecordType? current = record; current is not null && seen.Add(current.Id.Value);)
        {
            yield return current;
            current = current.BaseType is { } baseId ? definitionFor(baseId) as RecordType : null;
        }
    }

    /// <summary>The members the server writes, by wire name; a record's own member wins over a base's of the same name.</summary>
    private static Dictionary<string, FieldShape> Written(RecordType record, Func<TypeId, TypeDefinition?> definitionFor, NamingConvention naming)
    {
        var fields = new Dictionary<string, FieldShape>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in Chain(record, definitionFor))
        {
            foreach (var field in owner.Fields)
            {
                if (seen.Add(field.Name) && field.IsWrittenByServer)
                    fields.TryAdd(field.WireName ?? JsonNaming.Apply(field.Name, naming), field);
            }
        }
        return fields;
    }
}
