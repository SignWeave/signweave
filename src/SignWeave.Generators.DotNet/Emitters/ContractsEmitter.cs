using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.WireNaming;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Renders Contracts.cs with one declaration per IR <see cref="TypeDefinition"/>:
/// records become positional <c>sealed record</c>s, enums become C# enums with
/// the JSON string converter attribute, polymorphic unions are emitted as the
/// abstract base record carrying [JsonPolymorphic] + [JsonDerivedType] attributes,
/// generic records preserve their type parameters.
/// <para>
/// There is one record per type, whatever the directions it is used in (ADR 0033). A record that
/// is used in one direction only leaves out what does not cross the wire in that direction: a
/// record that is only sent has no property the server never reads, one that is only received
/// none the server never writes.
/// </para>
/// </summary>
internal static class ContractsEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("contracts");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Contracts.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        ObsoleteRendering.AppendPragmaSuppression(sb, model);

        // The owned type IDs, so that CSharpTypeRenderer can fall back to
        // `object` for any NamedTypeRef whose target is a non-framework external type.
        var ownedIds = new HashSet<TypeId>(model.Types.Select(t => t.Id));
        var typeNames = TypeNameResolver.For(model);
        var shapes = TypeShapes.For(model);

        // Build a quick map: TypeId → UnionType (so we know which records have polymorphism wired).
        var unionByBaseId = model.Types.OfType<UnionType>()
            .ToDictionary(u => StripUnionSuffix(u.Id.Value), u => u, StringComparer.Ordinal);

        // Map every record's own id to its RecordType, so a variant can look up its base's
        // *own* fields (needed to forward them through the base constructor call — see
        // AppendRecord/GetBaseForwardedFields).
        var recordsById = model.Types.OfType<RecordType>()
            .ToDictionary(r => r.Id.Value, r => r, StringComparer.Ordinal);

        // Record TypeId → base TypeId, so we can emit `: BaseType` on derived records. The base is
        // the record's own: a variant of two unions (a variant of a variant that is a union
        // itself) derives from the nearer one, as in the backend, which System.Text.Json requires
        // of every type a [JsonDerivedType] lists (#67). Plain inheritance shares the map (#92).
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

        var nonEmpty = NonEmptyFields(model, recordsById);
        var initProperties = InitProperties(model, baseOfVariant, recordsById);
        foreach (var type in model.Types)
        {
            switch (type)
            {
                case RecordType record:
                    AppendRecord(sb, record, unionByBaseId, baseOfVariant, recordsById, typeNames, ownedIds, shapes, model, nonEmpty, initProperties);
                    break;
                case EnumType enumType:
                    AppendEnum(sb, enumType, typeNames, model);
                    break;
                case UnionType:
                    // Handled inline as part of the corresponding RecordType.
                    break;
            }
        }

        return sb.ToString();
    }

    /// <summary>The doc of a collection the client refuses empty (#275), behind the member's own.</summary>
    private static string WithNonEmptyNote(string? doc)
    {
        const string Note = "Must not be empty: an empty collection cannot be sent in a query or a form, and the server requires the key. "
            + "The client throws an ArgumentException for an empty one.";
        return string.IsNullOrWhiteSpace(doc) ? Note : doc.TrimEnd() + " " + Note;
    }

    /// <summary>The doc of an init property the server demands in a JSON body (#293), behind the member's own.</summary>
    private static string WithRequiredInBodyNote(string? doc)
    {
        const string Note = "The server requires this member in a JSON body and answers 400 without it. A query or a form never sends it.";
        return string.IsNullOrWhiteSpace(doc) ? Note : doc.TrimEnd() + " " + Note;
    }

    /// <summary>
    /// The fields that are a collection the server refuses a query without (#275), as (record id,
    /// field name): the record an operation names and the record that declares the field.
    /// </summary>
    private static HashSet<(string Record, string Field)> NonEmptyFields(Model model, IReadOnlyDictionary<string, RecordType> recordsById)
    {
        var found = new HashSet<(string, string)>();
        void Visit(IReadOnlyList<RestQueryMember> members, TypeRef owner)
        {
            foreach (var member in members)
            {
                if (member.Members is { } nested)
                {
                    Visit(nested, member.Type);
                    continue;
                }
                if (member is not { IsRefusedWithoutKey: true, Type: ListTypeRef or ArrayTypeRef } || owner is not NamedTypeRef named)
                    continue;
                for (var id = named.Target.Value; recordsById.TryGetValue(id, out var record); id = record.BaseType?.Value ?? "")
                {
                    found.Add((id, member.Field));
                    if (record.Fields.Any(f => f.Name == member.Field))
                        break;
                }
            }
        }
        foreach (var parameter in model.Rest.SelectMany(r => r.Operations).SelectMany(op => op.Parameters))
        {
            if (parameter.QueryMembers is { } members)
                Visit(members, parameter.Type);
        }
        // An object in a form, sent member by member (#294).
        foreach (var field in model.Rest.SelectMany(r => r.Operations).SelectMany(op => op.Form?.Fields ?? []))
        {
            if (field.Members is { } members)
                Visit(members, field.Type);
        }
        return found;
    }

    private static void AppendRecord(
        StringBuilder sb,
        RecordType record,
        IReadOnlyDictionary<string, UnionType> unionByBaseId,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, RecordType> recordsById,
        TypeNameResolver typeNames,
        HashSet<TypeId> ownedIds,
        TypeShapes shapes,
        Model model,
        HashSet<(string Record, string Field)> nonEmpty,
        IReadOnlySet<(string Record, string Field)> initFields)
    {
        // A record only hubs use is named with the hubs' policy (ADR 0036).
        var propertyNaming = model.Serialization.Of(record).PropertyNaming;
        var optionsNumbers = model.Serialization.Of(record).NumberFormat;
        DocComment.Append(sb, record.XmlDoc, indent: "");
        // The summaries of the properties go here, as <param> entries (#165), once the parameters are known.
        var parameterDocsAt = sb.Length;
        ObsoleteRendering.AppendAttribute(sb, record.Obsolete, indent: "");

        // Polymorphic base: prepend [JsonPolymorphic] + [JsonDerivedType] attributes.
        if (unionByBaseId.TryGetValue(record.Id.Value, out var union))
        {
            // Both are whatever the backend's attributes say, so they are escaped (#210).
            sb.Append("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = ")
              .Append(CSharpLiteral.String(union.Discriminator.PropertyName));
            // What the server does with a type or a discriminator it does not list (ADR 0010, addendum).
            if (union.Discriminator.UnknownDerivedTypes != UnknownDerivedTypeHandling.FailSerialization)
                sb.Append(", UnknownDerivedTypeHandling = global::System.Text.Json.Serialization.JsonUnknownDerivedTypeHandling.").Append(union.Discriminator.UnknownDerivedTypes);
            if (union.Discriminator.IgnoresUnrecognizedDiscriminators)
                sb.Append(", IgnoreUnrecognizedTypeDiscriminators = true");
            sb.AppendLine(")]");

            // A discriminator is a string, a number or none, as on the server (ADR 0042).
            foreach (var variant in union.Variants)
            {
                sb.Append("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(")
                  .Append(typeNames.Resolve(variant.Target))
                  .Append(')')
                  .Append(variant.DiscriminatorKind switch
                  {
                      DiscriminatorKind.None => "",
                      DiscriminatorKind.Integer => ", " + variant.Discriminator,
                      _ => ", " + CSharpLiteral.String(variant.Discriminator),
                  })
                  .AppendLine(")]");
            }
        }

        var name = typeNames.Resolve(record.Id);
        // A polymorphic base is abstract where the backend's is: one that is not is a value of
        // its own, which the server writes without a discriminator (#67). Any other base stays
        // instantiable but can't be sealed; every other record is sealed. A base with a variant
        // without a discriminator is not abstract: the serializer reads such a value, which has
        // no discriminator, as the base, and an abstract one cannot be read (ADR 0042, SW4007).
        var modifier = unionByBaseId.TryGetValue(record.Id.Value, out var ownUnion) && record.IsAbstract
            && ownUnion.Variants.All(v => v.DiscriminatorKind != DiscriminatorKind.None) ? "abstract "
            : unionByBaseId.ContainsKey(record.Id.Value) ? ""
            : baseOfVariant.Values.Contains(record.Id.Value, StringComparer.Ordinal) ? ""
            : "sealed ";

        sb.Append("public ").Append(modifier).Append("record ").Append(name);

        if (record.TypeParameters.Count > 0)
        {
            sb.Append('<').Append(string.Join(", ", record.TypeParameters.Select(p => CSharpIdentifier.Escape(p.Name)))).Append('>');
        }

        // Derived records of polymorphic unions must forward the base record's own
        // (recursively flattened) primary-constructor parameters — C# requires the derived
        // positional record to redeclare a parameter with the same name/type as an inherited
        // positional property in order to forward it via `: Base(...)`, at which point the
        // compiler binds it to the inherited property rather than synthesizing a new one.
        var baseFields = baseOfVariant.TryGetValue(record.Id.Value, out var baseTypeId)
            ? GetBaseForwardedFields(baseTypeId, baseOfVariant, recordsById, shapes, initFields)
            : [];

        // Emit positional record parameters from FieldShape list (only when there are fields and the record is not abstract,
        // OR when fields exist on an abstract record we could still emit them as primary-ctor params; for simplicity emit
        // primary ctor for every record with non-zero fields).
        // Forwarded base parameters bind to the inherited property, which already carries any
        // wire-name attribute; only the record's own parameters declare one.
        // A field the record redeclares because the server reads it otherwise for this record
        // (ADR 0033) is the base's property where the base has it: there is one record per type.
        var forwardedNames = baseFields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        // A member a request may leave out can have a default (#223, RecordDefaults). No
        // parameter is moved for it: a caller who passes arguments by position keeps getting the
        // same members in the same places. C# wants the parameters with a default last, so only
        // the run at the end gets one, everything behind the last parameter that has to be given.
        var directions = shapes.DirectionsWithDerived(record);
        var initProperties = FieldsOf(record, shapes).Where(f => initFields.Contains((record.Id.Value, f.Name))).ToList();
        var parameters = baseFields.Select(f => (Field: f, Forwarded: true))
            .Concat(FieldsOf(record, shapes, initFields).Where(f => !forwardedNames.Contains(f.Name)).Select(f => (Field: f, Forwarded: false)))
            .Select(p => (p.Field, p.Forwarded, Default: RecordDefaults.Of(p.Field, directions, model, typeNames)))
            .ToList();
        var firstWithDefault = parameters.Count;
        while (firstWithDefault > 0 && parameters[firstWithDefault - 1].Default is not null)
            firstWithDefault--;
        // A collection the client refuses empty says so where the caller sees it (#275).
        DocComment.InsertParameters(sb, parameterDocsAt, parameters.Select(p => (FieldNames.Of(p.Field), nonEmpty.Contains((record.Id.Value, p.Field.Name)) ? WithNonEmptyNote(p.Field.XmlDoc) : p.Field.XmlDoc)).ToList(), indent: "");
        var allParameters = parameters
            .Select((p, index) => RenderRecordParameter(p.Field, typeNames, ownedIds, p.Forwarded, propertyNaming, optionsNumbers, model, index >= firstWithDefault ? p.Default : null))
            .ToList();
        if (allParameters.Count > 0)
        {
            sb.Append('(');
            sb.Append(string.Join(", ", allParameters));
            sb.Append(')');
        }

        // Inheritance — derived records of polymorphic unions inherit from the base, forwarding
        // any base-owned fields through the base constructor call.
        if (baseTypeId is not null)
        {
            sb.Append(" : ").Append(typeNames.Resolve(new TypeId(baseTypeId)));
            if (baseFields.Count > 0)
                sb.Append('(').Append(string.Join(", ", baseFields.Select(FieldNames.Of))).Append(')');
        }

        foreach (var parameter in record.TypeParameters.Where(p => p.IsValueType))
            sb.Append(" where ").Append(CSharpIdentifier.Escape(parameter.Name)).Append(" : struct");

        if (record.AdditionalProperties is null && initProperties.Count == 0)
        {
            sb.AppendLine(";").AppendLine();
            return;
        }

        sb.AppendLine();
        sb.AppendLine("{");
        // A field model binding never sets (#293): an init property the caller may leave out,
        // whose key is then missing from a JSON body, so the server keeps its own value. A member
        // the server demands is no `required` property: the query or form call that does not send
        // it would no longer compile (CS9035). Its doc says that a JSON body needs it.
        foreach (var field in initProperties)
        {
            DocComment.Append(sb, field.IsExplicitlyRequired ? WithRequiredInBodyNote(field.XmlDoc) : field.XmlDoc, indent: "    ");
            sb.Append("    ").AppendLine(RenderRecordParameter(
                field with { IsNullable = true }, typeNames, ownedIds, forwarded: false, propertyNaming, optionsNumbers, model,
                new RecordDefaults.Default("null", IsLeftOutWhenNull: true), asInitProperty: true));
        }

        // Additional properties (ADR 0016) become a [JsonExtensionData] member on the declaring
        // record only — System.Text.Json rejects extension data on both a type and its base.
        // It must be a body member: as a positional parameter it would fail to deserialize.
        if (record.AdditionalProperties is { } extra)
        {
            var valueType = extra.ValueType is PrimitiveRef { Kind: PrimitiveKind.Object }
                ? "global::System.Text.Json.JsonElement"
                : CSharpTypeRenderer.Render(extra.ValueType, typeNames, ownedIds);
            sb.AppendLine("    [global::System.Text.Json.Serialization.JsonExtensionData]");
            sb.Append("    public global::System.Collections.Generic.Dictionary<string, ").Append(valueType)
              .Append(">? ").Append(CSharpIdentifier.Escape(extra.MemberName)).AppendLine(" { get; init; }");
        }
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>
    /// Returns the fields a derived record must forward to its base's primary constructor:
    /// the base record's own fields, preceded (recursively) by whatever the base itself
    /// forwards to its own base, if any. Empty when the base declares no fields of its own
    /// (e.g. <c>BlockContent</c>), matching the existing no-argument-list `: Base` case.
    /// </summary>
    private static IReadOnlyList<FieldShape> GetBaseForwardedFields(
        string baseTypeId,
        IReadOnlyDictionary<string, string> baseOfVariant,
        IReadOnlyDictionary<string, RecordType> recordsById,
        TypeShapes shapes,
        IReadOnlySet<(string Record, string Field)> initFields)
    {
        if (!recordsById.TryGetValue(baseTypeId, out var baseRecord))
            return [];

        var grandBaseFields = baseOfVariant.TryGetValue(baseRecord.Id.Value, out var grandBaseTypeId)
            ? GetBaseForwardedFields(grandBaseTypeId, baseOfVariant, recordsById, shapes, initFields)
            : [];

        // An init property of a base is inherited as it is: nothing passes it on (#293). A field
        // the base record declares again is the property of its own base, with that one's type.
        var inherited = grandBaseFields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        return [.. grandBaseFields, .. FieldsOf(baseRecord, shapes, initFields).Where(f => !inherited.Contains(f.Name))];
    }

    /// <summary>The record's own fields that are parameters: <see cref="FieldsOf(RecordType, TypeShapes)"/> without the init properties.</summary>
    private static IEnumerable<FieldShape> FieldsOf(RecordType record, TypeShapes shapes, IReadOnlySet<(string Record, string Field)> initFields)
        => FieldsOf(record, shapes).Where(f => !initFields.Contains((record.Id.Value, f.Name)));

    /// <summary>
    /// The record's own fields that are properties of the emitted record (ADR 0033): all of them,
    /// unless the record is used in one direction only. A base's fields cross the wire in every
    /// direction its derived records do, so what it leaves out no derived record forwards.
    /// </summary>
    private static IEnumerable<FieldShape> FieldsOf(RecordType record, TypeShapes shapes) => shapes.DirectionsWithDerived(record) switch
    {
        TypeDirections.Sent => record.Fields.Where(f => f.IsReadByServer),
        TypeDirections.Received => record.Fields.Where(f => f.IsWrittenByServer),
        _ => record.Fields,
    };

    private static string RenderRecordParameter(
        FieldShape field, TypeNameResolver typeNames, HashSet<TypeId> ownedIds, bool forwarded, NamingConvention propertyNaming, NumberWireFormat optionsNumbers,
        Model model, RecordDefaults.Default? @default = null, bool asInitProperty = false)
    {
        // The attributes of a parameter go to the property it declares; an init property has its own.
        var target = asInitProperty ? "" : "property: ";
        var typeExpr = CSharpTypeRenderer.Render(field.Type, typeNames, ownedIds);
        // A property-level enum converter on the server beats the options; mirror it (ADR 0023).
        var enumConverter = forwarded ? "" : field.EnumWireFormat switch
        {
            // The framework's converter would write the names the enum's members are annotated
            // with; the enum's own converter for the names as written does not (#233).
            StringEnumWireFormat when EnumOf(field, model) is { } enumType && NeedsNamesAsWrittenConverter(enumType, model)
                => $"[{target}global::System.Text.Json.Serialization.JsonConverter(typeof({NamesAsWrittenConverterName(enumType, typeNames)}))] ",
            StringEnumWireFormat => $"[{target}global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))] ",
            IntegerEnumWireFormat => $"[{target}global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonNumberEnumConverter<{typeExpr}>))] ",
            _ => "",
        };
        if (field.IsNullable)
            typeExpr += "?";

        // A server-side [JsonPropertyName] fixes the wire name; without the attribute the
        // client's naming policy would rename the member and the value would never bind.
        // A property with a client name of its own (#56) says its wire name as well: the name the
        // server's naming policy gives the property's own name, which the client's policy would
        // no longer arrive at from the new one.
        var name = FieldNames.Of(field);
        var wireName = field.WireName ?? (field.ClientName is null ? null : JsonNaming.Apply(field.Name, propertyNaming));
        var propertyName = wireName is not null && !forwarded
            ? $"[{target}global::System.Text.Json.Serialization.JsonPropertyName({CSharpLiteral.String(wireName)})] "
            : "";

        // A member the caller left out is null here, and that null is not written: the key is
        // missing, and the server applies its own default (#223). The attribute is on the
        // property, which a forwarded parameter does not declare; the base does, where the
        // member is at the end of the base's parameters as well.
        // A member of a type parameter never gets the attribute (#301): where the type argument
        // is a value type, System.Text.Json refuses WhenWritingNull at run time. Only an init
        // property of one reaches here; it is sent as it is, its default included.
        // A member of a problem the problem writer may write without it (#352) is nullable only
        // for what the client reads: a null the caller gives is not written, wherever the
        // parameter is, so the server applies its default or refuses a member it demands.
        var leftOutWhenNull = (@default is { IsLeftOutWhenNull: true } || (field.MayBeDroppedByServer && field.IsNullable))
            && !forwarded && field.Type is not TypeParameterRef
            ? $"[{target}global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] "
            : "";

        // A [JsonNumberHandling] on the server's property or type makes it write this member's
        // numbers as strings or names where the options do not (ADR 0042): the client reads them so.
        var numberHandling = !forwarded && NumberHandlings.PropertyExpression(field.NumberFormat, optionsNumbers) is { } flags
            ? $"[{target}global::System.Text.Json.Serialization.JsonNumberHandling({flags})] "
            : "";

        var attributes = $"{propertyName}{leftOutWhenNull}{enumConverter}{numberHandling}";
        return asInitProperty
            ? $"{attributes}public {typeExpr} {name} {{ get; init; }}"
            : $"{attributes}{typeExpr} {name}{(@default is null ? "" : " = " + @default.Expression)}";
    }

    /// <summary>
    /// The fields that are init properties instead of parameters (#293, ADR 0042), as (record
    /// id, field name). They are the fields model binding never sets, in a record that a query
    /// or a form sends member by member, and in each of its bases. Only a JSON body of the record
    /// has them. As parameters they would be demanded where the record is the query or the form,
    /// and a call that gave the record's other members would no longer compile. A base has them
    /// as init properties too: a derived record inherits an init property and does not pass it on.
    /// </summary>
    private static HashSet<(string Record, string Field)> InitProperties(
        Model model, IReadOnlyDictionary<string, string> baseOfVariant, IReadOnlyDictionary<string, RecordType> recordsById)
    {
        var records = new HashSet<string>(StringComparer.Ordinal);
        foreach (var bound in TypeShapes.BoundMemberByMember(model))
        {
            for (string? id = bound; id is not null && records.Add(id); id = baseOfVariant.TryGetValue(id, out var baseId) ? baseId : null)
            {
            }
        }

        var found = new HashSet<(string, string)>();
        foreach (var id in records)
        {
            if (!recordsById.TryGetValue(id, out var record))
                continue;
            foreach (var field in record.Fields.Where(f => f.IsSerializerOnly))
                found.Add((id, field.Name));
        }

        // A field that earlier versions did not have (#315) is no parameter: a call by position, a
        // deconstruction and a call with named arguments stay what they were.
        foreach (var record in recordsById.Values)
        {
            foreach (var field in record.Fields.Where(f => f.IsAddedForText))
                found.Add((record.Id.Value, field.Name));
        }
        return found;
    }

    private static void AppendEnum(StringBuilder sb, EnumType enumType, TypeNameResolver typeNames, Model model)
    {
        DocComment.Append(sb, enumType.XmlDoc, indent: "");
        ObsoleteRendering.AppendAttribute(sb, enumType.Obsolete, indent: "");

        // The enum's own wire format decides (ADR 0023): a string enum gets the string converter at
        // type level (an options converter, when the backend registers one, takes precedence and
        // applies its naming policy); an integer enum needs nothing.
        if (enumType.WireFormat is StringEnumWireFormat)
            sb.AppendLine("[global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))]");
        // A combination of flags is written as its names ("Read, Write") only by a [Flags] enum;
        // without the attribute it is a number, which a converter can refuse (#233).
        if (enumType.IsFlags)
            sb.AppendLine("[global::System.Flags]");

        var name = typeNames.Resolve(enumType.Id);
        // int is what an enum is without a base; any other underlying type is declared, so
        // every member fits and the serializer reads the numbers the server writes (#234).
        var underlying = enumType.UnderlyingType switch
        {
            EnumUnderlyingType.SByte => " : sbyte",
            EnumUnderlyingType.Byte => " : byte",
            EnumUnderlyingType.Int16 => " : short",
            EnumUnderlyingType.UInt16 => " : ushort",
            EnumUnderlyingType.UInt32 => " : uint",
            EnumUnderlyingType.Int64 => " : long",
            EnumUnderlyingType.UInt64 => " : ulong",
            _ => "",
        };
        sb.Append("public enum ").Append(name).Append(underlying).AppendLine();
        sb.AppendLine("{");
        for (var i = 0; i < enumType.Members.Count; i++)
        {
            var member = enumType.Members[i];
            DocComment.Append(sb, member.XmlDoc, indent: "    ");
            if (EnumMemberNames.For(member, enumType, model) is { } memberName)
                sb.Append("    [global::System.Text.Json.Serialization.JsonStringEnumMemberName(").Append(CSharpLiteral.String(memberName)).AppendLine(")]");
            sb.Append("    ").Append(CSharpIdentifier.Escape(member.Name)).Append(" = ").Append(enumType.NumberOf(member).ToString(System.Globalization.CultureInfo.InvariantCulture));
            sb.AppendLine(i < enumType.Members.Count - 1 ? "," : ",");
        }
        sb.AppendLine("}").AppendLine();

        if (NeedsNamesAsWrittenConverter(enumType, model))
            AppendNamesAsWrittenConverter(sb, enumType, name, NamesAsWrittenConverterName(enumType, typeNames));
    }

    /// <summary>The enum a field is of, or null for a field of another type.</summary>
    private static EnumType? EnumOf(FieldShape field, Model model)
        => field.Type is NamedTypeRef named ? model.Types.OfType<EnumType>().FirstOrDefault(e => e.Id == named.Target) : null;

    private static string NamesAsWrittenConverterName(EnumType enumType, TypeNameResolver typeNames)
        => typeNames.Resolve(enumType.Id) + "NamesAsWrittenConverter";

    /// <summary>
    /// Whether the enum gets a converter of its own for the names as written (#233). On the
    /// server a property with <c>[JsonConverter(typeof(JsonStringEnumConverter))]</c> writes the
    /// names as written, whatever naming policy the enum has elsewhere. In the client the enum's
    /// members carry that policy's names as <c>[JsonStringEnumMemberName]</c>, which the
    /// framework's converter would write at the property too. So an enum that has such names and
    /// is used at such a property needs a converter that does not look at them. A
    /// <c>[Flags]</c> enum keeps the framework's converter, which knows how to write a combination.
    /// </summary>
    private static bool NeedsNamesAsWrittenConverter(EnumType enumType, Model model)
        => !enumType.IsFlags
            && enumType.Members.Any(m => m.ExplicitWireName is null && EnumMemberNames.For(m, enumType, model) is not null)
            && model.Types.OfType<RecordType>().Any(r => r.Fields.Any(f =>
                f.EnumWireFormat is StringEnumWireFormat && f.Type is NamedTypeRef named && named.Target == enumType.Id));

    /// <summary>
    /// A converter that reads and writes the enum as the framework's string converter does
    /// without a naming policy: the member's explicit name or its C# name, a name in any case and
    /// a number when reading, and the number of a value that is no member when writing.
    /// </summary>
    private static void AppendNamesAsWrittenConverter(StringBuilder sb, EnumType enumType, string name, string converterName)
    {
        var number = enumType.UnderlyingType == EnumUnderlyingType.UInt64 ? ("GetUInt64", "ulong") : ("GetInt64", "long");
        var members = enumType.Members.Select(m => (Member: CSharpIdentifier.Escape(m.Name), Wire: CSharpLiteral.String(m.ExplicitWireName ?? m.Name), Number: enumType.NumberOf(m))).ToList();

        sb.AppendLine("/// <summary>");
        sb.Append("/// Reads and writes <see cref=\"").Append(name).AppendLine("\"/> by the names its members have in the backend's source, for a");
        sb.AppendLine("/// property that has a string converter of its own on the server: that converter does not");
        sb.AppendLine("/// apply the naming policy the enum has everywhere else.");
        sb.AppendLine("/// </summary>");
        sb.Append("public sealed class ").Append(converterName).Append(" : global::System.Text.Json.Serialization.JsonConverter<").Append(name).AppendLine(">");
        sb.AppendLine("{");
        sb.Append("    public override ").Append(name).AppendLine(" Read(ref global::System.Text.Json.Utf8JsonReader reader, global::System.Type typeToConvert, global::System.Text.Json.JsonSerializerOptions options)");
        sb.AppendLine("    {");
        sb.AppendLine("        if (reader.TokenType == global::System.Text.Json.JsonTokenType.Number)");
        sb.Append("            return unchecked((").Append(name).Append(")reader.").Append(number.Item1).AppendLine("());");
        sb.AppendLine("        var name = reader.GetString();");
        // The exact name first, so that two members whose names differ only in case stay apart.
        foreach (var comparison in new[] { "Ordinal", "OrdinalIgnoreCase" })
        {
            foreach (var member in members)
            {
                sb.Append("        if (string.Equals(name, ").Append(member.Wire).Append(", global::System.StringComparison.").Append(comparison).Append(")) return ")
                  .Append(name).Append('.').Append(member.Member).AppendLine(";");
            }
        }
        sb.Append("        throw new global::System.Text.Json.JsonException($\"'{name}' is no member of ").Append(name).AppendLine(".\");");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.Append("    public override void Write(global::System.Text.Json.Utf8JsonWriter writer, ").Append(name).AppendLine(" value, global::System.Text.Json.JsonSerializerOptions options)");
        sb.AppendLine("    {");
        sb.AppendLine("        switch (value)");
        sb.AppendLine("        {");
        // Two members with one number are one case: the first name, as Enum.ToString has it.
        foreach (var member in members.GroupBy(m => m.Number).Select(g => g.First()))
        {
            sb.Append("            case ").Append(name).Append('.').Append(member.Member).Append(": writer.WriteStringValue(").Append(member.Wire).AppendLine("); break;");
        }
        sb.Append("            default: writer.WriteNumberValue(unchecked((").Append(number.Item2).AppendLine(")value)); break;");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine("}").AppendLine();
    }

    private static string StripUnionSuffix(string id)
        => id.EndsWith(":union", StringComparison.Ordinal) ? id[..^":union".Length] : id;
}
