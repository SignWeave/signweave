using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Renders an IR <see cref="TypeRef"/> to a C# type expression using
/// fully qualified BCL names so the emitter never has to reason about
/// which <c>using</c>s are present in the consumer file.
/// </summary>
internal static class CSharpTypeRenderer
{
    /// <summary>
    /// Renders <paramref name="typeRef"/> to a C# type expression. A
    /// <see cref="NamedTypeRef"/> is emitted under the name <paramref name="typeNames"/>
    /// resolves for its target, so a type-level <c>[ClientRename]</c> is honoured.
    /// When <paramref name="ownedTypes"/> is provided, any <see cref="NamedTypeRef"/>
    /// whose <c>Target</c> is not present in the set and whose namespace is not a
    /// known framework namespace (<c>System.*</c> / <c>Microsoft.*</c>) falls back
    /// to <c>object</c> to avoid dangling third-party type references in generated code.
    /// Pass <c>null</c> (the default) to suppress the ownership check.
    /// </summary>
    public static string Render(TypeRef typeRef, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes = null) => typeRef switch
    {
        PrimitiveRef prim => RenderPrimitive(prim.Kind),
        NamedTypeRef named => RenderNamed(named, typeNames, ownedTypes),
        TypeParameterRef tp => CSharpIdentifier.Escape(tp.Name),
        ArrayTypeRef arr => RenderArray(arr, typeNames, ownedTypes),
        ListTypeRef list => RenderList(list, typeNames, ownedTypes),
        MapTypeRef map => RenderMap(map, typeNames, ownedTypes),
        BinaryRef => "FileResponse",
        _ => "object",
    };

    private static string RenderPrimitive(PrimitiveKind kind) => kind switch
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
        PrimitiveKind.Guid => "global::System.Guid",
        PrimitiveKind.Uri => "global::System.Uri",
        PrimitiveKind.DateTime => "global::System.DateTime",
        PrimitiveKind.DateTimeOffset => "global::System.DateTimeOffset",
        // DateOnly/TimeOnly do not exist on netstandard2.0. The generator emits
        // a conditional `global using` alias (see GlobalUsingsEmitter) so these
        // identifiers resolve to DateTime/TimeSpan on netstandard2.0 and to the
        // real types on net8.0+. Therefore render them unqualified — qualifying
        // with `global::System.` would resolve to the missing real types on NS2.0.
        PrimitiveKind.DateOnly => "DateOnly",
        PrimitiveKind.TimeOnly => "TimeOnly",
        PrimitiveKind.TimeSpan => "global::System.TimeSpan",
        PrimitiveKind.Bytes => "byte[]",
        PrimitiveKind.Object => "object",
        _ => "object",
    };

    private static string RenderNamed(NamedTypeRef named, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        // A third-party type that is not owned (not a BCL/framework namespace) falls back to object.
        // Framework types (System.*, Microsoft.*) may stay — they resolve in any .NET context.
        if (ownedTypes is not null && !ownedTypes.Contains(named.Target))
        {
            var typeValue = named.Target.Value;
            var isFramework = typeValue.StartsWith("System.", StringComparison.Ordinal)
                || typeValue.StartsWith("Microsoft.", StringComparison.Ordinal);
            if (!isFramework)
                return "object";
        }

        var baseName = typeNames.Resolve(named.Target);
        if (named.TypeArguments.Count == 0)
            return baseName;
        var args = string.Join(", ", named.TypeArguments.Select((a, i) => Render(a, typeNames, ownedTypes) + (named.NullableArguments.Contains(i) ? "?" : "")));
        return $"{baseName}<{args}>";
    }

    private static string RenderArray(ArrayTypeRef arr, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        var element = Render(arr.Element, typeNames, ownedTypes);
        return arr.ElementNullable ? $"{element}?[]" : $"{element}[]";
    }

    private static string RenderList(ListTypeRef list, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        var element = Render(list.Element, typeNames, ownedTypes);
        var elementWithNull = list.ElementNullable ? element + "?" : element;
        return list.Shape switch
        {
            CollectionShape.List => $"global::System.Collections.Generic.IList<{elementWithNull}>",
            CollectionShape.ReadOnlyList => $"global::System.Collections.Generic.IReadOnlyList<{elementWithNull}>",
            CollectionShape.Set => $"global::System.Collections.Generic.IReadOnlyCollection<{elementWithNull}>",
            CollectionShape.Enumerable => $"global::System.Collections.Generic.IEnumerable<{elementWithNull}>",
            _ => $"global::System.Collections.Generic.IEnumerable<{elementWithNull}>",
        };
    }

    private static string RenderMap(MapTypeRef map, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        var key = Render(map.Key, typeNames, ownedTypes);
        var value = Render(map.Value, typeNames, ownedTypes);
        var valueWithNull = map.ValueNullable ? value + "?" : value;
        return $"global::System.Collections.Generic.IReadOnlyDictionary<{key}, {valueWithNull}>";
    }
}
