using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps an <see cref="ITypeSymbol"/> at a use-site to the appropriate
/// <see cref="TypeRef"/>. Top-level nullability is intentionally not encoded
/// here - see <c>Analysis.NullabilityAnalyzer</c> for that.
/// </summary>
internal static class TypeRefBuilder
{
    /// <summary>
    /// Build a <see cref="TypeRef"/> for the given symbol. Strips top-level
    /// <c>Nullable&lt;T&gt;</c> wrapping (reduces <c>int?</c> to
    /// <c>PrimitiveRef(Int32)</c>). Element-level nullability inside collections
    /// IS preserved.
    /// </summary>
    public static TypeRef Build(ITypeSymbol symbol, TypeRegistry registry) => Build(symbol, registry, json: false);

    /// <summary>
    /// <see cref="Build(ITypeSymbol, TypeRegistry)"/> for a type System.Text.Json writes and reads:
    /// a body, a response, a hub payload and their members. A class of the backend's that derives
    /// from a collection is the collection it is on the wire, a JSON array or object (#293,
    /// ADR 0042). A query and a form are model binding's and keep <see cref="Build(ITypeSymbol, TypeRegistry)"/>.
    /// </summary>
    public static TypeRef BuildJson(ITypeSymbol symbol, TypeRegistry registry) => Build(symbol, registry, json: true);

    private static TypeRef Build(ITypeSymbol symbol, TypeRegistry registry, bool json)
    {
        // Strip top-level Nullable<T> for value types (int? -> int).
        if (symbol is INamedTypeSymbol named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && named.TypeArguments.Length == 1)
        {
            return Build(named.TypeArguments[0], registry, json);
        }

        // Type parameter references (T inside Page<T>).
        if (symbol is ITypeParameterSymbol typeParam)
            return new TypeParameterRef(typeParam.Name);

        // Bytes (#171): System.Text.Json writes and reads a byte[], a ReadOnlyMemory<byte> and a
        // Memory<byte> as one Base64 string, and model binding reads a byte[] from one Base64
        // value. Every other collection of bytes (List<byte>, byte?[]) is an array of numbers.
        if (IsBytes(symbol))
            return new PrimitiveRef(PrimitiveKind.Bytes);

        // Arrays.
        if (symbol is IArrayTypeSymbol array)
        {
            return new ArrayTypeRef
            {
                Element = Build(array.ElementType, registry, json),
                ElementNullable = array.ElementType.NullableAnnotation == NullableAnnotation.Annotated,
            };
        }

        // Primitives by SpecialType.
        var primitive = ResolvePrimitive(symbol);
        if (primitive is { } kind)
            return new PrimitiveRef(kind);

        // Named types past this point.
        if (symbol is not INamedTypeSymbol namedType)
            return new PrimitiveRef(PrimitiveKind.Object);

        // Special primitives by full name (Guid, Uri, DateTime[Offset], DateOnly, TimeOnly, TimeSpan).
        primitive = ResolvePrimitiveByFullName(namedType);
        if (primitive is { } primKind)
            return new PrimitiveRef(primKind);

        // Map: Dictionary<,>, IDictionary<,>, IReadOnlyDictionary<,>, etc.
        if (TryBuildMap(namedType, registry, json, out var mapRef))
            return mapRef!;

        // List-like collections.
        if (TryBuildList(namedType, registry, json, out var listRef))
            return listRef!;

        // Generic IEnumerable<T> as a fallback collection.
        if (TryBuildEnumerable(namedType, registry, json, out var enumRef))
            return enumRef!;

        // A class of the backend's that derives from a collection (#293).
        if (json && TryBuildCollectionClass(namedType, registry, out var collectionRef))
            return collectionRef!;

        // Fall back to NamedTypeRef.
        var args = namedType.TypeArguments.Select(t => Build(t, registry, json)).ToList();
        return new NamedTypeRef
        {
            Target = registry.GetOrCreateId(namedType),
            TypeArguments = args,
        };
    }

    /// <summary>Whether the model has a primitive for the type: a number, a string, a date, a <c>Guid</c> and the like.</summary>
    public static bool IsPrimitive(ITypeSymbol symbol)
        => ResolvePrimitive(symbol) is not null || (symbol is INamedTypeSymbol named && ResolvePrimitiveByFullName(named) is not null);

    /// <summary>Whether the serializer writes the type as one Base64 string: <c>byte[]</c> and the two memory types of bytes.</summary>
    public static bool IsBytes(ITypeSymbol symbol) => symbol switch
    {
        IArrayTypeSymbol { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } => true,
        INamedTypeSymbol { TypeArguments: [{ SpecialType: SpecialType.System_Byte }] } named
            => named.OriginalDefinition.ToDisplayString() is "System.ReadOnlyMemory<T>" or "System.Memory<T>",
        _ => false,
    };

