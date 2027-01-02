using Microsoft.CodeAnalysis;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.WireNaming;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Decides, for every response arm with several bodies, whether a client can tell at run time
/// which one arrived (#269, ADR 0038), and how: an ordered list of positive tests, one per form
/// but the last, which takes every body the others do not. Evidence, strongest first:
/// <list type="number">
///   <item>The JSON kind (string, number, boolean, object, array): a form whose kinds no other
///   form has. A string form also takes a body that is no JSON.</item>
///   <item>A member every form always writes, with values that differ between them: an enum,
///   written by name or by number.</item>
///   <item>A member one form always writes (required in its response shape, not null, no ignore
///   condition) and no other form has, where every other object form is closed: no instance of
///   another type can stand for it (<see cref="DerivedTypes"/>), no extension data, no dictionary.</item>
///   <item>The content type <c>application/problem+json</c>, for a <c>ProblemDetails</c> the
///   framework writes, which it always writes with it (<c>ProblemContentTypeTests</c>), where no
///   other form is a <c>ProblemDetails</c>: one of the backend's own may be written with it too,
///   or without it.</item>
/// </list>
/// Forms that no test separates leave the arm an untagged union, reported with <c>SW2004</c>.
/// <para>
/// One pair is decided apart from that evidence (#358): the framework's plain
/// <c>ProblemDetails</c> next to a validation problem (<c>HttpValidationProblemDetails</c> or
/// <c>ValidationProblemDetails</c>). Nothing the framework writes tells them apart:
/// <c>ProblemDetails</c> keeps any member as extension data, so <c>errors</c> is no evidence, and
/// both are written as <c>application/problem+json</c>. Where <c>responses.problemDiscriminator</c>
/// declares a member the backend writes into both, the arm is split by its values; otherwise it
/// stays an untagged union, and the operations with such an arm are named once per target with
/// <c>SW2038</c> instead of <c>SW2004</c> for each: the cause is the backend's, not an operation's.
/// </para>
/// </summary>
internal static class BodyForms
{
    private static readonly HashSet<string> ProblemIds = new(StringComparer.Ordinal)
    {
        WellKnownTypes.ProblemDetailsId.Value,
        WellKnownTypes.HttpValidationProblemDetailsId.Value,
        WellKnownTypes.ValidationProblemDetailsId.Value,
    };

    /// <param name="model">The model, with every type known.</param>
    /// <param name="registry">The symbols of the model's types.</param>
    /// <param name="derived">Which types of the source have derived types, computed once per run.</param>
    /// <param name="warnings">Receives <c>SW2004</c>, and <c>SW2038</c> once.</param>
    /// <param name="discriminator">The member the backend writes into its problems (<c>responses.problemDiscriminator</c>); null where none is declared.</param>
    public static Model Apply(Model model, TypeRegistry registry, DerivedTypes derived, List<SignWeaveDiagnostic> warnings, ProblemDiscriminatorConfig? discriminator = null)
    {
        // A type without a symbol is not known well enough to be closed.
        var analysis = new Analysis(model, registry.ProblemJson, registry.ValidationErrorsMissing, registry.ProblemMembersMissing, (record, field) => IsUnannotated(registry, record, field), id => registry.SymbolFor(new TypeId(id)) is { } symbol ? derived.WhyOpen(symbol) : $"{id} is not known");
        var untold = new List<(string Label, int Status)>();
        var rest = new List<RestResource>();
        foreach (var resource in model.Rest)
        {
            var operations = new List<RestOperation>();
            foreach (var operation in resource.Operations)
            {
                var label = registry.OperationLabels.GetValueOrDefault(operation.Responses) ?? $"{resource.Name}.{operation.Name}";
                var responses = operation.Responses
                    .Select(arm => ProblemPair(arm) is { } pair
                        ? Split(arm, pair, discriminator, () => untold.Add((label, arm.StatusCode)))
                        : Decide(arm, analysis, message => warnings.Add(new SignWeaveDiagnostic(DiagnosticCatalog.ResponseBodiesMerged, label, message))))
                    .ToList();
                operations.Add(responses.SequenceEqual(operation.Responses, ReferenceEqualityComparer.Instance) ? operation : operation with { Responses = responses });
            }
            rest.Add(operations.SequenceEqual(resource.Operations, ReferenceEqualityComparer.Instance) ? resource : resource with { Operations = operations });
        }
        if (untold.Count > 0)
            warnings.Add(PairWarning(untold));
        return model with { Rest = rest };
    }

