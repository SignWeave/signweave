using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests;

public sealed class CSharpTypeRendererTests
{
    // No definitions: every NamedTypeRef falls back to the simple name derived from its TypeId.
    private static readonly TypeNameResolver NoDefinitions = new([]);

    [Theory]
    [InlineData(PrimitiveKind.Boolean, "bool")]
    [InlineData(PrimitiveKind.String, "string")]
    [InlineData(PrimitiveKind.Byte, "byte")]
    [InlineData(PrimitiveKind.SByte, "sbyte")]
    [InlineData(PrimitiveKind.Int16, "short")]
    [InlineData(PrimitiveKind.UInt16, "ushort")]
    [InlineData(PrimitiveKind.Int32, "int")]
    [InlineData(PrimitiveKind.UInt32, "uint")]
    [InlineData(PrimitiveKind.Int64, "long")]
    [InlineData(PrimitiveKind.UInt64, "ulong")]
    [InlineData(PrimitiveKind.Single, "float")]
    [InlineData(PrimitiveKind.Double, "double")]
    [InlineData(PrimitiveKind.Decimal, "decimal")]
    [InlineData(PrimitiveKind.Guid, "global::System.Guid")]
    [InlineData(PrimitiveKind.Uri, "global::System.Uri")]
    [InlineData(PrimitiveKind.DateTime, "global::System.DateTime")]
    [InlineData(PrimitiveKind.DateTimeOffset, "global::System.DateTimeOffset")]
    // DateOnly / TimeOnly render unqualified — they resolve via the
    // conditional global-using alias emitted by GlobalUsingsEmitter
    // (DateTime / TimeSpan on netstandard2.0, real DateOnly / TimeOnly
    // on net8.0+).
    [InlineData(PrimitiveKind.DateOnly, "DateOnly")]
    [InlineData(PrimitiveKind.TimeOnly, "TimeOnly")]
    [InlineData(PrimitiveKind.TimeSpan, "global::System.TimeSpan")]
    [InlineData(PrimitiveKind.Bytes, "byte[]")]
    [InlineData(PrimitiveKind.Object, "object")]
    public void Renders_Primitive(PrimitiveKind kind, string expected)
    {
        Assert.Equal(expected, CSharpTypeRenderer.Render(new PrimitiveRef(kind), NoDefinitions));
    }

    [Fact]
    public void Renders_Named_Without_TypeArguments()
    {
        var named = new NamedTypeRef { Target = new TypeId("Test.Foo") };
        Assert.Equal("Foo", CSharpTypeRenderer.Render(named, NoDefinitions));
    }

    [Fact]
    public void Renders_Named_With_Generic_Argument()
    {
        var named = new NamedTypeRef
        {
            Target = new TypeId("Test.Page<T>"),
            TypeArguments = [new PrimitiveRef(PrimitiveKind.Int32)],
        };
        Assert.Equal("Page<int>", CSharpTypeRenderer.Render(named, NoDefinitions));
    }

    [Fact]
    public void Renders_TypeParameterRef_As_Name()
    {
        Assert.Equal("T", CSharpTypeRenderer.Render(new TypeParameterRef("T"), NoDefinitions));
    }

    [Fact]
    public void Renders_Array_Of_Primitive()
    {
        var arr = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.Int32) };
        Assert.Equal("int[]", CSharpTypeRenderer.Render(arr, NoDefinitions));
    }

    [Fact]
    public void Renders_Array_With_Nullable_Element_As_NullableSquare()
    {
        var arr = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.String), ElementNullable = true };
        Assert.Equal("string?[]", CSharpTypeRenderer.Render(arr, NoDefinitions));
    }

    [Theory]
    [InlineData(CollectionShape.List, "global::System.Collections.Generic.IList<int>")]
    [InlineData(CollectionShape.ReadOnlyList, "global::System.Collections.Generic.IReadOnlyList<int>")]
    [InlineData(CollectionShape.Set, "global::System.Collections.Generic.IReadOnlyCollection<int>")]
    [InlineData(CollectionShape.Enumerable, "global::System.Collections.Generic.IEnumerable<int>")]
    public void Renders_List_Shape(CollectionShape shape, string expected)
    {
        var list = new ListTypeRef { Element = new PrimitiveRef(PrimitiveKind.Int32), Shape = shape };
        Assert.Equal(expected, CSharpTypeRenderer.Render(list, NoDefinitions));
    }

    [Fact]
    public void Renders_List_With_Nullable_Element()
    {
        var list = new ListTypeRef
        {
            Element = new PrimitiveRef(PrimitiveKind.String),
            Shape = CollectionShape.ReadOnlyList,
            ElementNullable = true,
        };
        Assert.Equal("global::System.Collections.Generic.IReadOnlyList<string?>", CSharpTypeRenderer.Render(list, NoDefinitions));
    }

    [Fact]
    public void Renders_Map()
    {
        var map = new MapTypeRef { Key = new PrimitiveRef(PrimitiveKind.Guid), Value = new PrimitiveRef(PrimitiveKind.String) };
        Assert.Equal("global::System.Collections.Generic.IReadOnlyDictionary<global::System.Guid, string>", CSharpTypeRenderer.Render(map, NoDefinitions));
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
        Assert.Equal("global::System.Collections.Generic.IReadOnlyDictionary<int, string?>", CSharpTypeRenderer.Render(map, NoDefinitions));
    }

    [Fact]
    public void Renders_Nested_Generics()
    {
        var outer = new NamedTypeRef
        {
            Target = new TypeId("Test.Page<T>"),
            TypeArguments =
            [
                new ListTypeRef
                {
                    Element = new NamedTypeRef { Target = new TypeId("Test.Foo") },
                    Shape = CollectionShape.ReadOnlyList,
                },
            ],
        };
        Assert.Equal("Page<global::System.Collections.Generic.IReadOnlyList<Foo>>", CSharpTypeRenderer.Render(outer, NoDefinitions));
    }
}