    private static PrimitiveKind? ResolvePrimitive(ITypeSymbol symbol) => symbol.SpecialType switch
    {
        SpecialType.System_Boolean => PrimitiveKind.Boolean,
        SpecialType.System_String => PrimitiveKind.String,
        SpecialType.System_Byte => PrimitiveKind.Byte,
        SpecialType.System_SByte => PrimitiveKind.SByte,
        SpecialType.System_Int16 => PrimitiveKind.Int16,
        SpecialType.System_UInt16 => PrimitiveKind.UInt16,
        SpecialType.System_Int32 => PrimitiveKind.Int32,
        SpecialType.System_UInt32 => PrimitiveKind.UInt32,
        SpecialType.System_Int64 => PrimitiveKind.Int64,
        SpecialType.System_UInt64 => PrimitiveKind.UInt64,
        SpecialType.System_Single => PrimitiveKind.Single,
        SpecialType.System_Double => PrimitiveKind.Double,
        SpecialType.System_Decimal => PrimitiveKind.Decimal,
        SpecialType.System_DateTime => PrimitiveKind.DateTime,
        SpecialType.System_Object => PrimitiveKind.Object,
        _ => null,
    };

    private static PrimitiveKind? ResolvePrimitiveByFullName(INamedTypeSymbol named)
    {
        var fullName = named.OriginalDefinition.ToDisplayString();
        return fullName switch
        {
            "System.Guid" => PrimitiveKind.Guid,
            "System.Uri" => PrimitiveKind.Uri,
            "System.DateTimeOffset" => PrimitiveKind.DateTimeOffset,
            "System.DateOnly" => PrimitiveKind.DateOnly,
            "System.TimeOnly" => PrimitiveKind.TimeOnly,
            "System.TimeSpan" => PrimitiveKind.TimeSpan,
            // Any JSON value: the client side has no better type for it than its own "any" (#45).
            "System.Text.Json.JsonElement" or "System.Text.Json.JsonDocument"
                or "System.Text.Json.Nodes.JsonNode" or "System.Text.Json.Nodes.JsonObject"
                or "System.Text.Json.Nodes.JsonArray" or "System.Text.Json.Nodes.JsonValue" => PrimitiveKind.Object,
            _ => null,
        };
    }