    /// <summary>
    /// The arm's plain <c>ProblemDetails</c> and its validation problem, where its bodies are these
    /// two and nothing else, for an error status; null for every other arm.
    /// </summary>
    internal static (TypeRef Problem, TypeRef Validation)? ProblemPair(RestResponse arm)
    {
        if (arm.StatusCode is < 400 or > 599 || arm.BodyTypes is not [NamedTypeRef { TypeArguments.Count: 0 } first, NamedTypeRef { TypeArguments.Count: 0 } second])
            return null;
        if (first.Target == WellKnownTypes.ProblemDetailsId && IsValidationProblem(second))
            return (first, second);
        if (second.Target == WellKnownTypes.ProblemDetailsId && IsValidationProblem(first))
            return (second, first);
        return null;

        static bool IsValidationProblem(NamedTypeRef type)
            => type.Target == WellKnownTypes.HttpValidationProblemDetailsId || type.Target == WellKnownTypes.ValidationProblemDetailsId;
    }

    /// <summary>
    /// The pair's arm split by the declared member's values: the validation problem where it holds
    /// one of <c>validation</c>, the plain problem where it holds <c>problem</c>. A body with
    /// neither value, or without the member, is neither form and arrives in the catch-all arm
    /// (ADR 0038, section 3). Without a declaration the arm stays the untagged union.
    /// </summary>
    private static RestResponse Split(RestResponse arm, (TypeRef Problem, TypeRef Validation) pair, ProblemDiscriminatorConfig? discriminator, Action untold)
    {
        if (discriminator is not { Property: { } property, Problem: { } problem, Validation: { } validation })
        {
            untold();
            return arm;
        }
        return arm with
        {
            Forms =
            [
                new BodyForm { Type = pair.Validation, Test = new MemberValuesTest(property, [.. validation], []) },
                new BodyForm { Type = pair.Problem, Test = new MemberValuesTest(property, [problem], []) },
            ],
        };
    }

