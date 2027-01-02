using SignWeave.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.WireNaming;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Transitively walks named types reachable from a seed set, populating a
/// <see cref="TypeRegistry"/> with <see cref="TypeDefinition"/>s.
/// </summary>
internal static class TypeGraphWalker
{
    /// <summary>What the id of a polymorphic base's <see cref="UnionType"/> has behind the id of its record.</summary>
    public const string UnionIdSuffix = ":union";

    public static void Walk(
        IEnumerable<INamedTypeSymbol> seedTypes,
        TypeRegistry registry,
        SerializationContext serialization,
        Compilation compilation,
        FilterContext filter,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies = null,
        ICollection<SignWeaveDiagnostic>? warnings = null,
        IReadOnlyDictionary<string, NamingConvention>? enumConverters = null)
    {
        var queue = new Queue<INamedTypeSymbol>();
        var seenSymbols = new HashSet<string>(StringComparer.Ordinal);
        var defined = new List<TypeId>();

        foreach (var seed in seedTypes)
            Enqueue(seed, queue, seenSymbols, compilation, ownedAssemblies);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();

            // Skip if we've already produced a TypeDefinition for it.
            var id = registry.GetOrCreateId(current);
            if (registry.IsDefined(id))
                continue;

            // What is reported about this type is noted with it, so that it can go with the
            // type when nothing emitted references it (#176).
            var own = warnings is null ? null : new List<SignWeaveDiagnostic>();

            switch (current.TypeKind)
            {
                case TypeKind.Enum:
                    var enumDef = BuildEnum(current, id, serialization, enumConverters, filter, own);
                    if (enumDef is not null)
                    {
                        registry.Register(enumDef);
                        if (OwnEnumConverter(current) is { } converter)
                            registry.EnumTypeConverters[id] = converter;
                    }
                    break;

                case TypeKind.Class or TypeKind.Struct when current.IsRecord || current.TypeKind is TypeKind.Class or TypeKind.Struct:
                    BuildRecordAndUnion(current, id, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, own, serialization.Rest.DefaultIgnoreCondition, serialization.Rest.PropertyNaming, JsonMemberOptions.Of(serialization.Rest), serialization.Rest.NumberFormat);
                    break;
            }

            if (own is { Count: > 0 })
            {
                registry.NoteDiagnostics(id, own);
                foreach (var diagnostic in own)
                    warnings!.Add(diagnostic);
            }

            defined.Add(id);
        }

