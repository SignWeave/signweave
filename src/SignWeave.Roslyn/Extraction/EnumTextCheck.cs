using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Warns where model binding reads an enum through a <c>[TypeConverter]</c> of the enum's own
/// (#311, <c>SW2026</c>): in a path, query, header or cookie value, a member of a query object,
/// a form field and a member of an object inside a form, also as the element of a collection and
/// as the key or value of a dictionary.
/// </summary>
/// <remarks>
/// MVC's default conversion reads the C# member name and the number, and the clients send one
/// of them. A converter of the enum's own reads what it reads; measured with one that reads
/// <c>L</c> and <c>D</c>, the server answers 400 for the member name and for the number. Only the
/// converter knows its texts, so what is sent stays as it is, and the warning says so. A JSON
/// body does not go through the converter and is not checked.
/// </remarks>
internal static class EnumTextCheck
{
    public static void Report(TypeRegistry registry, IEnumerable<RestResource> resources, ICollection<SignWeaveDiagnostic> warnings)
    {
        if (registry.EnumTypeConverters.Count == 0)
            return;

        foreach (var operation in resources.SelectMany(r => r.Operations))
        {
            var subject = registry.OperationLabels.TryGetValue(operation.Responses, out var label) ? label : operation.Name;
            var reported = new HashSet<string>(StringComparer.Ordinal);
            // Each place is named by the key the request sends the value under: 'h', 'In.H', 'in.H'.
            void Check(string path, TypeRef type, IReadOnlyList<RestQueryMember>? members)
            {
                if (members is not null)
                {
                    foreach (var member in members)
                        Check(member.Key, member.Type, member.Members);
                    return;
                }

                foreach (var enumId in Enums(type))
                {
                    if (registry.EnumTypeConverters.TryGetValue(enumId, out var converter) && reported.Add(path))
                    {
                        warnings.Add(new SignWeaveDiagnostic(
                            DiagnosticCatalog.EnumTypeConverter,
                            subject,
                            $"The value under '{path}' is an enum that the backend reads with its own type converter '{converter}'. "
                            + "The client sends the C# member name or the number, which MVC's default conversion reads; "
                            + "the converter may read neither, and then the server answers 400."));
                    }
                }
            }

            foreach (var parameter in operation.Parameters)
                Check(parameter.BinderName ?? parameter.Name, parameter.Type, parameter.QueryMembers);
            foreach (var field in operation.Form?.Fields ?? [])
                Check(field.Key ?? field.Name, field.Type, field.Members);
        }
    }

    /// <summary>The enums a value of <paramref name="type"/> is sent as: itself, the element of a collection, the key and the value of a dictionary.</summary>
    private static IEnumerable<TypeId> Enums(TypeRef type) => type switch
    {
        NamedTypeRef named => [named.Target],
        ArrayTypeRef array => Enums(array.Element),
        ListTypeRef list => Enums(list.Element),
        MapTypeRef map => Enums(map.Key).Concat(Enums(map.Value)),
        _ => [],
    };
}