    /// <summary><c>SW2038</c>: the operations whose arm has the pair untold, once per target, under the key that would tell it.</summary>
    private static SignWeaveDiagnostic PairWarning(List<(string Label, int Status)> untold)
    {
        const int Named = 5;
        var operations = untold.GroupBy(u => u.Label, StringComparer.Ordinal)
            .Select(g => $"{g.Key} ({string.Join(", ", g.Select(u => u.Status).Distinct().Order())})")
            .ToList();
        var count = operations.Count;
        var names = string.Join(", ", operations.Take(Named)) + (count > Named ? $" and {count - Named} more" : "");
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.ProblemPairUntold,
            "responses.problemDiscriminator",
            $"{count} {(count == 1 ? "operation answers" : "operations answer")} a status with the framework's plain ProblemDetails or a validation problem "
            + $"(HttpValidationProblemDetails, ValidationProblemDetails) in one arm: {names}. "
            + "Nothing on the wire tells the two apart: both are written as application/problem+json, and ProblemDetails keeps any member as extension data, "
            + "so errors is no evidence. The client hands out both untold: TypeScript types the body as their union, .NET as ProblemDetails, "
            + "whose Extensions hold the errors of a validation problem. "
            + "To have the client tell them apart, make the backend write a member into both that says which one it is, and declare it under "
            + "responses.problemDiscriminator in signweave.yaml (property, problem, validation); "
            + "see \"A plain problem or a validation problem\" in the responses reference.");
    }

    /// <remarks>
    /// Every arm with several bodies is an arm of a result (<see cref="RestResults.IsResult"/>), so
    /// its forms have a place for their kind. An arm whose body may be null is split as well: the
    /// JSON <c>null</c> (or no body) is a JSON kind of its own, which no form that can be split has,
    /// and arrives as the arm without a kind.
    /// </remarks>
    private static RestResponse Decide(RestResponse arm, Analysis analysis, Action<string> warn)
    {
        if (arm.BodyTypes.Count < 2)
            return arm;

        var names = string.Join(", ", arm.BodyTypes.Select(ClientName));
        const string Fallback = "TypeScript clients type the body as a union of them; .NET clients fall back to JsonElement.";
        if (arm.BodyTypes.Any(t => t is BinaryRef))
        {
            warn($"status {arm.StatusCode} declares a file and other bodies ({names}), which a client cannot tell apart: the arm is read as a file. "
                + "Declare a file and a JSON body for different statuses.");
            return arm;
        }

        var remaining = arm.BodyTypes.ToList();
        var forms = new List<BodyForm>();
        while (remaining.Count > 1)
        {
            var next = analysis.NextTest(remaining);
            if (next is not var (form, test))
            {
                // Why a type may have any member, where another type can stand for it.
                var open = remaining.Select(analysis.WhyOpen).OfType<string>().Select(reason => " " + char.ToUpperInvariant(reason[0]) + reason[1..] + ".");
                warn($"status {arm.StatusCode} declares different bodies ({string.Join(", ", remaining.Select(ClientName))}) that a client cannot tell apart: "
                    + "they are of one JSON kind, no member has values that differ between them, no member one of them always writes is missing from the others "
                    + "(a type with extension data, a dictionary, or a type with derived types may have any member: the server writes the run-time type of a body), "
                    + "and the content type does not separate them. "
                    + $"{Fallback} To make them distinguishable, give each a member the others do not have and that is always written, or an enum member "
                    + "with values of its own, seal a type that has derived types, or use one body type for the status."
                    + string.Concat(open));
                return arm;
            }
            forms.Add(new BodyForm { Type = form, Test = test });
            remaining.Remove(form);
        }
        // The last form is tested as well where it has a test of its own; a body that fits none of
        // the forms is then the catch-all arm's. Only a form without one is the default. A test
        // by values is not passed by every body of its form (a value no member has, 0 of an enum
        // written as a number), so such a body reaches the last test: that test has to exclude it.
        var partial = forms.Where(f => f.Test is MemberValuesTest).Select(f => f.Type).ToList();
        forms.Add(new BodyForm { Type = remaining[0], Test = analysis.OwnTest(remaining[0], partial) });
        return arm with { Forms = forms };
    }

    /// <summary>A body type by the name the backend, and the .NET client, give it (<c>ErrorInfo</c>, <c>List&lt;int&gt;</c>).</summary>
    internal static string ClientName(TypeRef type) => type switch
    {
        NamedTypeRef named => TypeRegistry.NameOf(named.Target)[(TypeRegistry.NameOf(named.Target).LastIndexOfAny(['.', '+']) + 1)..].Split('<')[0].Split('`')[0]
            + (named.TypeArguments.Count == 0 ? "" : "<" + string.Join(", ", named.TypeArguments.Select((a, i) => ClientName(a) + (named.NullableArguments.Contains(i) ? "?" : ""))) + ">"),
        PrimitiveRef primitive => primitive.Kind switch
        {
            PrimitiveKind.Boolean => "bool",
            PrimitiveKind.String => "string",
            PrimitiveKind.Byte => "byte",
            PrimitiveKind.SByte => "sbyte",
            PrimitiveKind.Int16 => "short",
            PrimitiveKind.UInt16 => "ushort",
            PrimitiveKind.Int32 => "int",
            PrimitiveKind.UInt32 => "uint",
            PrimitiveKind.Int64 => "long",
            PrimitiveKind.UInt64 => "ulong",
            PrimitiveKind.Single => "float",
            PrimitiveKind.Double => "double",
            PrimitiveKind.Decimal => "decimal",
            PrimitiveKind.Bytes => "byte[]",
            PrimitiveKind.Object => "object",
            var kind => kind.ToString(),
        },
        ArrayTypeRef array => ClientName(array.Element) + "[]",
        ListTypeRef list => (list.Shape == CollectionShape.Set ? "HashSet<" : "List<") + ClientName(list.Element) + ">",
        MapTypeRef map => $"Dictionary<{ClientName(map.Key)}, {ClientName(map.Value)}>",
        BinaryRef => "file",
        _ => type.ToString() ?? "?",
    };

    /// <summary>Whether the member of the record or of a base of it is a reference without nullable annotations.</summary>
    private static bool IsUnannotated(TypeRegistry registry, RecordType record, FieldShape field)
    {
        for (var type = registry.SymbolFor(record.Id) as INamedTypeSymbol; type is not null; type = type.BaseType)
        {
            foreach (var member in type.GetMembers(field.Name))
            {
                if (member is IPropertySymbol property)
                    return NullabilityAnalyzer.IsUnannotatedReference(property.Type);
                if (member is IFieldSymbol declared)
                    return NullabilityAnalyzer.IsUnannotatedReference(declared.Type);
            }
        }
        return false;
    }

    /// <param name="model">The model, whose types the tests read.</param>
    /// <param name="problemJson">The bodies the framework writes as <c>application/problem+json</c>.</param>
    /// <param name="errorsMissing">The validation problems whose answer may arrive without <c>errors</c> (<see cref="TypeRegistry.ValidationErrorsMissing"/>).</param>
    /// <param name="membersMissing">The problems of the backend's own whose answer may arrive without their own members (<see cref="TypeRegistry.ProblemMembersMissing"/>).</param>
    /// <param name="unannotated">Whether the code of the record's field says nothing about null (#354).</param>
    /// <param name="whyOpen">Why an instance of another type may stand for the type of this id; null where none can (<see cref="DerivedTypes.WhyOpen"/>).</param>
    private sealed class Analysis(Model model, IReadOnlySet<TypeRef> problemJson, IReadOnlySet<TypeRef> errorsMissing, IReadOnlySet<TypeRef> membersMissing, Func<RecordType, FieldShape, bool> unannotated, Func<string, string?> whyOpen)
    {
        private readonly Dictionary<string, TypeDefinition> _types = model.Types.ToDictionary(t => t.Id.Value, StringComparer.Ordinal);

        /// <summary>The first form of <paramref name="forms"/> that a test separates from all the others, with that test; the strongest evidence first.</summary>
        public (TypeRef Form, BodyTest Test)? NextTest(IReadOnlyList<TypeRef> forms)
        {
            var evidence = new Func<TypeRef, IReadOnlyList<TypeRef>, BodyTest?>[] { KindTest, ValuesTest, MemberTest, ProblemTest };
            foreach (var test in evidence)
            {
                foreach (var form in forms)
                {
                    if (test(form, forms.Where(f => !ReferenceEquals(f, form)).ToList()) is { } found)
                        return (form, found);
                }
            }
            return null;
        }

        /// <summary>
        /// A test of its own for the form that is tested last, which every body of it passes: a
        /// member it always writes, an enum member's values, the problem content type, or a JSON
        /// kind other than an object's. It also has to exclude the bodies of the forms before it
        /// that a test by values leaves through (<paramref name="partial"/>). Null for an object
        /// without such a test, which is told apart only by not being the others: the default form.
        /// </summary>
        public BodyTest? OwnTest(TypeRef form, IReadOnlyList<TypeRef> partial)
            => MemberTest(form, partial) ?? ValuesTest(form, partial) ?? ProblemTest(form, partial)
                ?? ((Kinds(form) & JsonKinds.Object) == 0 ? KindTest(form, partial) : null);

        private BodyTest? KindTest(TypeRef form, IReadOnlyList<TypeRef> others)
        {
            var kinds = Kinds(form);
            return kinds != JsonKinds.Any && others.All(o => (Kinds(o) & kinds) == 0) ? new JsonKindTest(kinds) : null;
        }

        private BodyTest? ValuesTest(TypeRef form, IReadOnlyList<TypeRef> others)
        {
            if (Record(form) is not { } record || !IsObjectOnly(form))
                return null;
            foreach (var field in AlwaysWritten(record, form))
            {
                var name = WireName(record, field);
                if (Values(record, field) is not { } values)
                    continue;
                var separates = others.All(o => Record(o) is { } other
                    && IsObjectOnly(o)
                    && AlwaysWritten(other, o).FirstOrDefault(f => string.Equals(WireName(other, f), name, StringComparison.OrdinalIgnoreCase)) is { } theirs
                    && Values(other, theirs) is { } their
                    && !values.Strings.Intersect(their.Strings, StringComparer.Ordinal).Any()
                    && !values.Numbers.Intersect(their.Numbers).Any());
                if (separates)
                    return new MemberValuesTest(name, values.Strings, values.Numbers);
            }
            return null;
        }

        private BodyTest? MemberTest(TypeRef form, IReadOnlyList<TypeRef> others)
        {
            if (Record(form) is not { } record || !IsObjectOnly(form))
                return null;
            foreach (var field in AlwaysWritten(record, form))
            {
                var name = WireName(record, field);
                // Another form is no object, or a closed one without the member.
                var separates = others.All(o => (Kinds(o) & JsonKinds.Object) == 0
                    || (Record(o) is { } other && IsClosed(other) && IsObjectOnly(o) && AllFields(other).All(f => !string.Equals(WireName(other, f), name, StringComparison.OrdinalIgnoreCase))));
                if (separates)
                    return new MemberTest(name);
            }
            return null;
        }

        private BodyTest? ProblemTest(TypeRef form, IReadOnlyList<TypeRef> others)
            => problemJson.Contains(form) && IsProblem(form) && others.All(o => !IsProblem(o) && Kinds(o) != JsonKinds.Any)
                ? new ProblemContentTypeTest()
                : null;

        private RecordType? Record(TypeRef type)
            => type is NamedTypeRef { TypeArguments.Count: 0 } named && _types.GetValueOrDefault(named.Target.Value) is RecordType record ? record : null;

        private bool IsObjectOnly(TypeRef type) => Kinds(type) == JsonKinds.Object;

        /// <summary>
        /// A record that has no member it does not declare: no instance of another type can stand
        /// for it (sealed, a struct, or no type of the source derives from it; ADR 0038, addendum),
        /// and without extension data, neither its own nor a base's. The server writes the run-time
        /// type of a body (<c>RuntimeTypePremiseTests</c>), so an instance of a derived type may
        /// have any member, a record's as well.
        /// </summary>
        private bool IsClosed(RecordType record) => whyOpen(record.Id.Value) is null && !HasExtensionData(record);

        /// <summary>
        /// Why an object form may carry any member because another type can stand for it, for the
        /// text of <c>SW2004</c>; null for any other form, and for one with extension data, which
        /// is open whatever stands for it.
        /// </summary>
        public string? WhyOpen(TypeRef form)
            => Record(form) is { } record && !HasExtensionData(record) ? whyOpen(record.Id.Value) : null;

        private bool HasExtensionData(RecordType record)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (RecordType? current = record; current is not null && seen.Add(current.Id.Value);)
            {
                if (current.AdditionalProperties is not null)
                    return true;
                current = current.BaseType is { } baseId ? _types.GetValueOrDefault(baseId.Value) as RecordType : null;
            }
            return false;
        }

        /// <summary>A <c>ProblemDetails</c>, a validation problem, or a type that derives from one.</summary>
        private bool IsProblem(TypeRef type)
        {
            if (type is not NamedTypeRef named)
                return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var id = named.Target.Value; seen.Add(id);)
            {
                if (ProblemIds.Contains(id))
                    return true;
                if (_types.GetValueOrDefault(id) is not RecordType { BaseType: { } baseId })
                    return false;
                id = baseId.Value;
            }
            return false;
        }

        public JsonKinds Kinds(TypeRef type) => type switch
        {
            PrimitiveRef { Kind: PrimitiveKind.Boolean } => JsonKinds.Boolean,
            PrimitiveRef { Kind: PrimitiveKind.Object } => JsonKinds.Any,
            PrimitiveRef
            {
                Kind: PrimitiveKind.String or PrimitiveKind.Guid or PrimitiveKind.Uri or PrimitiveKind.DateTime or PrimitiveKind.DateTimeOffset
                or PrimitiveKind.DateOnly or PrimitiveKind.TimeOnly or PrimitiveKind.TimeSpan or PrimitiveKind.Bytes
            } => JsonKinds.String,
            PrimitiveRef => JsonKinds.Number,
            ArrayTypeRef or ListTypeRef => JsonKinds.Array,
            MapTypeRef => JsonKinds.Object,
            NamedTypeRef named => _types.GetValueOrDefault(named.Target.Value) switch
            {
                EnumType { WireFormat: StringEnumWireFormat, IsFlags: true } => JsonKinds.String | JsonKinds.Number,
                EnumType { WireFormat: StringEnumWireFormat } => JsonKinds.String,
                EnumType => JsonKinds.Number,
                RecordType or UnionType => JsonKinds.Object,
                AliasType alias => Kinds(alias.Target),
                _ => JsonKinds.Any,
            },
            _ => JsonKinds.Any,
        };

        /// <summary>The fields of a record and of its bases, base-most first.</summary>
        private IReadOnlyList<FieldShape> AllFields(RecordType record)
        {
            var chain = new List<RecordType>();
            for (RecordType? current = record; current is not null && !chain.Contains(current);)
            {
                chain.Insert(0, current);
                current = current.BaseType is { } baseId ? _types.GetValueOrDefault(baseId.Value) as RecordType : null;
            }
            return TypeShapes.Merge(chain.SelectMany(r => r.Fields));
        }

        /// <summary>
        /// The fields whose key the server always writes, and never as null, for the body
        /// <paramref name="form"/> of an arm. A reference without nullable annotations counts as
        /// well, although it may be null (#354): its key is there all the same, and the client
        /// looks for nothing else. The <c>errors</c> of a validation problem, its own
        /// subclasses included, count where the type has them optional (#343, #345) but this
        /// answer is written with them: everywhere but in an arm whose answer may lack them
        /// (<see cref="TypeRegistry.ValidationErrorsMissing"/>). Likewise the members of a problem
        /// of the backend's own that the problem writer may drop (#352): they count where this
        /// answer is written with them, everywhere but in an arm whose answer may lack them
        /// (<see cref="TypeRegistry.ProblemMembersMissing"/>).
        /// </summary>
        private IEnumerable<FieldShape> AlwaysWritten(RecordType record, TypeRef form)
        {
            var errorsWritten = IsValidationProblem(record) && !errorsMissing.Contains(form);
            var membersWritten = !membersMissing.Contains(form);
            return AllFields(record).Where(f => f.IsWrittenByServer && (!f.IsNullable || unannotated(record, f))
                && (!f.MayBeOmittedByServer
                    || (errorsWritten && f.WireName == "errors" && f.Type is MapTypeRef)
                    || (membersWritten && f.MayBeDroppedByServer)));
        }

        /// <summary>The framework's <c>HttpValidationProblemDetails</c>, or a type that derives from it (<c>ValidationProblemDetails</c> too).</summary>
        private bool IsValidationProblem(RecordType record)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (RecordType? current = record; current is not null && seen.Add(current.Id.Value);)
            {
                if (current.Id == WellKnownTypes.HttpValidationProblemDetailsId)
                    return true;
                current = current.BaseType is { } baseId ? _types.GetValueOrDefault(baseId.Value) as RecordType : null;
            }
            return false;
        }

        private string WireName(RecordType record, FieldShape field)
            => field.WireName ?? JsonNaming.Apply(field.Name, model.Serialization.Of(record).PropertyNaming);

        /// <summary>The values a field of an enum type is written with; null for any other field and for a flags enum.</summary>
        private (IReadOnlyList<string> Strings, IReadOnlyList<long> Numbers)? Values(RecordType record, FieldShape field)
        {
            if (field.Type is not NamedTypeRef { TypeArguments.Count: 0 } named || _types.GetValueOrDefault(named.Target.Value) is not EnumType { IsFlags: false } enumType)
                return null;
            var format = field.EnumWireFormat ?? enumType.WireFormat;
            return format switch
            {
                StringEnumWireFormat naming => (enumType.Members.Select(m => m.ExplicitWireName ?? JsonNaming.Apply(m.Name, naming.Naming)).ToList(), []),
                _ => ([], enumType.Members.Select(m => (long)enumType.NumberOf(m)).ToList()),
            };
        }
    }
}
