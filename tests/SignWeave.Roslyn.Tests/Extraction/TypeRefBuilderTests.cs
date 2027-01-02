using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class TypeRefBuilderTests
{
    [Theory]
    [InlineData("int", PrimitiveKind.Int32)]
    [InlineData("string", PrimitiveKind.String)]
    [InlineData("bool", PrimitiveKind.Boolean)]
    [InlineData("long", PrimitiveKind.Int64)]
    [InlineData("double", PrimitiveKind.Double)]
    [InlineData("decimal", PrimitiveKind.Decimal)]
    [InlineData("System.Guid", PrimitiveKind.Guid)]
    [InlineData("System.DateTime", PrimitiveKind.DateTime)]
    [InlineData("System.DateTimeOffset", PrimitiveKind.DateTimeOffset)]
    [InlineData("System.DateOnly", PrimitiveKind.DateOnly)]
    [InlineData("System.TimeOnly", PrimitiveKind.TimeOnly)]
    [InlineData("System.TimeSpan", PrimitiveKind.TimeSpan)]
    [InlineData("System.Uri", PrimitiveKind.Uri)]
    public void Maps_Primitive_Types(string csharpType, PrimitiveKind expected)
    {
        var typeRef = ResolveType($"{csharpType} Value");

        var prim = Assert.IsType<PrimitiveRef>(typeRef);
        Assert.Equal(expected, prim.Kind);
    }

    [Fact]
    public void Maps_Nullable_Value_Type_To_Underlying_Primitive()
    {
        var typeRef = ResolveType("int? Value");

        var prim = Assert.IsType<PrimitiveRef>(typeRef);
        Assert.Equal(PrimitiveKind.Int32, prim.Kind);
    }

    [Fact]
    public void Maps_Array_To_ArrayTypeRef()
    {
        var typeRef = ResolveType("int[] Value");

        var arr = Assert.IsType<ArrayTypeRef>(typeRef);
        Assert.Equal(PrimitiveKind.Int32, Assert.IsType<PrimitiveRef>(arr.Element).Kind);
        Assert.False(arr.ElementNullable);
    }

    [Theory]
    [InlineData("byte[]")]
    [InlineData("byte[]?")]
    [InlineData("System.ReadOnlyMemory<byte>")]
    [InlineData("System.Memory<byte>")]
    [InlineData("System.ReadOnlyMemory<byte>?")]
    public void Maps_What_The_Serializer_Writes_As_Base64_To_Bytes(string csharpType)
    {
        // #171: one Base64 string on the wire, not an array of numbers.
        var typeRef = ResolveType($"{csharpType} Value");

        Assert.Equal(PrimitiveKind.Bytes, Assert.IsType<PrimitiveRef>(typeRef).Kind);
    }

    [Theory]
    [InlineData("byte?[]")]
    [InlineData("sbyte[]")]
    [InlineData("byte[,]")]
    [InlineData("System.ReadOnlyMemory<int>")]
    public void Does_Not_Map_Other_Arrays_And_Memory_Types_To_Bytes(string csharpType)
        => Assert.IsNotType<PrimitiveRef>(ResolveType($"{csharpType} Value"));

    [Theory]
    [InlineData("System.Collections.Generic.List<byte>")]
    [InlineData("System.Collections.Generic.IEnumerable<byte>")]
    public void A_List_Of_Bytes_Stays_A_List_Of_Numbers(string csharpType)
    {
        var list = Assert.IsType<ListTypeRef>(ResolveType($"{csharpType} Value"));

        Assert.Equal(PrimitiveKind.Byte, Assert.IsType<PrimitiveRef>(list.Element).Kind);
    }

    [Fact]
    public void Maps_Array_With_Nullable_Element_Records_ElementNullable()
    {
        var typeRef = ResolveType("string?[] Value");

        var arr = Assert.IsType<ArrayTypeRef>(typeRef);
        Assert.True(arr.ElementNullable);
    }

    [Theory]
    [InlineData("System.Collections.Generic.List<int>", CollectionShape.List)]
    [InlineData("System.Collections.Generic.IList<int>", CollectionShape.List)]
    [InlineData("System.Collections.Generic.IReadOnlyList<int>", CollectionShape.ReadOnlyList)]
    [InlineData("System.Collections.Generic.IReadOnlyCollection<int>", CollectionShape.ReadOnlyList)]
    [InlineData("System.Collections.Generic.HashSet<int>", CollectionShape.Set)]
    [InlineData("System.Collections.Generic.ISet<int>", CollectionShape.Set)]
    [InlineData("System.Collections.Generic.IEnumerable<int>", CollectionShape.Enumerable)]
    [InlineData("System.Collections.Generic.ICollection<int>", CollectionShape.Enumerable)]
    // #59: a JSON array on the wire, like the others.
    [InlineData("System.Collections.Generic.IAsyncEnumerable<int>", CollectionShape.Enumerable)]
    public void Maps_List_Like_Collections_With_Correct_Shape(string csharpType, CollectionShape expected)
    {
        var typeRef = ResolveType($"{csharpType} Value");

        var list = Assert.IsType<ListTypeRef>(typeRef);
        Assert.Equal(expected, list.Shape);
        Assert.Equal(PrimitiveKind.Int32, Assert.IsType<PrimitiveRef>(list.Element).Kind);
        Assert.False(list.ElementNullable);
    }

    [Fact]
    public void Maps_List_With_Nullable_Element_Records_ElementNullable()
    {
        var typeRef = ResolveType("System.Collections.Generic.List<string?> Value");

        var list = Assert.IsType<ListTypeRef>(typeRef);
        Assert.True(list.ElementNullable);
    }

    [Fact]
    public void Maps_Dictionary_To_MapTypeRef()
    {
        var typeRef = ResolveType("System.Collections.Generic.Dictionary<System.Guid, string> Value");

        var map = Assert.IsType<MapTypeRef>(typeRef);
        Assert.Equal(PrimitiveKind.Guid, Assert.IsType<PrimitiveRef>(map.Key).Kind);
        Assert.Equal(PrimitiveKind.String, Assert.IsType<PrimitiveRef>(map.Value).Kind);
        Assert.False(map.ValueNullable);
    }

    [Fact]
    public void Maps_Dictionary_With_Nullable_Value_Records_ValueNullable()
    {
        var typeRef = ResolveType("System.Collections.Generic.Dictionary<int, string?> Value");

        var map = Assert.IsType<MapTypeRef>(typeRef);
        Assert.True(map.ValueNullable);
    }

    [Fact]
    public void Maps_Named_Type_To_NamedTypeRef()
    {
        var (typeRef, _) = ResolveTypeAndRegistry(
            propertyDecl: "Other.Foo Value",
            extraSource: "namespace Other; public sealed record Foo(int X);",
            propertyTypeFullName: "Other.Foo");

        var named = Assert.IsType<NamedTypeRef>(typeRef);
        Assert.Empty(named.TypeArguments);
    }

    [Fact]
    public void Maps_Generic_Use_Site_With_Type_Arguments()
    {
        var (typeRef, _) = ResolveTypeAndRegistry(
            propertyDecl: "Other.Page<int> Value",
            extraSource: "namespace Other; public sealed record Page<T>(System.Collections.Generic.IReadOnlyList<T> Items);");

        var named = Assert.IsType<NamedTypeRef>(typeRef);
        Assert.Single(named.TypeArguments);
        Assert.Equal(PrimitiveKind.Int32, Assert.IsType<PrimitiveRef>(named.TypeArguments[0]).Kind);
    }

    [Fact]
    public void Maps_Open_Type_Parameter_To_TypeParameterRef()
    {
        // Use the property `Value` of `Holder<T>` whose type is `T` itself.
        var (typeRef, _) = ResolveTypeAndRegistry(
            propertyDecl: "T Value",
            classDecl: "public sealed record Holder<T>(T Value)");

        var tp = Assert.IsType<TypeParameterRef>(typeRef);
        Assert.Equal("T", tp.Name);
    }

    /// <summary>#320: a type argument that may be null is listed by its position.</summary>
    [Theory]
    [InlineData("Other.Pair<int, string>", new int[0])]
    [InlineData("Other.Pair<int?, string>", new[] { 0 })]
    [InlineData("Other.Pair<int, string?>", new[] { 1 })]
    [InlineData("Other.Pair<int?, string?>", new[] { 0, 1 })]
    public void Maps_The_Nullability_Of_Type_Arguments(string type, int[] nullable)
    {
        var (typeRef, _) = ResolveTypeAndRegistry(
            propertyDecl: $"{type} Value",
            extraSource: "namespace Other; public sealed record Pair<A, B>(A First, B Second);");

        var named = Assert.IsType<NamedTypeRef>(typeRef);
        Assert.Equal(nullable, named.NullableArguments);
        Assert.Equal([new PrimitiveRef(PrimitiveKind.Int32), new PrimitiveRef(PrimitiveKind.String)], named.TypeArguments);
    }

    [Fact]
    public void Caches_Same_Open_Generic_Across_Different_Use_Sites()
    {
        var (a, registry) = ResolveTypeAndRegistry(
            propertyDecl: "Other.Page<int> Value",
            extraSource: "namespace Other; public sealed record Page<T>(System.Collections.Generic.IReadOnlyList<T> Items);");

        var b = ResolveType(
            propertyDecl: "Other.Page<string> Value",
            extraSource: "namespace Other; public sealed record Page<T>(System.Collections.Generic.IReadOnlyList<T> Items);",
            registry: registry);

        // Both refer to Page<T> open form, so the TypeId must match.
        Assert.Equal(
            ((NamedTypeRef)a).Target,
            ((NamedTypeRef)b).Target);
    }

    // ── helpers ──

    private static TypeRef ResolveType(string propertyDecl)
        => ResolveTypeAndRegistry(propertyDecl).TypeRef;

    private static TypeRef ResolveType(string propertyDecl, string extraSource, TypeRegistry registry)
        => ResolveCore(propertyDecl, extraSource, classDecl: null, registry);

    private static (TypeRef TypeRef, TypeRegistry Registry) ResolveTypeAndRegistry(string propertyDecl)
        => ResolveTypeAndRegistry(propertyDecl, extraSource: null, classDecl: null);

    private static (TypeRef TypeRef, TypeRegistry Registry) ResolveTypeAndRegistry(
        string propertyDecl,
        string? extraSource = null,
        string? classDecl = null,
        string? propertyTypeFullName = null)
    {
        var registry = new TypeRegistry();
        var typeRef = ResolveCore(propertyDecl, extraSource, classDecl, registry);
        return (typeRef, registry);
    }

    private static TypeRef ResolveCore(string propertyDecl, string? extraSource, string? classDecl, TypeRegistry registry)
    {
        var classText = classDecl is null
            ? $"namespace Test; public sealed record TestType {{ public required {propertyDecl} {{ get; init; }} }}"
            : $"namespace Test; {classDecl};";

        var sources = extraSource is null
            ? new[] { classText }
            : new[] { classText, extraSource };

        var compilation = CompilationFixture.Build(sources);

        var diagnostics = compilation.GetDiagnostics();
        var errors = diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Test source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        var hostType = (INamedTypeSymbol)compilation.GetSymbolsWithName(
            n => n is "TestType" or "Holder",
            SymbolFilter.Type).Single();

        var prop = hostType.GetMembers().OfType<IPropertySymbol>()
            .First(p => p.Name == "Value");

        return TypeRefBuilder.Build(prop.Type, registry);
    }
}
