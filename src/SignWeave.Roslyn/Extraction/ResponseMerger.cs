using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Merges response arms that share a status code into one arm (ADR 0017): body types are
/// combined, and the body becomes optional when any merged arm had none. Arms come out with
/// success statuses first, then by ascending status code. Whether a client can tell several
/// bodies of one arm apart is decided once the model is complete (<see cref="BodyForms"/>, #269).
/// </summary>
internal static class ResponseMerger
{
    public static IReadOnlyList<RestResponse> MergeByStatus(IEnumerable<RestResponse> arms)
        => arms
            .GroupBy(a => a.StatusCode)
            .Select(g => Merge(g.Key, g.ToList()))
            .OrderBy(r => r.StatusCode is >= 200 and < 300 ? 0 : 1)
            .ThenBy(r => r.StatusCode)
            .ToList();

    private static RestResponse Merge(int statusCode, List<RestResponse> arms)
    {
        if (arms.Count == 1)
            return arms[0];

        var bodies = Distinct(arms.SelectMany(a => a.BodyTypes));

        return new RestResponse
        {
            StatusCode = statusCode,
            BodyTypes = bodies,
            IsBodyOptional = bodies.Count > 0 && arms.Any(a => a.BodyTypes.Count == 0 || a.IsBodyOptional),
            IsBodyNullable = arms.Any(a => a.IsBodyNullable),
            ContentType = arms.Select(a => a.ContentType).FirstOrDefault(c => c is not null),
            // Only an arm that stands for every success alone (ADR 0040).
            TakesAnySuccessStatus = arms.All(a => a.TakesAnySuccessStatus),
        };
    }

    /// <summary>
    /// The bodies, each once. Two that differ only in which type arguments may be null
    /// (<c>Page&lt;string&gt;</c> and <c>Page&lt;string?&gt;</c>) are one type for the server and
    /// one body, with the null of either (#320).
    /// </summary>
    public static IReadOnlyList<TypeRef> Distinct(IEnumerable<TypeRef> bodies)
        => bodies.GroupBy(Key, StringComparer.Ordinal)
            .Select(same => same.Aggregate((body, other) => WithNullsOf(body, other, out _)))
            .ToList();

    /// <summary>
    /// <paramref name="type"/>, whose type arguments may be null where those of
    /// <paramref name="other"/> may, a body of the same form (<see cref="WireForms"/>).
    /// </summary>
    /// <param name="type">The type to keep.</param>
    /// <param name="other">The other body.</param>
    /// <param name="added">Whether <paramref name="other"/> has a null that <paramref name="type"/> has not.</param>
    /// <returns>The same object where there is none: what is known of a body is noted by reference (<see cref="TypeRegistry.ProblemJson"/>).</returns>
    public static TypeRef WithNullsOf(TypeRef type, TypeRef other, out bool added)
    {
        var found = false;
        var merged = Merge(type, other);
        added = found;
        return found ? merged : type;

        TypeRef Merge(TypeRef a, TypeRef b)
        {
            switch (a, b)
            {
                case (NamedTypeRef na, NamedTypeRef nb) when na.Target == nb.Target && na.TypeArguments.Count == nb.TypeArguments.Count:
                    var nulls = na.NullableArguments.Union(nb.NullableArguments).Order().ToList();
                    found |= nulls.Count > na.NullableArguments.Count;
                    return na with { TypeArguments = na.TypeArguments.Zip(nb.TypeArguments, Merge).ToList(), NullableArguments = nulls };
                case (ArrayTypeRef array, ArrayTypeRef or ListTypeRef):
                    return array with { Element = Merge(array.Element, ElementOf(b)) };
                case (ListTypeRef list, ArrayTypeRef or ListTypeRef):
                    return list with { Element = Merge(list.Element, ElementOf(b)) };
                case (MapTypeRef ma, MapTypeRef mb):
                    return ma with { Key = Merge(ma.Key, mb.Key), Value = Merge(ma.Value, mb.Value) };
                default:
                    return a;
            }
        }

        static TypeRef ElementOf(TypeRef sequence) => sequence is ArrayTypeRef array ? array.Element : ((ListTypeRef)sequence).Element;
    }

    /// <summary>
    /// A structural identity for a type reference. Records compare nested lists by reference,
    /// so two separately built <c>Page&lt;Item&gt;</c> references would otherwise differ. Which
    /// type arguments may be null is no part of it (<see cref="Distinct"/>).
    /// </summary>
    internal static string Key(TypeRef typeRef) => typeRef switch
    {
        NamedTypeRef named => named.TypeArguments.Count == 0
            ? "N:" + named.Target.Value
            : "N:" + named.Target.Value + "<" + string.Join(",", named.TypeArguments.Select(Key)) + ">",
        PrimitiveRef primitive => "P:" + primitive.Kind,
        TypeParameterRef parameter => "T:" + parameter.Name,
        ArrayTypeRef array => "A:" + Key(array.Element) + (array.ElementNullable ? "?" : ""),
        ListTypeRef list => "L:" + list.Shape + ":" + Key(list.Element) + (list.ElementNullable ? "?" : ""),
        MapTypeRef map => "M:" + Key(map.Key) + "," + Key(map.Value) + (map.ValueNullable ? "?" : ""),
        _ => typeRef.ToString(),
    };

    internal static string Display(TypeRef typeRef) => typeRef switch
    {
        NamedTypeRef named => TypeRegistry.NameOf(named.Target)[(TypeRegistry.NameOf(named.Target).LastIndexOf('.') + 1)..],
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => Key(typeRef),
    };
}
