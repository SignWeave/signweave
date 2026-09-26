using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Framework types with a fixed wire contract that every generated client provides (ADR 0016):
/// ASP.NET Core's RFC 9457 <c>ProblemDetails</c> and its validation subtypes. Framework types
/// never enter the type graph (ADR 0014), so the extractor synthesizes their definitions from
/// this catalog — only when the API actually references them, and regardless of the target's
/// include/exclude rules.
/// </summary>
internal static class WellKnownTypes
{
    private const string ProblemDetails = "Microsoft.AspNetCore.Mvc.ProblemDetails";
    private const string HttpValidationProblemDetails = "Microsoft.AspNetCore.Http.HttpValidationProblemDetails";
    private const string ValidationProblemDetails = "Microsoft.AspNetCore.Mvc.ValidationProblemDetails";

    /// <summary>The id of <c>HttpValidationProblemDetails</c>, the body of a <c>ValidationProblem</c> result.</summary>
    public static TypeId HttpValidationProblemDetailsId { get; } = new(HttpValidationProblemDetails);

    private static readonly Dictionary<string, Func<FilterContext, RecordType>> Catalog = new(StringComparer.Ordinal)
    {
        [ProblemDetails] = filter => Define(filter, ProblemDetails, baseType: null,
            fields:
            [
                // RFC 9457 members: fixed lowercase JSON names (ASP.NET Core 8.0.3+), all optional.
                Member("Type", "type", PrimitiveKind.String),
                Member("Title", "title", PrimitiveKind.String),
                Member("Status", "status", PrimitiveKind.Int32),
                Member("Detail", "detail", PrimitiveKind.String),
                Member("Instance", "instance", PrimitiveKind.String),
            ],
            // Extension members ([JsonExtensionData] Extensions) sit at the top level.
            additionalProperties: new AdditionalProperties
            {
                ValueType = new PrimitiveRef(PrimitiveKind.Object),
                MemberName = "Extensions",
            }),

        [HttpValidationProblemDetails] = filter => Define(filter, HttpValidationProblemDetails, baseType: ProblemDetails,
            fields:
            [
                // The server always writes `errors` (non-nullable, initialized by every
                // constructor), so it is required — unlike Microsoft's OpenAPI output.
                new FieldShape
                {
                    Name = "Errors",
                    WireName = "errors",
                    Type = new MapTypeRef
                    {
                        Key = new PrimitiveRef(PrimitiveKind.String),
                        Value = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.String) },
                    },
                    IsRequired = true,
                    IsNullable = false,
                    Filter = FilterMetadata.Empty,
                },
            ]),

        // MVC's type: same wire shape, but the name user code (and [ApiController] 400s) use.
        [ValidationProblemDetails] = filter => Define(filter, ValidationProblemDetails, baseType: HttpValidationProblemDetails, fields: []),
    };

    public static bool Contains(INamedTypeSymbol symbol)
        => Catalog.ContainsKey(symbol.OriginalDefinition.ToDisplayString());

    /// <summary>
    /// Registers a definition for every catalog type the model references — through a field, a
    /// base type, a REST signature or a hub signature — plus the catalog bases those need.
    /// </summary>
    public static void RegisterReferenced(
        TypeRegistry registry,
        FilterContext filter,
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs)
    {
        var pending = new Queue<string>(
            ReferencedIds(registry.SnapshotOrdered(), rest, hubs)
                .Select(id => id.Value)
                .Where(Catalog.ContainsKey)
                .Distinct(StringComparer.Ordinal));

        while (pending.Count > 0)
        {
            var id = new TypeId(pending.Dequeue());
            if (registry.IsDefined(id))
                continue;

            var definition = Catalog[id.Value](filter);
            registry.Register(definition);
            if (definition.BaseType is { } baseId)
                pending.Enqueue(baseId.Value);
        }
    }

    private static RecordType Define(
        FilterContext filter,
        string id,
        string? baseType,
        IReadOnlyList<FieldShape> fields,
        AdditionalProperties? additionalProperties = null)
    {
        var dot = id.LastIndexOf('.');
        var name = id[(dot + 1)..];
        return new RecordType
        {
            Id = new TypeId(id),
            Name = name,
            Namespace = id[..dot],
            Filter = filter.ToMetadata(new FilterDecision { IsIncluded = true, Reason = "WellKnown:" + name }),
            Fields = fields,
            BaseType = baseType is null ? null : new TypeId(baseType),
            AdditionalProperties = additionalProperties,
            SourceKind = RecordSourceKind.Class,
        };
    }

    private static FieldShape Member(string name, string wireName, PrimitiveKind kind) => new()
    {
        Name = name,
        WireName = wireName,
        Type = new PrimitiveRef(kind),
        IsRequired = false,
        IsNullable = true,
        Filter = FilterMetadata.Empty,
    };

    private static IEnumerable<TypeId> ReferencedIds(
        IEnumerable<TypeDefinition> types,
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs)
    {
        foreach (var type in types)
        {
            switch (type)
            {
                case RecordType record:
                    if (record.BaseType is { } baseId)
                        yield return baseId;
                    foreach (var id in record.Fields.SelectMany(f => NamedTargets(f.Type)))
                        yield return id;
                    break;
                case UnionType union:
                    foreach (var variant in union.Variants)
                        yield return variant.Target;
                    break;
                case AliasType alias:
                    foreach (var id in NamedTargets(alias.Target))
                        yield return id;
                    break;
            }
        }

        foreach (var operation in rest.SelectMany(r => r.Operations))
        {
            var refs = operation.Parameters.Select(p => p.Type)
                .Concat(operation.Body is { } body ? [body.Type] : [])
                .Concat(operation.Responses.Select(r => r.Type).OfType<TypeRef>());
            foreach (var id in refs.SelectMany(NamedTargets))
                yield return id;
        }

        foreach (var method in hubs.SelectMany(h => h.ServerMethods.Concat(h.ReceiverMethods)))
        {
            var refs = method.Parameters.Select(p => p.Type)
                .Concat(method.ReturnType is { } returnType ? [returnType] : []);
            foreach (var id in refs.SelectMany(NamedTargets))
                yield return id;
        }
    }

    private static IEnumerable<TypeId> NamedTargets(TypeRef typeRef) => typeRef switch
    {
        NamedTypeRef named => named.TypeArguments.SelectMany(NamedTargets).Prepend(named.Target),
        ArrayTypeRef array => NamedTargets(array.Element),
        ListTypeRef list => NamedTargets(list.Element),
        MapTypeRef map => NamedTargets(map.Key).Concat(NamedTargets(map.Value)),
        _ => [],
    };
}
