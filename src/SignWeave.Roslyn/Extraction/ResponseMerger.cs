using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Merges response arms that share a status code into one arm (ADR 0017): body types are
/// combined, and the body becomes optional when any merged arm had none. Arms come out with
/// success statuses first, then by ascending status code.
/// </summary>
internal static class ResponseMerger
{
    public static IReadOnlyList<RestResponse> MergeByStatus(IEnumerable<RestResponse> arms, Action<string>? warn)
        => arms
            .GroupBy(a => a.StatusCode)
            .Select(g => Merge(g.Key, g.ToList(), warn))
            .OrderBy(r => r.StatusCode is >= 200 and < 300 ? 0 : 1)
            .ThenBy(r => r.StatusCode)
            .ToList();

    private static RestResponse Merge(int statusCode, List<RestResponse> arms, Action<string>? warn)
    {
        if (arms.Count == 1)
            return arms[0];

        var bodies = new List<TypeRef>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var body in arms.SelectMany(a => a.BodyTypes))
        {
            if (seen.Add(Key(body)))
                bodies.Add(body);
        }

        if (bodies.Count > 1)
        {
            warn?.Invoke(
                $"status {statusCode} declares different bodies ({string.Join(", ", bodies.Select(Display))}). "
                + "TypeScript clients type the body as a union of them; .NET clients fall back to JsonElement.");
        }

        return new RestResponse
        {
            StatusCode = statusCode,
            BodyTypes = bodies,
            IsBodyOptional = bodies.Count > 0 && arms.Any(a => a.BodyTypes.Count == 0 || a.IsBodyOptional),
            IsBodyNullable = arms.Any(a => a.IsBodyNullable),
            ContentType = arms.Select(a => a.ContentType).FirstOrDefault(c => c is not null),
        };
    }

    /// <summary>
    /// A structural identity for a type reference. Records compare nested lists by reference,
    /// so two separately built <c>Page&lt;Item&gt;</c> references would otherwise differ.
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
        NamedTypeRef named => named.Target.Value[(named.Target.Value.LastIndexOf('.') + 1)..],
        PrimitiveRef primitive => primitive.Kind.ToString(),
        _ => Key(typeRef),
    };
}
