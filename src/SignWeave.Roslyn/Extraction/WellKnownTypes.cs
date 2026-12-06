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

    /// <summary>The id of <c>ProblemDetails</c>.</summary>
    public static TypeId ProblemDetailsId { get; } = new(ProblemDetails);

    /// <summary>The id of <c>HttpValidationProblemDetails</c>, the body of a <c>ValidationProblem</c> result.</summary>
    public static TypeId HttpValidationProblemDetailsId { get; } = new(HttpValidationProblemDetails);

    /// <summary>The id of MVC's <c>ValidationProblemDetails</c>, the body of <c>[ApiController]</c>'s automatic 400 (ADR 0035).</summary>
    public static TypeId ValidationProblemDetailsId { get; } = new(ValidationProblemDetails);

    private static readonly Dictionary<string, Func<FilterContext, bool, RecordType>> Catalog = new(StringComparer.Ordinal)
    {
        [ProblemDetails] = (filter, _) => Define(filter, ProblemDetails, baseType: null,
            fields:
            [
                // RFC 9457 members: fixed lowercase JSON names (ASP.NET Core 8.0.3+), all optional,
                // in a response too: each carries [JsonIgnore(Condition = WhenWritingNull)] (ADR 0033).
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

        // The server writes `errors` wherever it writes the type itself (non-nullable, initialized
        // by every constructor), so it is required — unlike Microsoft's OpenAPI output. Where it
        // may leave it out (#343: MVC writes a TypedResults.ValidationProblem of a controller
        // action as a plain ProblemDetails), it is optional, and not nullable: it is absent, never
        // null.
        [HttpValidationProblemDetails] = (filter, errorsMayBeOmitted) => Define(filter, HttpValidationProblemDetails, baseType: ProblemDetails,
            fields: [Errors(errorsMayBeOmitted)]),

        // MVC's type: same wire shape, but the name user code (and [ApiController] 400s) use. It
        // keeps the framework's hierarchy, so it has the errors of its base, optional where they
        // are: one member, declared once (#343).
        [ValidationProblemDetails] = (filter, _) => Define(filter, ValidationProblemDetails, baseType: HttpValidationProblemDetails, fields: []),
    };

    public static bool Contains(INamedTypeSymbol symbol)
        => Catalog.ContainsKey(symbol.OriginalDefinition.ToDisplayString());

    /// <summary>
    /// Registers a definition for every catalog type the model references — through a field, a
    /// base type, a REST signature or a hub signature — plus the catalog bases those need.
    /// Their numbers (<c>status</c>) are written as the REST options write numbers (ADR 0042):
    /// <paramref name="numbers"/>. <see cref="TypeRegistry.ValidationErrorsMayBeOmitted"/>
    /// says whether the validation problems have their <c>errors</c> optional (#343).
    /// </summary>
    public static void RegisterReferenced(
        TypeRegistry registry,
        FilterContext filter,
        IEnumerable<RestResource> rest,
        IEnumerable<HubContract> hubs,
        NumberWireFormat numbers)
    {
        var pending = new Queue<string>(
            registry.SnapshotOrdered().SelectMany(TypeReferences.Of).Concat(TypeReferences.Of(rest, hubs))
                .Select(id => id.Value)
                .Where(Catalog.ContainsKey)
                .Distinct(StringComparer.Ordinal));

        while (pending.Count > 0)
        {
            var id = new TypeId(pending.Dequeue());
            if (registry.IsDefined(id))
                continue;

            var definition = Catalog[id.Value](filter, registry.ValidationErrorsMayBeOmitted);
            if (numbers != NumberWireFormat.Number)
                definition = definition with { Fields = [.. definition.Fields.Select(f => f with { NumberFormat = NumberKinds.For(f.Type, numbers) })] };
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

    /// <summary>
    /// The <c>errors</c> of a validation problem: required, or, where the server may leave it
    /// out, optional. It is never null on the wire, so it is not nullable; the .NET adapter has a
    /// missing member of the framework's problem types as null.
    /// </summary>
    private static FieldShape Errors(bool mayBeOmitted) => new()
    {
        Name = "Errors",
        WireName = "errors",
        Type = new MapTypeRef
        {
            Key = new PrimitiveRef(PrimitiveKind.String),
            Value = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.String) },
        },
        IsRequired = !mayBeOmitted,
        MayBeOmittedByServer = mayBeOmitted,
        Filter = FilterMetadata.Empty,
    };

    private static FieldShape Member(string name, string wireName, PrimitiveKind kind) => new()
    {
        Name = name,
        WireName = wireName,
        Type = new PrimitiveRef(kind),
        IsRequired = false,
        IsNullable = true,
        MayBeOmittedByServer = true,
        Filter = FilterMetadata.Empty,
    };
}
