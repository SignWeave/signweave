using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Tests;

public sealed class TypeRendererTests
{
    // No definitions: every NamedTypeRef falls back to the simple name derived from its TypeId.
    private static readonly TypeNameResolver NoDefinitions = new([]);

    [Theory]
    [InlineData(PrimitiveKind.Boolean, "boolean")]
    [InlineData(PrimitiveKind.String, "string")]
    [InlineData(PrimitiveKind.Int32, "number")]
    [InlineData(PrimitiveKind.Int64, "number")]
    [InlineData(PrimitiveKind.UInt32, "number")]
    [InlineData(PrimitiveKind.Double, "number")]
    [InlineData(PrimitiveKind.Decimal, "number")]
    [InlineData(PrimitiveKind.Single, "number")]
    [InlineData(PrimitiveKind.Byte, "number")]
    [InlineData(PrimitiveKind.SByte, "number")]
    [InlineData(PrimitiveKind.Int16, "number")]
    [InlineData(PrimitiveKind.UInt16, "number")]
    [InlineData(PrimitiveKind.UInt64, "number")]
    [InlineData(PrimitiveKind.Guid, "string")]
    [InlineData(PrimitiveKind.Uri, "string")]
    [InlineData(PrimitiveKind.DateTime, "string")]
    [InlineData(PrimitiveKind.DateTimeOffset, "string")]
    [InlineData(PrimitiveKind.DateOnly, "string")]
    [InlineData(PrimitiveKind.TimeOnly, "string")]
    [InlineData(PrimitiveKind.TimeSpan, "string")]
    [InlineData(PrimitiveKind.Bytes, "string")]
    [InlineData(PrimitiveKind.Object, "unknown")]
    public void Renders_Primitive(PrimitiveKind kind, string expected)
    {
        Assert.Equal(expected, TypeRenderer.Render(new PrimitiveRef(kind), NoDefinitions));
    }

    [Fact]
    public void Renders_NamedType_Without_TypeArguments()
    {
        var named = new NamedTypeRef { Target = new TypeId("Test.Foo") };
        Assert.Equal("Foo", TypeRenderer.Render(named, NoDefinitions));
    }

    [Fact]
    public void Renders_NamedType_With_TypeArguments()
    {
        var named = new NamedTypeRef
        {
            Target = new TypeId("Test.Page<T>"),
            TypeArguments = [new PrimitiveRef(PrimitiveKind.Int32)],
        };
        Assert.Equal("Page<number>", TypeRenderer.Render(named, NoDefinitions));
    }

    [Fact]
    public void Renders_NamedType_With_Multiple_TypeArguments()
    {
        var named = new NamedTypeRef
        {
            Target = new TypeId("Test.Pair<TKey, TValue>"),
            TypeArguments = [new PrimitiveRef(PrimitiveKind.String), new PrimitiveRef(PrimitiveKind.Int32)],
        };
        Assert.Equal("Pair<string, number>", TypeRenderer.Render(named, NoDefinitions));
    }

    [Fact]
    public void Renders_TypeParameterRef_As_The_Parameter_Name()
    {
        Assert.Equal("T", TypeRenderer.Render(new TypeParameterRef("T"), NoDefinitions));
    }

    [Fact]
    public void Renders_Array_Of_Primitives_As_Suffix_Brackets()
    {
        var arr = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.Int32) };
        Assert.Equal("number[]", TypeRenderer.Render(arr, NoDefinitions));
    }

    [Fact]
    public void Renders_Array_With_Nullable_Element_Wraps_In_Union_With_Null()
    {
        var arr = new ArrayTypeRef
        {
            Element = new PrimitiveRef(PrimitiveKind.String),
            ElementNullable = true,
        };
        Assert.Equal("(string | null)[]", TypeRenderer.Render(arr, NoDefinitions));
    }

    [Theory]
    [InlineData(CollectionShape.List)]
    [InlineData(CollectionShape.ReadOnlyList)]
    [InlineData(CollectionShape.Set)]
    [InlineData(CollectionShape.Enumerable)]
    public void Renders_All_List_Shapes_As_Suffix_Brackets(CollectionShape shape)
    {
        var list = new ListTypeRef
        {
            Element = new PrimitiveRef(PrimitiveKind.Int32),
            Shape = shape,
        };
        Assert.Equal("number[]", TypeRenderer.Render(list, NoDefinitions));
    }

    [Fact]
    public void Renders_List_With_Nullable_Element_Wraps_In_Union_With_Null()
    {
        var list = new ListTypeRef
        {
            Element = new PrimitiveRef(PrimitiveKind.String),
            ElementNullable = true,
            Shape = CollectionShape.List,
        };
        Assert.Equal("(string | null)[]", TypeRenderer.Render(list, NoDefinitions));
    }

    [Fact]
    public void Renders_Map_As_Index_Signature()
    {
        var map = new MapTypeRef
        {
            Key = new PrimitiveRef(PrimitiveKind.Guid),
            Value = new PrimitiveRef(PrimitiveKind.String),
        };
        Assert.Equal("{ [key: string]: string }", TypeRenderer.Render(map, NoDefinitions));
    }

    [Fact]
    public void Renders_Map_With_Nullable_Value()
    {
        var map = new MapTypeRef
        {
            Key = new PrimitiveRef(PrimitiveKind.Int32),
            Value = new PrimitiveRef(PrimitiveKind.String),
            ValueNullable = true,
        };
        Assert.Equal("{ [key: string]: (string | null) }", TypeRenderer.Render(map, NoDefinitions));
    }

    [Fact]
    public void Renders_Nested_Generics()
    {
        // Page<List<Foo>>
        var named = new NamedTypeRef
        {
            Target = new TypeId("Test.Page<T>"),
            TypeArguments =
            [
                new ListTypeRef
                {
                    Element = new NamedTypeRef { Target = new TypeId("Test.Foo") },
                    Shape = CollectionShape.List,
                },
            ],
        };
        Assert.Equal("Page<Foo[]>", TypeRenderer.Render(named, NoDefinitions));
    }
}