        // Once every enum of this walk has its format.
        if (warnings is not null)
            ReportWideEnumsWrittenAsNumbers(defined, registry, warnings);
    }

    private static void BuildRecordAndUnion(
        INamedTypeSymbol type,
        TypeId id,
        TypeRegistry registry,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        FilterContext filter,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies,
        ICollection<SignWeaveDiagnostic>? warnings,
        IgnoreCondition ignoreCondition,
        NamingConvention propertyNaming,
        JsonMemberOptions members,
        NumberWireFormat numbers)
    {
        // Apply filter: skip excluded types entirely.
        var decision = filter.Resolve(type);
        if (!decision.IsIncluded)
            return;

        // A class that derives from a collection is that collection on the wire (#293): the
        // types it holds are reached through its elements, not through members.
        foreach (var element in TypeRefBuilder.CollectionClassElements(type))
            EnqueueReachableNamedTypes(element, queue, seenSymbols, compilation, ownedAssemblies);

        var fields = BuildOwnFields(type, type, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, warnings, ignoreCondition, members, numbers);

        // Base record reference. A base the client can express as a named type becomes BaseType.
        // A base it can't — excluded for this target, or generic (BaseType carries no type
        // arguments) — is flattened instead: its members, with type arguments substituted, move
        // into this record, base-most level first. Members this record redeclares win, and of a
        // member two levels declare, that of the more derived one (#485).
        TypeId? baseId = null;
        INamedTypeSymbol? namedBase = null;
        var flattenedLevels = new List<List<FieldShape>>();
        // [JsonExtensionData] (#49): this record's own member, else one from a flattened base.
        var extensionData = ExtensionDataMembers(type).FirstOrDefault();
        for (var current = type.BaseType;
             current is INamedTypeSymbol baseRecord
             && baseRecord.TypeKind == TypeKind.Class
             && baseRecord.SpecialType != SpecialType.System_Object;
             current = baseRecord.BaseType)
        {
            // A well-known framework base (e.g. ProblemDetails) is synthesized from the catalog
            // once referenced, so a user subclass inherits from it like from any record (ADR 0016).
            if (WellKnownTypes.Contains(baseRecord))
            {
                baseId = registry.GetOrCreateId(baseRecord);
                namedBase = baseRecord;
                break;
            }

            if (!IsInSourceCompilation(baseRecord, compilation, ownedAssemblies))
                break;

            if (!baseRecord.IsGenericType && filter.Resolve(baseRecord).IsIncluded)
            {
                baseId = registry.GetOrCreateId(baseRecord);
                namedBase = baseRecord;
                Enqueue(baseRecord, queue, seenSymbols, compilation, ownedAssemblies);
                break;
            }

            flattenedLevels.Add(BuildOwnFields(baseRecord, type, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, warnings, ignoreCondition, members, numbers));
            extensionData ??= ExtensionDataMembers(baseRecord).FirstOrDefault();
        }

        // What the serializer reads of a member depends on the type it deserializes (ADR 0033).
        // A member of the named base, or of a base above it, that this type reads or writes
        // otherwise than the record that holds its field is redeclared here with this type's
        // facts; adapters let a record's field win over a base's field of the same name.
        var redeclared = namedBase is null || WellKnownTypes.Contains(namedBase)
            ? []
            : RedeclaredFields(type, namedBase, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, warnings, ignoreCondition, members, numbers);

        var additionalProperties = ResolveAdditionalProperties(type, extensionData, namedBase, warnings);

        if (flattenedLevels.Count > 0)
        {
            var ownNames = fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            var nearest = flattenedLevels.SelectMany(level => level).DistinctBy(f => f.Name, StringComparer.Ordinal).ToDictionary(f => f.Name, StringComparer.Ordinal);
            var inherited = Enumerable.Reverse(flattenedLevels)
                .SelectMany(level => level)
                .Where(f => ownNames.Add(f.Name))
                .Select(f => nearest[f.Name])
                .ToList();
            fields = [.. inherited, .. fields];
        }

        if (redeclared.Count > 0)
        {
            var known = fields.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            fields = [.. redeclared.Where(f => !known.Contains(f.Name)), .. fields];
        }

        var recordSourceKind = type.IsRecord
            ? RecordSourceKind.Record
            : (type.TypeKind == TypeKind.Struct ? RecordSourceKind.Struct : RecordSourceKind.Class);

        var typeParameters = type.TypeParameters
            .Select(tp => new TypeParameter(tp.Name) { IsValueType = tp.HasValueTypeConstraint || tp.HasUnmanagedTypeConstraint })
            .ToList();

        // Use [ClientRename] if set; else use the source type name.
        var emittedName = decision.RenamedTo ?? type.Name;

        var recordDef = new RecordType
        {
            Id = id,
            Name = emittedName,
            Namespace = type.ContainingNamespace?.IsGlobalNamespace == false
                ? type.ContainingNamespace.ToDisplayString()
                : null,
            XmlDoc = XmlDocReader.GetSummary(type),
            Obsolete = ObsoleteReader.Read(type),
            Source = null,
            Filter = filter.ToMetadata(decision),
            Fields = fields,
            TypeParameters = typeParameters,
            BaseType = baseId,
            AdditionalProperties = additionalProperties,
            SourceKind = recordSourceKind,
            IsAbstract = type.IsAbstract,
        };
        registry.Register(recordDef);

        // If polymorphic, also emit a UnionType (with a :union suffix on the id).
        var unionInfo = PolymorphismAnalyzer.Analyze(type, property => WireName(property, propertyNaming));

        // A derived type of a generic base derives from one construction of it (IntBox : Box<int>),
        // and a generic derived type is listed as one construction of it (Wrap<int>). The model
        // has no place for either: a record's base and a union's variant are types without type
        // arguments. The base stays a plain record, as it was before such a type was a union
        // (#293, SW4008).
        var genericVariants = unionInfo?.Variants
            .Where(v => v.VariantType is INamedTypeSymbol { IsGenericType: true })
            .Select(v => v.VariantType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat))
            .ToList() ?? [];
        if (unionInfo is not null && (type.TypeParameters.Length > 0 || genericVariants.Count > 0))
        {
            var why = type.TypeParameters.Length > 0
                ? $"[JsonDerivedType] lists {string.Join(", ", unionInfo.Variants.Select(v => $"'{v.VariantType.Name}'"))} on a generic type. "
                : $"[JsonDerivedType] lists the generic {(genericVariants.Count == 1 ? "type" : "types")} {string.Join(", ", genericVariants.Select(n => $"'{n}'"))}. ";
            warnings?.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.GenericPolymorphicType,
                type.ToDisplayString(),
                why
                + $"The client has '{type.Name}' as a plain record with its own fields: it reads a derived value as '{type.Name}', without the fields "
                + "of the derived type, and sends a value without a discriminator, which the server reads as the base. "
                + "To have the derived types in the client, declare them on a type that is not generic, and list only derived types that are not generic."));
            unionInfo = null;
        }

        // An abstract base that lists itself is no variant: the serializer cannot create it, and
        // refuses every value of the type (#293). Its derived types are the union; without any,
        // the base stays a plain record.
        if (unionInfo is not null && type.IsAbstract
            && unionInfo.Variants.All(v => SymbolEqualityComparer.Default.Equals(v.VariantType, type)))
        {
            unionInfo = null;
        }

        if (unionInfo is not null)
        {
            var variantMapping = new Dictionary<string, TypeId>(StringComparer.Ordinal);
            var variants = new List<UnionVariant>();
            foreach (var variant in unionInfo.Variants.Where(v => !type.IsAbstract || !SymbolEqualityComparer.Default.Equals(v.VariantType, type)))
            {
                var variantId = registry.GetOrCreateId(variant.VariantType);
                if (variant.Kind != DiscriminatorKind.None)
                    variantMapping.TryAdd(variant.Discriminator, variantId);
                variants.Add(new UnionVariant
                {
                    Target = variantId,
                    Discriminator = variant.Discriminator,
                    DiscriminatorKind = variant.Kind,
                });
                Enqueue(variant.VariantType, queue, seenSymbols, compilation, ownedAssemblies);
            }

            // A variant without a discriminator is written with its own fields and read as the
            // base (ADR 0042). The TypeScript family types each such shape; the .NET client has
            // records and reads what its serializer reads, the base.
            // The base listed without a discriminator is read as what it is.
            var withoutDiscriminator = unionInfo.Variants
                .Where(v => v.Kind == DiscriminatorKind.None && !SymbolEqualityComparer.Default.Equals(v.VariantType, type))
                .Select(v => v.VariantType.Name)
                .ToList();
            if (withoutDiscriminator.Count > 0 && filter.RenamesProperties)
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.VariantWithoutDiscriminator,
                    type.ToDisplayString(),
                    $"[JsonDerivedType] lists {string.Join(", ", withoutDiscriminator.Select(n => $"'{n}'"))} without a discriminator. The server writes such a value "
                    + "with its own fields and no discriminator, and nothing in the JSON says its type: the dotnet client reads it as "
                    + $"'{type.Name}', without the fields of the derived type. Give each derived type a discriminator, [JsonDerivedType(typeof({withoutDiscriminator[0]}), \"…\")], "
                    + "to have the derived types in the client."));
            }

            var unionDef = new UnionType
            {
                Id = new TypeId(id.Value + UnionIdSuffix),
                Name = emittedName,
                Namespace = recordDef.Namespace,
                XmlDoc = recordDef.XmlDoc,
                Obsolete = recordDef.Obsolete,
                Source = null,
                Filter = filter.ToMetadata(decision),
                Discriminator = new DiscriminatorStrategy
                {
                    PropertyName = unionInfo.DiscriminatorPropertyName,
                    Mapping = variantMapping,
                    UnknownDerivedTypes = unionInfo.UnknownDerivedTypes,
                    IgnoresUnrecognizedDiscriminators = unionInfo.IgnoresUnrecognizedDiscriminators,
                },
                Variants = variants,
            };
            registry.Register(unionDef);
        }
    }

    private const string JsonExtensionDataAttribute = "System.Text.Json.Serialization.JsonExtensionDataAttribute";

    /// <summary>A property's name in the JSON: its <c>[JsonPropertyName]</c>, else the naming policy's.</summary>
    private static string WireName(IPropertySymbol property, NamingConvention naming)
        => property.GetAttributes()
               .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
               ?.ConstructorArguments.FirstOrDefault().Value as string
           ?? JsonNaming.Apply(property.Name, naming);

    /// <summary>
    /// Maps a <c>[JsonExtensionData]</c> member onto the record's additional properties (#49,
    /// ADR 0016). System.Text.Json rejects extension data declared on both a type and its base,
    /// so if the named base already has one, the base's member wins and this one is reported.
    /// The value type is always "any JSON": System.Text.Json only accepts <c>object</c>,
    /// <c>JsonElement</c> or <c>JsonObject</c> values there.
    /// </summary>
    private static AdditionalProperties? ResolveAdditionalProperties(
        INamedTypeSymbol type,
        IPropertySymbol? extensionData,
        INamedTypeSymbol? namedBase,
        ICollection<SignWeaveDiagnostic>? warnings)
    {
        if (extensionData is null)
            return null;

        var extras = ExtensionDataMembers(type).Skip(1).ToList();
        if (extras.Count > 0)
        {
            warnings?.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.ExtensionDataConflict,
                type.ToDisplayString(),
                $"more than one [JsonExtensionData] member ({string.Join(", ", ExtensionDataMembers(type).Select(p => p.Name))}); "
                + $"System.Text.Json rejects this at runtime. The client uses '{extensionData.Name}'."));
        }

        for (var current = namedBase; current is not null; current = current.BaseType)
        {
            if (ExtensionDataMembers(current).FirstOrDefault() is { } inherited)
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.ExtensionDataConflict,
                    $"{type.ToDisplayString()}.{extensionData.Name}",
                    $"[JsonExtensionData] is also declared by the base member "
                    + $"'{inherited.ContainingType.ToDisplayString()}.{inherited.Name}'. System.Text.Json rejects extension data "
                    + "on both a type and its base at runtime; the client keeps only the base's member."));
                return null;
            }
        }

        return new AdditionalProperties
        {
            ValueType = new PrimitiveRef(PrimitiveKind.Object),
            MemberName = extensionData.Name,
        };
    }

    private static IEnumerable<IPropertySymbol> ExtensionDataMembers(INamedTypeSymbol type)
        => type.GetMembers().OfType<IPropertySymbol>()
            .Where(p => !p.IsStatic
                && p.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == JsonExtensionDataAttribute));

    /// <summary>
    /// The fields of <paramref name="type"/> for the members of its named base chain that it
    /// reads or writes otherwise than the record holding the member's field does: a getter-only
    /// member of a base that this type's constructor binds, or one the base's constructor binds
    /// and this type's does not.
    /// </summary>
    private static List<FieldShape> RedeclaredFields(
        INamedTypeSymbol type,
        INamedTypeSymbol namedBase,
        TypeRegistry registry,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        FilterContext filter,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies,
        ICollection<SignWeaveDiagnostic>? warnings,
        IgnoreCondition ignoreCondition,
        JsonMemberOptions members,
        NumberWireFormat numbers)
    {
        var fields = new List<FieldShape>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        // The record that holds a member's field: the nearest named record at or below the
        // member's declaring type. A base between two named records is flattened into the lower.
        var holder = namedBase;
        for (INamedTypeSymbol? current = namedBase;
             current is { TypeKind: TypeKind.Class, SpecialType: not SpecialType.System_Object }
             && !WellKnownTypes.Contains(current)
             && IsInSourceCompilation(current, compilation, ownedAssemblies);
             current = current.BaseType)
        {
            if (!SymbolEqualityComparer.Default.Equals(current, namedBase)
                && !current.IsGenericType
                && filter.Resolve(current).IsIncluded)
            {
                holder = current;
            }

            foreach (var member in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (member.DeclaredAccessibility != Accessibility.Public || member.IsStatic)
                    continue;
                if (member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == JsonExtensionDataAttribute))
                    continue;
                if (!seen.Add(member.Name))
                    continue;

                var held = JsonMemberAccess.Of(member, holder, members);
                if (held is (false, false))
                    continue;
                // So is one whose numbers a [JsonNumberHandling] on a type writes otherwise for this
                // type than for the holder: the attribute is not inherited (ADR 0042).
                var memberType = TypeRefBuilder.BuildJson(member.Type, registry);
                if (JsonMemberAccess.Of(member, type, members) == held
                    && JsonNumberFormat.Of(member, memberType, type, numbers) == JsonNumberFormat.Of(member, memberType, holder, numbers))
                {
                    continue;
                }

                fields.Add(BuildFieldShape(member, current, type, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, warnings, ignoreCondition, members, numbers));
            }
        }

        return fields;
    }

    /// <summary>
    /// The members <paramref name="type"/> declares itself (not inherited ones) that the
    /// serializer writes or reads: its public instance properties, a non-public one with
    /// <c>[JsonInclude]</c>, and its fields with <c>[JsonInclude]</c>, or every public field where
    /// the options have <c>IncludeFields</c> (ADR 0042). In the order of the declarations.
    /// For a constructed generic base, property types come back with type arguments substituted.
    /// <c>[JsonExtensionData]</c> members are additional properties, not fields (#49). A property
    /// the serializer neither reads nor writes is no field either (ADR 0033), and that depends on
    /// the type the serializer reads them for: <paramref name="deserialized"/>, which is
    /// <paramref name="type"/> itself or the record a base is flattened into.
    /// </summary>
    private static List<FieldShape> BuildOwnFields(
        INamedTypeSymbol type,
        INamedTypeSymbol deserialized,
        TypeRegistry registry,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        FilterContext filter,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies,
        ICollection<SignWeaveDiagnostic>? warnings,
        IgnoreCondition ignoreCondition,
        JsonMemberOptions members,
        NumberWireFormat numbers)
    {
        var fields = new List<FieldShape>();
        foreach (var symbol in type.GetMembers())
        {
            if (symbol is IFieldSymbol field)
            {
                if (JsonMemberAccess.Of(field, deserialized, members) is not (false, false))
                    fields.Add(BuildFieldShape(field, type, deserialized, registry, queue, seenSymbols, compilation, ownedAssemblies, warnings, ignoreCondition, members, numbers));
                continue;
            }

            if (symbol is not IPropertySymbol member || member.IsIndexer)
                continue;
            // A non-public property is on the wire with [JsonInclude] (ADR 0042).
            if (member.DeclaredAccessibility != Accessibility.Public
                && !member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonIncludeAttribute"))
            {
                continue;
            }
            if (member.IsStatic)
                continue;
            if (member.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == JsonExtensionDataAttribute))
                continue;
            if (JsonMemberAccess.Of(member, deserialized, members) is (false, false))
                continue;

            fields.Add(BuildFieldShape(member, type, deserialized, registry, queue, seenSymbols, compilation, filter, ownedAssemblies, warnings, ignoreCondition, members, numbers));
        }

        return fields;
    }

    /// <summary>
    /// The field of the model for a C# field the serializer writes or reads (ADR 0042). As for a
    /// property: its wire name, its enum format, whether it may be null, whether a payload needs
    /// its key, its constant initializer. A field has no rename (<c>[ClientRename]</c> is for
    /// properties) and no positional parameter.
    /// </summary>
    private static FieldShape BuildFieldShape(
        IFieldSymbol field,
        INamedTypeSymbol containingType,
        INamedTypeSymbol deserialized,
        TypeRegistry registry,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies,
        ICollection<SignWeaveDiagnostic>? warnings,
        IgnoreCondition ignoreCondition,
        JsonMemberOptions members,
        NumberWireFormat numbers)
    {
        EnqueueReachableNamedTypes(field.Type, queue, seenSymbols, compilation, ownedAssemblies);
        var access = JsonMemberAccess.Of(field, deserialized, members);

        var wireName = field.GetAttributes()
            .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute")
            ?.ConstructorArguments.FirstOrDefault().Value as string;

        EnumWireFormat? enumFormat = null;
        if (UnwrapNullable(field.Type) is { TypeKind: TypeKind.Enum })
        {
            enumFormat = EnumConverters.Read(field, readSubclassNaming: false, out var unreadable);
            if (unreadable is not null)
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.EnumConverterNamingUnknown,
                    $"{containingType.ToDisplayString()}.{field.Name}",
                    $"the property-level converter '{unreadable}' derives from JsonStringEnumConverter; a naming policy at "
                    + "property level is not supported, so the member names are taken as written."));
            }
        }

        var initializer = field.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax())
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.VariableDeclaratorSyntax>()
            .Select(d => d.Initializer?.Value)
            .FirstOrDefault(v => v is not null);

        var isNullable = NullabilityAnalyzer.IsNullable(field);
        var typeRef = TypeRefBuilder.BuildJson(field.Type, registry);
        return new FieldShape
        {
            Name = field.Name,
            Type = typeRef,
            EnumWireFormat = enumFormat,
            NumberFormat = JsonNumberFormat.Of(field, typeRef, deserialized, numbers),
            IsNullable = isNullable,
            IsRequired = NullabilityAnalyzer.IsRequired(field),
            IsExplicitlyRequired = NullabilityAnalyzer.IsExplicitlyRequired(field),
            IsReadByServer = access.IsRead,
            IsWrittenByServer = access.IsWritten,
            MayBeOmittedByServer = access.IsWritten && JsonMemberAccess.MayBeOmitted(field, isNullable, ignoreCondition),
            // Model binding sets properties only (ADR 0042).
            IsSerializerOnly = true,
            DefaultValue = initializer is null ? null : ReadInitializer(initializer, compilation),
            XmlDoc = XmlDocReader.GetSummary(field),
            WireName = wireName,
            Filter = FilterMetadata.Empty,
        };
    }

    private static Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax? Initializer(IPropertySymbol prop)
        => prop.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax())
            .OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>()
            .Select(d => d.Initializer?.Value)
            .FirstOrDefault(v => v is not null);

    /// <summary>
    /// The value of an initializer where it is a constant; null for <c>null</c>, for
    /// <c>default</c> and for anything that is computed. <c>string.Empty</c> is no constant to
    /// the compiler and is read as the empty string it is.
    /// </summary>
    private static object? ReadInitializer(Microsoft.CodeAnalysis.CSharp.Syntax.ExpressionSyntax initializer, Compilation compilation)
    {
        var expression = initializer;
        while (expression is Microsoft.CodeAnalysis.CSharp.Syntax.PostfixUnaryExpressionSyntax { RawKind: (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.SuppressNullableWarningExpression } suppressed)
            expression = suppressed.Operand;
        while (expression is Microsoft.CodeAnalysis.CSharp.Syntax.ParenthesizedExpressionSyntax parenthesized)
            expression = parenthesized.Expression;

        if (expression.RawKind is (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.DefaultLiteralExpression or (int)Microsoft.CodeAnalysis.CSharp.SyntaxKind.DefaultExpression)
            return null;

        // The tree is the compilation's own unless the type comes from another source project.
        var model = compilation.SyntaxTrees.Contains(expression.SyntaxTree) ? compilation.GetSemanticModel(expression.SyntaxTree) : null;
        if (model?.GetConstantValue(expression) is { HasValue: true, Value: var constant })
            return constant;
        if (expression.ToString() is "string.Empty" or "String.Empty" or "System.String.Empty")
            return string.Empty;
        if (model is null && expression is Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax literal)
            return literal.Token.Value;

        return null;
    }

    private static FieldShape BuildFieldShape(
        IPropertySymbol prop,
        INamedTypeSymbol containingType,
        INamedTypeSymbol deserialized,
        TypeRegistry registry,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        FilterContext filter,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies,
        ICollection<SignWeaveDiagnostic>? warnings,
        IgnoreCondition ignoreCondition,
        JsonMemberOptions members,
        NumberWireFormat numbers)
    {
        var typeRef = TypeRefBuilder.BuildJson(prop.Type, registry);
        var access = JsonMemberAccess.Of(prop, deserialized, members);

        // Recurse into named types within the property's type.
        EnqueueReachableNamedTypes(prop.Type, queue, seenSymbols, compilation, ownedAssemblies);

        // [JsonPropertyName("...")] override.
        string? wireName = null;
        foreach (var attr in prop.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonPropertyNameAttribute"
                && attr.ConstructorArguments.Length == 1
                && attr.ConstructorArguments[0].Value is string overrideName)
            {
                wireName = overrideName;
                break;
            }
        }

        // Defaulted positional record parameter (e.g. `record Foo(string? Bar = null)`):
        // capture the declared default so adapters can surface the member as optional.
        object? defaultValue = null;
        if (containingType.IsRecord
            && NullabilityAnalyzer.FindPositionalRecordParameter(prop, containingType) is { HasExplicitDefaultValue: true } recordParam)
        {
            defaultValue = recordParam.ExplicitDefaultValue;
        }
        else if (Initializer(prop) is { } initializer)
        {
            // A property's initializer is the value the server has where a payload has no key
            // (#223). A constant can be said by a client; anything else cannot.
            defaultValue = ReadInitializer(initializer, compilation);
        }

        // A property-level enum converter beats the options and the enum's own format (ADR 0023).
        EnumWireFormat? enumFormat = null;
        if (UnwrapNullable(prop.Type) is { TypeKind: TypeKind.Enum })
        {
            enumFormat = EnumConverters.Read(prop, readSubclassNaming: false, out var unreadable);
            if (unreadable is not null)
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.EnumConverterNamingUnknown,
                    $"{containingType.ToDisplayString()}.{prop.Name}",
                    $"the property-level converter '{unreadable}' derives from JsonStringEnumConverter; a naming policy at "
                    + "property level is not supported, so the member names are taken as written."));
            }
        }

        // The SignWeave attributes on the property (#56). A rename is the member's name in a
        // client that has names of its own; where the target has none, it is not applied and
        // says so. An include or an exclude has no effect on a property: a type has its members
        // on every target.
        var subject = $"{prop.ContainingType.ToDisplayString()}.{prop.Name}";
        var (renamedTo, hasIncludeOrExclude) = filter.ResolveProperty(prop);
        string? clientName = null;
        if (renamedTo is not null && renamedTo != prop.Name)
        {
            if (filter.RenamesProperties)
            {
                clientName = renamedTo;
            }
            else
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.PropertyRenameNotApplied,
                    subject,
                    $"[ClientRename(\"{renamedTo}\")] is not applied for the target '{filter.TargetName}': a TypeScript type is the JSON the client "
                    + "parses and writes, so a member's name is its wire name, and another name would need a mapping of every payload. "
                    + "Scope the rename to the targets that apply it (Targets = new[] { \"dotnet\" }), or change the wire name itself with [JsonPropertyName]."));
            }
        }

        if (hasIncludeOrExclude)
        {
            warnings?.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.AttributeWithoutEffect,
                subject,
                "[ClientInclude] and [ClientExclude] have no effect on a property: a type has the members the server reads and writes, on every target. "
                + "Use [JsonIgnore] to keep a property off the wire."));
        }

        return new FieldShape
        {
            Name = prop.Name,
            ClientName = clientName,
            Type = typeRef,
            EnumWireFormat = enumFormat,
            NumberFormat = JsonNumberFormat.Of(prop, typeRef, deserialized, numbers),
            IsNullable = NullabilityAnalyzer.IsNullable(prop),
            IsRequired = NullabilityAnalyzer.IsRequired(prop, containingType),
            IsExplicitlyRequired = NullabilityAnalyzer.IsExplicitlyRequired(prop),
            IsReadByServer = access.IsRead,
            IsWrittenByServer = access.IsWritten,
            MayBeOmittedByServer = access.IsWritten && JsonMemberAccess.MayBeOmitted(prop, NullabilityAnalyzer.IsNullable(prop), ignoreCondition),
            // Model binding sets public properties only (ADR 0042).
            IsSerializerOnly = prop.DeclaredAccessibility != Accessibility.Public,
            DefaultValue = defaultValue,
            XmlDoc = XmlDocReader.GetSummary(prop),
            WireName = wireName,
            Filter = FilterMetadata.Empty,
        };
    }

    /// <summary>
    /// The type converter of an enum's own <c>[TypeConverter]</c>, or null (#311). Model binding
    /// reads a query, form, route or header value of the enum through it. The framework's
    /// <c>EnumConverter</c> reads the member name and the number, as without the attribute.
    /// </summary>
    private static string? OwnEnumConverter(INamedTypeSymbol enumSymbol)
    {
        var attribute = enumSymbol.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.ComponentModel.TypeConverterAttribute");
        var converter = attribute?.ConstructorArguments.FirstOrDefault().Value switch
        {
            ITypeSymbol type => type.ToDisplayString(),
            string name => name.Split(',')[0].Trim(),
            _ => null,
        };
        return converter is null or "System.ComponentModel.EnumConverter" ? null : converter;
    }

    private static EnumType? BuildEnum(
        INamedTypeSymbol enumSymbol, TypeId id, SerializationContext serialization, IReadOnlyDictionary<string, NamingConvention>? enumConverters,
        FilterContext filter, ICollection<SignWeaveDiagnostic>? warnings)
    {
        // Apply filter: skip excluded enums entirely.
        var decision = filter.Resolve(enumSymbol);
        if (!decision.IsIncluded)
            return null;

        // Wire format (ADR 0023): a converter in the options (or the enumNaming override) wins over a
        // type-level [JsonConverter]; without either, enums are integers. (REST surface is authoritative.)
        // Among the converters in the options, the one for this enum alone
        // (JsonStringEnumConverter<T>, #233) comes before the one for every enum.
        EnumWireFormat wireFormat;
        if (enumConverters is not null && enumConverters.TryGetValue(enumSymbol.ToDisplayString(), out var ownNaming))
        {
            wireFormat = new StringEnumWireFormat(ownNaming);
        }
        else if (serialization.Rest.StringEnumsEnabled)
        {
            wireFormat = new StringEnumWireFormat(serialization.Rest.DefaultEnumNaming);
        }
        else
        {
            wireFormat = EnumConverters.Read(enumSymbol, readSubclassNaming: true, out var unreadable) ?? new IntegerEnumWireFormat();
            if (unreadable is not null)
            {
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.EnumConverterNamingUnknown,
                    enumSymbol.ToDisplayString(),
                    $"the converter '{unreadable}' derives from JsonStringEnumConverter, but its naming policy could not be read "
                    + "(only a parameterless constructor calling base(JsonNamingPolicy.X) is understood); member names are taken as written."));
            }
        }

        var members = new List<EnumMember>();
        foreach (var member in enumSymbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (member.IsImplicitlyDeclared)
                continue;

            // A ulong above long.MaxValue keeps its bits (EnumType.NumberOf reads them back).
            var integerValue = member.ConstantValue switch
            {
                null => 0L,
                ulong unsigned => unchecked((long)unsigned),
                var constant => Convert.ToInt64(constant, System.Globalization.CultureInfo.InvariantCulture),
            };
            // [JsonStringEnumMemberName] wins over the naming policy wherever the string format applies.
            var explicitName = member.GetAttributes()
                .FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonStringEnumMemberNameAttribute")
                ?.ConstructorArguments.FirstOrDefault().Value as string;
            var wireName = wireFormat is StringEnumWireFormat str
                ? explicitName ?? ApplyNamingConvention(member.Name, str.Naming)
                : member.Name;

            members.Add(new EnumMember
            {
                Name = member.Name,
                IntegerValue = integerValue,
                WireName = wireName,
                ExplicitWireName = explicitName,
                XmlDoc = XmlDocReader.GetSummary(member),
            });
        }

        var emittedName = decision.RenamedTo ?? enumSymbol.Name;

        var enumType = new EnumType
        {
            Id = id,
            Name = emittedName,
            Namespace = enumSymbol.ContainingNamespace?.IsGlobalNamespace == false
                ? enumSymbol.ContainingNamespace.ToDisplayString()
                : null,
            XmlDoc = XmlDocReader.GetSummary(enumSymbol),
            Obsolete = ObsoleteReader.Read(enumSymbol),
            Source = null,
            Filter = filter.ToMetadata(decision),
            WireFormat = wireFormat,
            Members = members,
            IsFlags = enumSymbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.FlagsAttribute"),
            UnderlyingType = enumSymbol.EnumUnderlyingType?.SpecialType switch
            {
                SpecialType.System_SByte => EnumUnderlyingType.SByte,
                SpecialType.System_Byte => EnumUnderlyingType.Byte,
                SpecialType.System_Int16 => EnumUnderlyingType.Int16,
                SpecialType.System_UInt16 => EnumUnderlyingType.UInt16,
                SpecialType.System_UInt32 => EnumUnderlyingType.UInt32,
                SpecialType.System_Int64 => EnumUnderlyingType.Int64,
                SpecialType.System_UInt64 => EnumUnderlyingType.UInt64,
                _ => EnumUnderlyingType.Int32,
            },
        };

        // The server writes an integer enum as a JSON number with all its digits. A client that
        // holds numbers as doubles does not have every integer beyond 2^53 - 1 (#234).
        if (wireFormat is IntegerEnumWireFormat && enumType.DoublePrecisionLoss() is { } loss)
        {
            warnings?.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.EnumMemberNotSafeInteger,
                enumSymbol.ToDisplayString(),
                WideEnumMessage("the server writes the enum as a JSON number", loss)));
        }

        // Members whose JSON names are the same, e.g. Mode, mode and MODE under camelCase (#311).
        if (wireFormat is StringEnumWireFormat)
        {
            foreach (var shared in members.GroupBy(m => m.WireName, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                var names = shared.Select(m => $"'{m.Name}'").ToList();
                warnings?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.EnumMembersShareJsonName,
                    enumSymbol.ToDisplayString(),
                    $"{string.Join(", ", names.SkipLast(1))} and {names[^1]} have the same JSON name '{shared.Key}'. "
                    + $"In JSON neither the server nor a client can tell them apart: each reads '{shared.Key}' as one member. "
                    + (enumType.HasNamesDifferingOnlyInCase()
                        ? $"In a path, a query, a header and a form the typescript, vue and react clients send the number of {names[0]} for '{shared.Key}'; "
                          + "the dotnet client sends the number of the member it holds."
                        : $"In a path, a query, a header and a form the typescript, vue and react clients send the name {names[0]} for '{shared.Key}'; "
                          + "the dotnet client sends the name of the member it holds.")));
            }
        }

        return enumType;
    }

    private static string WideEnumMessage(string what, string loss)
        => $"{what}, and JavaScript holds numbers as doubles, which have every integer up to 2^53 - 1 only. {loss} "
           + "The dotnet client is exact. Write the enum as a string (JsonStringEnumConverter) to have every member in every client.";

    /// <summary>
    /// A string enum that a property writes as a number (a property-level
    /// <c>JsonNumberEnumConverter</c>) is a number at that property, with the loss of one (#234).
    /// The enum itself reports nothing: its names are exact.
    /// </summary>
    private static void ReportWideEnumsWrittenAsNumbers(IEnumerable<TypeId> defined, TypeRegistry registry, ICollection<SignWeaveDiagnostic> warnings)
    {
        foreach (var record in defined.Select(registry.DefinitionFor).OfType<RecordType>())
        {
            foreach (var field in record.Fields)
            {
                if (field is not { EnumWireFormat: IntegerEnumWireFormat, Type: NamedTypeRef named }
                    || registry.DefinitionFor(named.Target) is not EnumType { WireFormat: StringEnumWireFormat } enumType
                    || enumType.DoublePrecisionLoss() is not { } loss)
                {
                    continue;
                }

                var diagnostic = new SignWeaveDiagnostic(
                    DiagnosticCatalog.EnumMemberNotSafeInteger,
                    $"{record.Id.Value}.{field.Name}",
                    WideEnumMessage($"the property's converter writes the enum {enumType.Name} as a JSON number", loss));
                registry.NoteDiagnostics(record.Id, [diagnostic]);
                warnings.Add(diagnostic);
            }
        }
    }

    // The enum member's wire name, exactly as System.Text.Json's naming policy computes it (#126).
    private static string ApplyNamingConvention(string name, NamingConvention convention) => JsonNaming.Apply(name, convention);

    private static void Enqueue(
        INamedTypeSymbol type,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        if (!IsInSourceCompilation(type, compilation, ownedAssemblies))
            return;

        // Strip generic type arguments — we walk the open form.
        var openType = type.OriginalDefinition;
        var key = openType.ToDisplayString();
        if (!seenSymbols.Add(key))
            return;

        queue.Enqueue(openType);
    }

    private static void EnqueueReachableNamedTypes(
        ITypeSymbol type,
        Queue<INamedTypeSymbol> queue,
        HashSet<string> seenSymbols,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        switch (type)
        {
            case INamedTypeSymbol named:
                // Strip Nullable<T> wrapping.
                if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                    && named.TypeArguments.Length == 1)
                {
                    EnqueueReachableNamedTypes(named.TypeArguments[0], queue, seenSymbols, compilation, ownedAssemblies);
                    return;
                }

                // Skip primitives / external types — TypeRefBuilder handles them via PrimitiveRef.
                if (IsInSourceCompilation(named, compilation, ownedAssemblies))
                    Enqueue(named, queue, seenSymbols, compilation, ownedAssemblies);

                foreach (var arg in named.TypeArguments)
                    EnqueueReachableNamedTypes(arg, queue, seenSymbols, compilation, ownedAssemblies);

                break;

            case IArrayTypeSymbol array:
                EnqueueReachableNamedTypes(array.ElementType, queue, seenSymbols, compilation, ownedAssemblies);
                break;
        }
    }

    private static bool IsInSourceCompilation(
        ITypeSymbol type,
        Compilation compilation,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        if (ownedAssemblies is { Count: > 0 })
            return type.ContainingAssembly is not null
                && ownedAssemblies.Contains(type.ContainingAssembly);
        return SymbolEqualityComparer.Default.Equals(type.ContainingAssembly, compilation.Assembly);
    }

    private static ITypeSymbol UnwrapNullable(ITypeSymbol type)
        => type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable ? nullable.TypeArguments[0] : type;
}
