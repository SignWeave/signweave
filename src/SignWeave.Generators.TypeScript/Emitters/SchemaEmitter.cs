using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// Renders schema.ts from <see cref="Model.Types"/>: records → interfaces,
/// enums → const objects and types of their values, unions → discriminated unions, generics
/// preserved.
/// <para>
/// A type is emitted in the shape of the direction it is used in (ADR 0033): the request shape
/// where it is only sent, else the response shape. A type with two shapes is emitted in both,
/// the response shape under its name and the request shape right after it under its name with
/// <see cref="TypeNameResolver.RequestSuffix"/>.
/// </para>
/// </summary>
internal static class SchemaEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("schema");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["body"] = body;
        ctx.PushGlobal(so);

        var rendered = template.Render(ctx);
        return new EmittedFile("schema.ts", rendered);
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();

        // P3: build the set of owned type IDs so TypeRenderer can fall back to
        // `unknown` for any NamedTypeRef whose target is an external/unmapped type.
        var ownedIds = new HashSet<TypeId>(model.Types.Select(t => t.Id));
        var typeNames = TypeNameResolver.For(model);

        // A polymorphic hierarchy is represented in the IR as two sibling
        // TypeDefinitions: a RecordType for the abstract base (id = "Foo") and
        // a UnionType for the discriminated union (id = "Foo:union"). In
        // TypeScript the UnionType takes the exported identifier; also
        // emitting the base record as an interface would produce TS2300
        // duplicate identifier. Collect those bases and skip them below.
        var shadowedBases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var union in model.Types.OfType<UnionType>())
            shadowedBases.Add(StripUnionSuffix(union.Id.Value));

        // Map every record's own id to its RecordType, so a variant can look up its base's
        // *own* fields.
        var recordsById = model.Types.OfType<RecordType>()
            .ToDictionary(r => r.Id.Value, r => r, StringComparer.Ordinal);

        var enumsById = model.Types.OfType<EnumType>()
            .ToDictionary(e => e.Id.Value, e => e, StringComparer.Ordinal);

        // Record TypeId → the TypeId of its base, so a record's interface has the fields of its
        // whole base chain: RecordType.Fields holds only the record's own members (#92). The chain
        // is the records' own: a variant of a union whose variant is a union itself has two
        // unions above it and one base, the nearer (#67).
        var baseOfVariant = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var record in recordsById.Values)
        {
            if (record.BaseType is { } plainBase && recordsById.ContainsKey(plainBase.Value))
                baseOfVariant.TryAdd(record.Id.Value, plainBase.Value);
        }

        foreach (var union in model.Types.OfType<UnionType>())
        {
            // A base that lists itself is a variant of its own union, not its own base (#293).
            foreach (var variant in union.Variants.Where(v => v.Target.Value != StripUnionSuffix(union.Id.Value)))
                baseOfVariant.TryAdd(variant.Target.Value, StripUnionSuffix(union.Id.Value));
        }

        var unions = new UnionShapes(shadowedBases, recordsById, baseOfVariant, enumsById, ownedIds, typeNames, model);

        // A query object's optional member takes an explicit undefined, which the client leaves
        // out like a missing key (#262).
        var boundOnly = TypeShapes.BoundOnly(model);
        var nonEmpty = QueryObjectFields.NonEmptyFields(model);

        foreach (var type in model.Types)
        {
            switch (type)
            {
                case RecordType record when shadowedBases.Contains(record.Id.Value):
                    // Base of a polymorphic hierarchy — the UnionType carries the name.
                    break;
                case RecordType record:
                    foreach (var direction in ShapesOf(record, typeNames))
                        // A type only hubs use is named with the hubs' policy (ADR 0036).
                        AppendRecord(
                            sb, record, direction, model.Serialization.Of(record).PropertyNaming, typeNames, ownedIds, baseOfVariant, recordsById, enumsById,
                            acceptsUndefined: direction == TypeDirections.Sent && boundOnly.Contains(record.Id.Value), nonEmpty);
                    break;
                case EnumType enumType:
                    AppendEnum(sb, enumType, typeNames);
                    break;
                case UnionType union:
                    foreach (var direction in ShapesOf(union, typeNames))
                        AppendUnion(sb, union, direction, typeNames, unions);
                    break;
                case AliasType alias:
                    foreach (var direction in ShapesOf(alias, typeNames))
                        AppendAlias(sb, alias, direction, typeNames, ownedIds);
                    break;
                    // PrimitiveType: skip — primitives are inlined via TypeRenderer.
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// The shapes a type is emitted in, each named by its direction: both for a type with two
    /// shapes, the response shape first; the request shape for a type that is only sent; none
    /// for a record that is only a base; else the response shape.
    /// </summary>
    private static TypeDirections[] ShapesOf(TypeDefinition type, TypeNameResolver typeNames)
    {
        // A record that is only a base is named by nothing: its fields are in the interfaces of
        // the records derived from it, which are flattened.
        if (typeNames.Shapes.IsOnlyABase(type))
            return [];
        if (typeNames.Shapes.HasTwoShapes(type.Id))
            return [TypeDirections.Received, TypeDirections.Sent];
        return [type.Directions == TypeDirections.Sent ? TypeDirections.Sent : TypeDirections.Received];
    }

    private static void AppendRecord(
        StringBuilder sb,
        RecordType record,
        TypeDirections direction,
        NamingConvention propertyNaming,
        TypeNameResolver typeNames,
        HashSet<TypeId> ownedIds,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, RecordType> recordsById,
        IReadOnlyDictionary<string, EnumType> enumsById,
        bool acceptsUndefined,
        HashSet<(string Record, string Field)> nonEmpty)
    {
        DocComments.Append(sb, record.XmlDoc, record.Obsolete);

        var name = typeNames.Resolve(record.Id, direction);
        sb.Append("export interface ").Append(name);

        // A polymorphic union variant's own RecordType.Fields only holds its *own* members —
        // fields declared on the (shadowed, unemitted) base interface must be merged in here,
        // or the variant's interface silently loses them on the wire contract.
        var baseFields = baseOfVariant.TryGetValue(record.Id.Value, out var baseTypeId)
            ? GetBaseFields(baseTypeId, baseOfVariant, recordsById)
            : [];
        // A field the record redeclares stands in for the base's (ADR 0033).
        var allFields = TypeShapes.Merge(baseFields.Concat(record.Fields));
        // The fields of this shape: what the server reads where the type is sent, what it writes
        // where the type is received, and optional as that direction has it (ADR 0033).
        var fields = allFields.Where(f => TypeShapes.IsIn(f, direction)).ToList();
        var extra = FindAdditionalProperties(record, baseOfVariant, recordsById);

        if (record.TypeParameters.Count > 0)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var type in fields.Select(f => f.Type).Concat(extra is null ? [] : [extra.ValueType]))
                CollectTypeParameters(type, used, ownedIds);
            sb.Append('<').Append(string.Join(", ", TypeParameterNames(record.TypeParameters, used))).Append('>');
        }

        sb.AppendLine(" {");

        foreach (var field in fields)
        {
            var doc = WithBytesNote(field.XmlDoc, field.Type);
            // A collection the client refuses empty says so where the caller sees it (#275).
            if (direction == TypeDirections.Sent && nonEmpty.Contains((record.Id.Value, field.Name)))
                doc = WithNote(doc, QueryObjectFields.NonEmptyNote);
            DocComments.Append(sb, doc, obsolete: null, indent: "    ");
            sb.Append("    ").Append(FieldMember(field, direction, propertyNaming, typeNames, ownedIds, enumsById, acceptsUndefined)).AppendLine(";");
        }

        // Additional properties (ADR 0016) sit at the top level of the JSON object. The client
        // parses with `JSON.parse(...) as T`, so they can only be an index signature; derived
        // interfaces repeat it because their base fields are flattened in, not inherited.
        if (extra is not null)
            sb.Append("    [key: string]: ").Append(TypeRenderer.Render(extra.ValueType, typeNames, ownedIds, direction)).AppendLine(";");

        sb.AppendLine("}").AppendLine();
    }

    /// <summary>
    /// The names of an interface's type parameters (#301). One that no member of the interface
    /// uses gets a leading underscore: <c>noUnusedParameters</c> and <c>noUnusedLocals</c> report
    /// an unused type parameter (TS6133), and skip a name that starts with one. A type parameter
    /// is unused where the backend's type does not use it, or where this shape leaves out the
    /// members that do. Its name is no part of what a caller writes (<c>Marker&lt;number&gt;</c>).
    /// </summary>
    private static IEnumerable<string> TypeParameterNames(IReadOnlyList<TypeParameter> parameters, HashSet<string> used)
    {
        var names = parameters.Select(p => TsSyntax.TypeParameter(p.Name)).ToList();
        var taken = new HashSet<string>(names, StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
        {
            if (used.Contains(parameters[i].Name) || names[i].StartsWith('_'))
                continue;
            var name = "_" + names[i];
            while (!taken.Add(name))
                name = "_" + name;
            names[i] = name;
        }
        return names;
    }

    /// <summary>
    /// Adds the names of the type parameters that <paramref name="type"/> has where
    /// <see cref="TypeRenderer"/> writes it: not in a map's key, which is <c>string</c>, nor in
    /// the arguments of a type that is not emitted, which is <c>unknown</c>.
    /// </summary>
    private static void CollectTypeParameters(TypeRef type, HashSet<string> names, HashSet<TypeId> ownedIds)
    {
        switch (type)
        {
            case TypeParameterRef parameter:
                names.Add(parameter.Name);
                break;
            case NamedTypeRef named when ownedIds.Contains(named.Target):
                foreach (var argument in named.TypeArguments)
                    CollectTypeParameters(argument, names, ownedIds);
                break;
            case ArrayTypeRef array:
                CollectTypeParameters(array.Element, names, ownedIds);
                break;
            case ListTypeRef list:
                CollectTypeParameters(list.Element, names, ownedIds);
                break;
            case MapTypeRef map:
                CollectTypeParameters(map.Value, names, ownedIds);
                break;
        }
    }

    /// <summary>
    /// The field's summary, with a sentence that says what a <c>string</c> holds where the
    /// server has bytes (#171): the type alone would not tell them from any other text.
    /// </summary>
    private static string? WithBytesNote(string? summary, TypeRef type)
    {
        var note = type switch
        {
            PrimitiveRef { Kind: PrimitiveKind.Bytes } => "Bytes as Base64 text.",
            _ when ContainsBytes(type) => "Each string is bytes as Base64 text.",
            _ => null,
        };
        if (note is null)
            return summary;
        return string.IsNullOrWhiteSpace(summary) ? note : summary.TrimEnd() + " " + note;
    }

    private static bool ContainsBytes(TypeRef type) => type switch
    {
        PrimitiveRef { Kind: PrimitiveKind.Bytes } => true,
        ArrayTypeRef array => ContainsBytes(array.Element),
        ListTypeRef list => ContainsBytes(list.Element),
        MapTypeRef map => ContainsBytes(map.Value),
        _ => false,
    };

    private static AdditionalProperties? FindAdditionalProperties(
        RecordType record,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, RecordType> recordsById)
    {
        for (RecordType? current = record; current is not null;)
        {
            if (current.AdditionalProperties is { } extra)
                return extra;
            current = baseOfVariant.TryGetValue(current.Id.Value, out var baseId) && recordsById.TryGetValue(baseId, out var baseRecord)
                ? baseRecord
                : null;
        }

        return null;
    }

    /// <summary>
    /// Returns the base record's own fields, recursively preceded by whatever its own base
    /// contributes, so multi-level polymorphic hierarchies flatten correctly. Empty when the
    /// base declares no fields of its own.
    /// </summary>
    private static IReadOnlyList<FieldShape> GetBaseFields(
        string baseTypeId,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, RecordType> recordsById)
    {
        if (!recordsById.TryGetValue(baseTypeId, out var baseRecord))
            return [];

        var grandBaseFields = baseOfVariant.TryGetValue(baseRecord.Id.Value, out var grandBaseTypeId)
            ? GetBaseFields(grandBaseTypeId, baseOfVariant, recordsById)
            : [];

        return grandBaseFields.Count > 0 ? grandBaseFields.Concat(baseRecord.Fields).ToList() : baseRecord.Fields;
    }

    /// <summary>
    /// The field's type when a property-level converter writes its enum differently from the enum's
    /// own format (ADR 0023): the values on the wire at this field, as a literal union. Null when the
    /// field keeps the enum's format.
    /// </summary>
    private static string? EnumAtUseSite(FieldShape field, IReadOnlyDictionary<string, EnumType> enumsById)
    {
        if (field.EnumWireFormat is not { } format
            || field.Type is not NamedTypeRef named
            || !enumsById.TryGetValue(named.Target.Value, out var enumType))
        {
            return null;
        }

        return (format, enumType.WireFormat) switch
        {
            // A combination of flags is no member: names joined, or any number (#236).
            (StringEnumWireFormat, StringEnumWireFormat { Naming: NamingConvention.AsWritten }) when enumType.IsFlags => null,
            (StringEnumWireFormat, _) when enumType.IsFlags => "string | number",
            (IntegerEnumWireFormat, StringEnumWireFormat) when enumType.IsFlags => "number",
            (IntegerEnumWireFormat, IntegerEnumWireFormat) => null,
            // A number JavaScript does not have is no literal (#234).
            (IntegerEnumWireFormat, _) when enumType.Members.Any(m => !EnumType.IsExactDouble(enumType.NumberOf(m))) => "number",
            (IntegerEnumWireFormat, _) => string.Join(" | ", enumType.Members.Select(m => enumType.NumberOf(m).ToString(System.Globalization.CultureInfo.InvariantCulture))),
            // A property-level string converter writes the names as written, explicit names first.
            (StringEnumWireFormat, StringEnumWireFormat { Naming: NamingConvention.AsWritten }) => null,
            (StringEnumWireFormat, _) => string.Join(" | ", enumType.Members.Select(m => TsSyntax.Quoted(m.ExplicitWireName ?? m.Name))),
            _ => null,
        };
    }

    /// <summary>
    /// The names a binding of strict mode cannot have. An enum may be called so (#243): a string
    /// enum is a type alias, which can; an integer enum, whose names are a const, fails extraction.
    /// </summary>
    private static readonly HashSet<string> StrictModeBindings = new(StringComparer.Ordinal) { "arguments", "eval" };

    private static void AppendEnum(StringBuilder sb, EnumType enumType, TypeNameResolver typeNames)
    {
        var name = typeNames.Resolve(enumType.Id);
        if (enumType.WireFormat is StringEnumWireFormat)
        {
            AppendStringEnum(sb, enumType, name);
            return;
        }

        DocComments.Append(sb, enumType.XmlDoc, enumType.Obsolete);

        switch (enumType.WireFormat)
        {
            case IntegerEnumWireFormat:
                // A const object for the names and a type for the numbers (#211, ADR 0023): callers
                // write `Priority.Low` as with an enum, and nothing in it needs more than erasing
                // the types, which a `const enum` does (erasableSyntaxOnly, isolatedModules).
                sb.Append("export const ").Append(name).AppendLine(" = {");
                var exact = true;
                foreach (var member in enumType.Members)
                {
                    var number = enumType.NumberOf(member);
                    var text = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    if (!EnumType.IsExactDouble(number))
                    {
                        // No double is this number: the literal would be a neighbour, and so is
                        // what JSON.parse makes of the server's (#234, SW4006). A number a
                        // double has stays, however large: 2^60 is read as 2^60.
                        exact = false;
                        sb.Append("    // ").Append(member.Name).Append(" = ").Append(text).AppendLine(": JavaScript has no such number, left out (SW4006).");
                        continue;
                    }

                    DocComments.Append(sb, member.XmlDoc, obsolete: null, indent: "    ");
                    sb.Append("    ").Append(TsSyntax.Key(member.Name)).Append(": ").Append(text).AppendLine(",");
                }
                if (enumType.IsFlags && enumType.Members.Any(m => !EnumType.IsSafeInteger(enumType.NumberOf(m))))
                    sb.AppendLine("    // A combination of flags beyond 2^53 loses precision in JavaScript (SW4006).");
                sb.AppendLine("} as const;");
                DocComments.Append(sb, enumType.Members.Count == 0 ? WithNote(enumType.XmlDoc, NoMembersNote) : enumType.XmlDoc, enumType.Obsolete);
                // A combination of flags is the number of no member, so a flags enum is any number;
                // and so is an enum with a member that was left out, whose rounded number arrives.
                // An enum without members has no number of its own, and its values are numbers all
                // the same (#378): `keyof` of the empty object would be `never`.
                sb.Append("export type ").Append(name).Append(" = ")
                  .Append(enumType.IsFlags || !exact || enumType.Members.Count == 0 ? "number" : $"(typeof {name})[keyof typeof {name}]").AppendLine(";").AppendLine();
                break;
        }
    }

    /// <summary>
    /// An enum the server writes by name: a const object with its wire names under the member
    /// names, and the union of the wire names as a type of the same name (#370). The object is
    /// what an integer enum has (#211), so a caller lists the values at run time
    /// (<c>Object.values(Tide)</c>) and writes <c>Tide.Low</c> either way. The type stays the union
    /// it was, so nothing that names it changes, and an import that only names the type keeps
    /// nothing of the object in a bundle.
    /// </summary>
    private static void AppendStringEnum(StringBuilder sb, EnumType enumType, string name)
    {
        // An enum called so keeps the type alone: a const cannot be (#243).
        if (!StrictModeBindings.Contains(name))
        {
            // A combination of flags is no member: the object has the names a combination is made of (#236).
            DocComments.Append(sb, enumType.IsFlags ? WithNote(enumType.XmlDoc, FlagsMembersNote) : enumType.XmlDoc, enumType.Obsolete);
            sb.Append("export const ").Append(name).AppendLine(" = {");
            foreach (var member in enumType.Members)
            {
                DocComments.Append(sb, member.XmlDoc, obsolete: null, indent: "    ");
                // A C# name is an identifier; `__proto__` is computed, or it would set the prototype.
                sb.Append("    ").Append(TsSyntax.LiteralPropertyKey(member.Name)).Append(": ").Append(TsSyntax.Quoted(member.WireName)).AppendLine(",");
            }
            sb.AppendLine("} as const;");
        }

        if (enumType.IsFlags)
        {
            // A combination of flags is the names of its members joined by ", ", in any order and
            // case when it is read; a value no names stand for is its number (#236).
            DocComments.Append(sb, WithNote(enumType.XmlDoc, FlagsNote(enumType.Members.Select(m => m.WireName))), enumType.Obsolete);
            sb.Append("export type ").Append(name).AppendLine(" = string | number;").AppendLine();
            return;
        }

        if (enumType.Members.Count == 0)
        {
            // No member, no name: a union of none is no type (`export type Empty = ;`, #378), and
            // the server writes a value no name stands for as its number.
            DocComments.Append(sb, WithNote(enumType.XmlDoc, NoMembersNote), enumType.Obsolete);
            sb.Append("export type ").Append(name).AppendLine(" = number;").AppendLine();
            return;
        }

        if (enumType.Members.Any(m => !string.IsNullOrWhiteSpace(m.XmlDoc)))
        {
            // A union of strings has no place for a member's doc: the type's lists them (#165).
            DocComments.AppendLines(sb, enumType.XmlDoc, enumType.Members
                .Where(m => !string.IsNullOrWhiteSpace(m.XmlDoc))
                .Select(m => $"- `{TsSyntax.Quoted(m.WireName)}`: {m.XmlDoc}"), enumType.Obsolete);
        }
        else
        {
            DocComments.Append(sb, enumType.XmlDoc, enumType.Obsolete);
        }

        sb.Append("export type ").Append(name).Append(" = ");
        sb.Append(string.Join(" | ", enumType.Members.Select(m => TsSyntax.Quoted(m.WireName))));
        sb.AppendLine(";").AppendLine();
    }

    /// <summary>What an enum without members holds (#378).</summary>
    private const string NoMembersNote = "The enum has no members: a value is a number.";

    /// <summary>What the object of a <c>[Flags]</c> enum written as names holds (#236, #370).</summary>
    private const string FlagsMembersNote
        = "The names of the members. A value is the names of the members that are set, joined by \", \", or a number.";

    /// <summary>What a <c>[Flags]</c> enum written as names holds (#236), with the names of its members.</summary>
    private static string FlagsNote(IEnumerable<string> names)
        => "Flags: the names of the members that are set, joined by \", \", or the number of a value no names stand for. The names: "
           + string.Join(", ", names.Select(TsSyntax.Quoted)) + ".";

    private static string WithNote(string? summary, string note)
        => string.IsNullOrWhiteSpace(summary) ? note : summary.TrimEnd() + " " + note;

    /// <summary>
    /// A union of the shapes its discriminators stand for (ADR 0010, addendum). The serializer
    /// writes a variant with its own fields, under the discriminator of the declared base, so an
    /// arm is the variant's interface, or, for a variant that is a union itself, that variant's
    /// own record shape: it is written as itself there, never with its own variants'
    /// discriminators. A base that can be a value of its own (not abstract, or falling back to
    /// itself for a type it does not list) is an arm without the discriminator.
    /// </summary>
    private static void AppendUnion(StringBuilder sb, UnionType union, TypeDirections direction, TypeNameResolver typeNames, UnionShapes shapes)
    {
        DocComments.Append(sb, union.XmlDoc, union.Obsolete);
        var name = typeNames.Resolve(union.Id, direction);
        var property = TsSyntax.Key(union.Discriminator.PropertyName);

        // A discriminator is a string or a number on the wire; a variant listed without one is
        // written with its own fields and no discriminator (ADR 0042). The server reads such a
        // value as the base, so that variant is no arm of the request shape: the base, where it
        // can be a value, is.
        var arms = union.Variants
            .Where(variant => direction != TypeDirections.Sent || !TypeShapes.IsReadAsTheBase(union, variant))
            .Select(variant => variant.DiscriminatorKind switch
            {
                DiscriminatorKind.Integer => $"({{ {property}: {variant.Discriminator} }} & {shapes.Arm(variant.Target, direction)})",
                DiscriminatorKind.None => $"({{ {property}?: undefined }} & {shapes.Arm(variant.Target, direction)})",
                _ => $"({{ {property}: {TsSyntax.Quoted(variant.Discriminator)} }} & {shapes.Arm(variant.Target, direction)})",
            })
            .ToList();
        var baseId = StripUnionSuffix(union.Id.Value);
        if (shapes.Record(baseId) is { } head
            && (!head.IsAbstract || union.Discriminator.UnknownDerivedTypes != UnknownDerivedTypeHandling.FailSerialization)
            && union.Variants.All(v => v.Target.Value != baseId))
        {
            arms.Add($"({{ {property}?: undefined }} & {shapes.Inline(head, direction)})");
        }

        // An abstract base whose every variant lacks a discriminator: the server reads no value.
        if (arms.Count == 0)
            arms.Add("never");

        sb.Append("export type ").Append(name).Append(" =");
        for (var i = 0; i < arms.Count; i++)
            sb.AppendLine().Append(i == 0 ? "    " : "    | ").Append(arms[i]);
        sb.AppendLine(";").AppendLine();
    }

    private static string StripUnionSuffix(string id) => id.EndsWith(":union", StringComparison.Ordinal) ? id[..^":union".Length] : id;

    /// <summary>The shapes the arms of a union name.</summary>
    private sealed class UnionShapes(
        HashSet<string> shadowedBases,
        IReadOnlyDictionary<string, RecordType> recordsById,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, EnumType> enumsById,
        HashSet<TypeId> ownedIds,
        TypeNameResolver typeNames,
        Model model)
    {
        public RecordType? Record(string id) => recordsById.GetValueOrDefault(id);

        /// <summary>A variant's interface, or the record shape of a variant that is a union itself.</summary>
        public string Arm(TypeId variant, TypeDirections direction)
            => shadowedBases.Contains(variant.Value) && Record(variant.Value) is { } record
                ? Inline(record, direction)
                : typeNames.Resolve(variant, direction);

        /// <summary>The record's fields, those of its base chain included, as an object type.</summary>
        public string Inline(RecordType record, TypeDirections direction)
        {
            var naming = model.Serialization.Of(record).PropertyNaming;
            var baseFields = baseOfVariant.TryGetValue(record.Id.Value, out var baseTypeId)
                ? GetBaseFields(baseTypeId, baseOfVariant, recordsById)
                : [];
            var members = TypeShapes.Merge(baseFields.Concat(record.Fields))
                .Where(f => TypeShapes.IsIn(f, direction))
                .Select(f => FieldMember(f, direction, naming, typeNames, ownedIds, enumsById))
                .ToList();
            if (FindAdditionalProperties(record, baseOfVariant, recordsById) is { } extra)
                members.Add("[key: string]: " + TypeRenderer.Render(extra.ValueType, typeNames, ownedIds, direction));
            return members.Count == 0 ? "{}" : "{ " + string.Join("; ", members) + " }";
        }
    }

    /// <summary>
    /// A field as a member of an object type: <c>name?: type | null</c>. An optional member of a
    /// record that is only bound from a query or a form takes <c>| undefined</c> as well (#262):
    /// the client leaves such a value out, so an explicit <c>undefined</c> is no other request.
    /// </summary>
    private static string FieldMember(
        FieldShape field, TypeDirections direction, NamingConvention propertyNaming, TypeNameResolver typeNames, HashSet<TypeId> ownedIds,
        IReadOnlyDictionary<string, EnumType> enumsById, bool acceptsUndefined = false)
    {
        // A wire name is whatever the backend says, not always an identifier (#210).
        var nameOut = TsSyntax.Key(Naming.FieldName(field, propertyNaming));
        // The server's numbers are what it writes; it always reads a JSON number (ADR 0042).
        var numbers = direction == TypeDirections.Received ? field.NumberFormat : NumberWireFormat.Number;
        // A request sends the text of a type the backend parses itself (#315).
        var typeExpr = direction == TypeDirections.Sent && field.IsSentAsText
            ? TypeRenderer.Render(TypeShapes.TextOf(field.Type, id => !enumsById.ContainsKey(id.Value)), typeNames, ownedIds, direction, numbers)
            : EnumAtUseSite(field, enumsById) ?? TypeRenderer.Render(field.Type, typeNames, ownedIds, direction, numbers);
        var optional = TypeShapes.IsOptionalIn(field, direction);
        var nullSuffix = (field.IsNullable ? " | null" : "") + (optional && acceptsUndefined ? " | undefined" : "");
        return $"{nameOut}{(optional ? "?" : "")}: {typeExpr}{nullSuffix}";
    }

    private static void AppendAlias(StringBuilder sb, AliasType alias, TypeDirections direction, TypeNameResolver typeNames, HashSet<TypeId> ownedIds)
    {
        DocComments.Append(sb, alias.XmlDoc, alias.Obsolete);
        sb.Append("export type ").Append(typeNames.Resolve(alias.Id, direction))
          .Append(" = ").Append(TypeRenderer.Render(alias.Target, typeNames, ownedIds, direction)).AppendLine(";").AppendLine();
    }
}