    private static readonly HashSet<string> ListShapes = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.List<T>",
        "System.Collections.Generic.IList<T>",
    };

    private static readonly HashSet<string> ReadOnlyListShapes = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.IReadOnlyList<T>",
        "System.Collections.Generic.IReadOnlyCollection<T>",
    };

    private static readonly HashSet<string> SetShapes = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.HashSet<T>",
        "System.Collections.Generic.ISet<T>",
        "System.Collections.Generic.IReadOnlySet<T>",
    };

    private static readonly HashSet<string> EnumerableShapes = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.IEnumerable<T>",
        "System.Collections.Generic.ICollection<T>",
        // On the wire a JSON array like the others: ASP.NET Core writes the items one by one,
        // and a client reads them all (#59). A hub method that streams is not built from this;
        // it is left out before its types are looked at (#65).
        "System.Collections.Generic.IAsyncEnumerable<T>",
    };

    private static readonly HashSet<string> MapShapes = new(StringComparer.Ordinal)
    {
        "System.Collections.Generic.Dictionary<TKey, TValue>",
        "System.Collections.Generic.IDictionary<TKey, TValue>",
        "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>",
    };

    private static bool TryBuildList(INamedTypeSymbol named, TypeRegistry registry, bool json, out TypeRef? result)
    {
        if (named.TypeArguments.Length != 1)
        {
            result = null;
            return false;
        }

        var openName = named.OriginalDefinition.ToDisplayString();
        CollectionShape? shape = openName switch
        {
            _ when ListShapes.Contains(openName) => CollectionShape.List,
            _ when ReadOnlyListShapes.Contains(openName) => CollectionShape.ReadOnlyList,
            _ when SetShapes.Contains(openName) => CollectionShape.Set,
            _ => null,
        };

        if (shape is null)
        {
            result = null;
            return false;
        }

        var element = named.TypeArguments[0];
        result = new ListTypeRef
        {
            Element = Build(element, registry, json),
            ElementNullable = element.NullableAnnotation == NullableAnnotation.Annotated,
            Shape = shape.Value,
        };
        return true;
    }

    private static bool TryBuildEnumerable(INamedTypeSymbol named, TypeRegistry registry, bool json, out TypeRef? result)
    {
        if (named.TypeArguments.Length != 1)
        {
            result = null;
            return false;
        }

        var openName = named.OriginalDefinition.ToDisplayString();
        if (!EnumerableShapes.Contains(openName))
        {
            result = null;
            return false;
        }

        var element = named.TypeArguments[0];
        result = new ListTypeRef
        {
            Element = Build(element, registry, json),
            ElementNullable = element.NullableAnnotation == NullableAnnotation.Annotated,
            Shape = CollectionShape.Enumerable,
        };
        return true;
    }

    private static bool TryBuildMap(INamedTypeSymbol named, TypeRegistry registry, bool json, out TypeRef? result)
    {
        if (named.TypeArguments.Length != 2)
        {
            result = null;
            return false;
        }

        var openName = named.OriginalDefinition.ToDisplayString();
        if (!MapShapes.Contains(openName))
        {
            result = null;
            return false;
        }

        var value = named.TypeArguments[1];
        result = new MapTypeRef
        {
            Key = Build(named.TypeArguments[0], registry, json),
            Value = Build(value, registry, json),
            ValueNullable = value.NullableAnnotation == NullableAnnotation.Annotated,
        };
        return true;
    }

    /// <summary>
    /// A class or struct of the backend's that is a collection: System.Text.Json writes one that
    /// implements <c>IDictionary&lt;TKey, TValue&gt;</c> or <c>IReadOnlyDictionary&lt;TKey, TValue&gt;</c>
    /// as a JSON object, and one that implements <c>IEnumerable&lt;T&gt;</c> as a JSON array. Its own
    /// properties are not written (measured, ADR 0042). A type of the framework is left as it was
    /// (#288), and so is a type with a converter of its own.
    /// </summary>
    private static bool TryBuildCollectionClass(INamedTypeSymbol named, TypeRegistry registry, out TypeRef? result)
    {
        result = null;
        if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || IsFrameworkType(named)
            || named.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonConverterAttribute"))
        {
            return false;
        }

        var interfaces = named.AllInterfaces;
        var map = interfaces.FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>")
            ?? interfaces.FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");
        if (map is not null)
        {
            var value = map.TypeArguments[1];
            result = new MapTypeRef
            {
                Key = Build(map.TypeArguments[0], registry, json: true),
                Value = Build(value, registry, json: true),
                ValueNullable = value.NullableAnnotation == NullableAnnotation.Annotated,
            };
            return true;
        }

        if (CollectionElement(named) is not { } element)
            return false;

        bool Implements(string openName) => interfaces.Any(i => i.OriginalDefinition.ToDisplayString() == openName);
        var readOnly = false;
        for (var current = named.BaseType; current is not null && !readOnly; current = current.BaseType)
            readOnly = current.OriginalDefinition.ToDisplayString() == "System.Collections.ObjectModel.ReadOnlyCollection<T>";
        result = new ListTypeRef
        {
            Element = Build(element, registry, json: true),
            ElementNullable = element.NullableAnnotation == NullableAnnotation.Annotated,
            Shape = readOnly ? CollectionShape.ReadOnlyList
                : Implements("System.Collections.Generic.ISet<T>") ? CollectionShape.Set
                : Implements("System.Collections.Generic.IList<T>") ? CollectionShape.List
                : Implements("System.Collections.Generic.IReadOnlyList<T>") ? CollectionShape.ReadOnlyList
                : CollectionShape.Enumerable,
        };
        return true;
    }

    /// <summary>
    /// The element types of a class of the backend's that derives from a collection: the key and
    /// the value of a dictionary, the element of a list. Empty for any other type. The walker
    /// reaches the types the collection holds through them.
    /// </summary>
    public static IEnumerable<ITypeSymbol> CollectionClassElements(INamedTypeSymbol named)
    {
        if (named.TypeKind is not (TypeKind.Class or TypeKind.Struct) || IsFrameworkType(named))
            return [];

        var map = named.AllInterfaces.FirstOrDefault(i => i.OriginalDefinition.ToDisplayString()
            is "System.Collections.Generic.IDictionary<TKey, TValue>" or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");
        if (map is not null)
            return map.TypeArguments;
        return CollectionElement(named) is { } element ? [element] : [];
    }

    private static ITypeSymbol? CollectionElement(INamedTypeSymbol named)
        => named.AllInterfaces.FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0];

    private static bool IsFrameworkType(INamedTypeSymbol named)
        => named.ContainingNamespace?.ToDisplayString() is { } ns
            && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal) || ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal));
}
