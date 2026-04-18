using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

/// <summary>
/// Renders an IR <see cref="TypeRef"/> to a C# type expression using
/// fully qualified BCL names so the emitter never has to reason about
/// which <c>using</c>s are present in the consumer file.
/// </summary>
internal static class CSharpTypeRenderer
{
    public static string Render(TypeRef typeRef) => typeRef switch
    {
        PrimitiveRef prim => RenderPrimitive(prim.Kind),
        NamedTypeRef named => RenderNamed(named),
        TypeParameterRef tp => tp.Name,
        ArrayTypeRef arr => RenderArray(arr),
        ListTypeRef list => RenderList(list),
        MapTypeRef map => RenderMap(map),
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

    private static string RenderNamed(NamedTypeRef named)
    {
        var baseName = Naming.TypeIdToCsName(named.Target);
        if (named.TypeArguments.Count == 0)
            return baseName;
        var args = string.Join(", ", named.TypeArguments.Select(Render));
        return $"{baseName}<{args}>";
    }

    private static string RenderArray(ArrayTypeRef arr)
    {
        var element = Render(arr.Element);
        return arr.ElementNullable ? $"{element}?[]" : $"{element}[]";
    }

    private static string RenderList(ListTypeRef list)
    {
        var element = Render(list.Element);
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

    private static string RenderMap(MapTypeRef map)
    {
        var key = Render(map.Key);
        var value = Render(map.Value);
        var valueWithNull = map.ValueNullable ? value + "?" : value;
        return $"global::System.Collections.Generic.IReadOnlyDictionary<{key}, {valueWithNull}>";
    }
}
