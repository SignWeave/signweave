using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Renders an IR <see cref="TypeRef"/> to a TypeScript type expression.
/// Top-level nullability is the caller's job — this only handles the type's
/// own shape and element nullability inside collections.
/// </summary>
internal static class TypeRenderer
{
    /// <summary>
    /// Renders <paramref name="typeRef"/> to a TypeScript type expression. A
    /// <see cref="NamedTypeRef"/> is emitted under the name <paramref name="typeNames"/>
    /// resolves for its target, so a type-level <c>[ClientRename]</c> is honoured.
    /// When <paramref name="ownedTypes"/> is provided, any <see cref="NamedTypeRef"/>
    /// whose <c>Target</c> is not present in the set is an external/unmapped type
    /// and falls back to <c>unknown</c> (prevents dangling references in generated TS).
    /// Pass <c>null</c> (the default) to suppress the ownership check — backward-compatible
    /// with callers that don't have model context.
    /// </summary>
    public static string Render(TypeRef typeRef, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes = null) => typeRef switch
    {
        PrimitiveRef prim => RenderPrimitive(prim.Kind),
        NamedTypeRef named => RenderNamed(named, typeNames, ownedTypes),
        TypeParameterRef tp => tp.Name,
        ArrayTypeRef arr => RenderElement(arr.Element, arr.ElementNullable, typeNames, ownedTypes) + "[]",
        ListTypeRef list => RenderElement(list.Element, list.ElementNullable, typeNames, ownedTypes) + "[]",
        MapTypeRef map => $"{{ [key: string]: {RenderElement(map.Value, map.ValueNullable, typeNames, ownedTypes)} }}",
        BinaryRef => "Blob",
        _ => "unknown",
    };

    private static string RenderPrimitive(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Boolean => "boolean",
        PrimitiveKind.String => "string",
        PrimitiveKind.Byte or PrimitiveKind.SByte
            or PrimitiveKind.Int16 or PrimitiveKind.UInt16
            or PrimitiveKind.Int32 or PrimitiveKind.UInt32
            or PrimitiveKind.Int64 or PrimitiveKind.UInt64
            or PrimitiveKind.Single or PrimitiveKind.Double or PrimitiveKind.Decimal => "number",
        PrimitiveKind.Guid => "string",
        PrimitiveKind.Uri => "string",
        PrimitiveKind.DateTime or PrimitiveKind.DateTimeOffset
            or PrimitiveKind.DateOnly or PrimitiveKind.TimeOnly
            or PrimitiveKind.TimeSpan => "string",
        PrimitiveKind.Bytes => "string",
        PrimitiveKind.Object => "unknown",
        _ => "unknown",
    };

    private static string RenderNamed(NamedTypeRef named, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        // P3: external/unmapped type — not a known BCL primitive and not an owned emitted type.
        if (ownedTypes is not null && !ownedTypes.Contains(named.Target))
            return "unknown";

        var baseName = typeNames.Resolve(named.Target);
        if (named.TypeArguments.Count == 0)
            return baseName;

        var args = string.Join(", ", named.TypeArguments.Select(a => Render(a, typeNames, ownedTypes)));
        return $"{baseName}<{args}>";
    }

    private static string RenderElement(TypeRef element, bool nullable, TypeNameResolver typeNames, HashSet<TypeId>? ownedTypes)
    {
        var rendered = Render(element, typeNames, ownedTypes);
        if (!nullable)
            return rendered;

        // For union-y inner types, parens keep precedence sensible:
        //   `(string | null)[]`, `{ [key: string]: string | null }` (no parens needed inside braces).
        return $"({rendered} | null)";
    }
}
