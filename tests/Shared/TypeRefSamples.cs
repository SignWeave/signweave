using SignWeave.Core.IR;

namespace SignWeave.Tests.Shared;

/// <summary>
/// Samples of every kind of type reference the IR has, with what a query or a form carries of
/// each (#290, <see cref="FlatValues"/>). The query and form builders of each adapter are tested
/// with them: a kind the table does not list must make the generator throw, never reach a
/// request as its <c>String()</c>. A new kind of type reference fails here until it has samples.
/// </summary>
internal static class TypeRefSamples
{
    /// <param name="enumType">An enum of the model.</param>
    /// <param name="recordType">A record of the model.</param>
    public static IReadOnlyList<(TypeRef Type, FlatValueKind Kind)> All(TypeId enumType, TypeId recordType)
    {
        var color = new NamedTypeRef { Target = enumType };
        var item = new NamedTypeRef { Target = recordType };
        var text = new PrimitiveRef(PrimitiveKind.String);
        var texts = new ListTypeRef { Element = text, Shape = CollectionShape.List };
        var samples = new List<(TypeRef, FlatValueKind)>();
        foreach (var kind in typeof(TypeRef).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(TypeRef)) && !t.IsAbstract).OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            samples.AddRange(kind.Name switch
            {
                // The any-type stands for a type the model has no definition for, such as a
                // framework enum: it is written as its text (#290). The extractor leaves `object`
                // itself out, which it tells apart by the C# type. A named type the model has no
                // definition for is written as its text as well.
                nameof(PrimitiveRef) => [(text, FlatValueKind.Value), (new PrimitiveRef(PrimitiveKind.Object), FlatValueKind.Value)],
                nameof(NamedTypeRef) => [(color, FlatValueKind.Value), (new NamedTypeRef { Target = new TypeId("System.DayOfWeek") }, FlatValueKind.Value), (item, FlatValueKind.None)],
                nameof(ArrayTypeRef) => [(new ArrayTypeRef { Element = color }, FlatValueKind.Values), (new ArrayTypeRef { Element = item }, FlatValueKind.None)],
                nameof(ListTypeRef) => [(texts, FlatValueKind.Values), (new ListTypeRef { Element = texts, Shape = CollectionShape.List }, FlatValueKind.None)],
                nameof(MapTypeRef) =>
                [
                    (new MapTypeRef { Key = color, Value = texts }, FlatValueKind.Dictionary),
                    (new MapTypeRef { Key = text, Value = item }, FlatValueKind.None),
                    (new MapTypeRef { Key = item, Value = text }, FlatValueKind.None),
                    (new MapTypeRef { Key = text, Value = new MapTypeRef { Key = text, Value = text } }, FlatValueKind.None),
                ],
                nameof(BinaryRef) => [(new BinaryRef(), FlatValueKind.None)],
                nameof(TypeParameterRef) => [(new TypeParameterRef("T"), FlatValueKind.None)],
                _ => throw new InvalidOperationException(
                    $"The IR has a new kind of type reference, {kind.Name}: give it samples here, and the query and form builders a rule for it."),
            });
        }
        return samples;
    }
}
