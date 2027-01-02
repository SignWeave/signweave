using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class TypeGraphWalkerTests
{
    [Fact]
    public void Builds_Record_With_Fields_And_Nullability_Flags()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public sealed record Foo(string Name, string? Description, int Quantity);
            """);

        var foo = Assert.Single(types.OfType<RecordType>(), r => r.Name == "Foo");
        Assert.Equal(3, foo.Fields.Count);
        Assert.False(foo.Fields[0].IsNullable);
        Assert.True(foo.Fields[0].IsRequired);
        Assert.True(foo.Fields[1].IsNullable);
        Assert.True(foo.Fields[1].IsRequired);   // positional record param
        Assert.False(foo.Fields[2].IsNullable);
        Assert.True(foo.Fields[2].IsRequired);
    }

    [Fact]
    public void Defaulted_Trailing_Record_Parameters_Are_Not_Required_And_Capture_Default()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public sealed record MessageSentEvent(string MessageId, string? SenderName = null, int Count = 3);
            """);

        var rec = Assert.Single(types.OfType<RecordType>(), r => r.Name == "MessageSentEvent");
        Assert.Equal(3, rec.Fields.Count);

        // Required positional parameter — unchanged.
        Assert.True(rec.Fields[0].IsRequired);
        Assert.Null(rec.Fields[0].DefaultValue);

        // `string? SenderName = null` — optional; default literal is null.
        Assert.False(rec.Fields[1].IsRequired);
        Assert.True(rec.Fields[1].IsNullable);
        Assert.Null(rec.Fields[1].DefaultValue);

        // `int Count = 3` — optional; default literal captured.
        Assert.False(rec.Fields[2].IsRequired);
        Assert.False(rec.Fields[2].IsNullable);
        Assert.Equal(3, rec.Fields[2].DefaultValue);
    }

    [Fact]
    public void Recurses_Into_Property_Types()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public sealed record Inner(int X);
            public sealed record Outer(Inner Child);
            """);

        Assert.Contains(types, t => t.Name == "Outer");
        Assert.Contains(types, t => t.Name == "Inner");
    }

    [Fact]
    public void Builds_Enum_With_Members_And_Wire_Names()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public enum Status { Placed, Accepted, OutForDelivery }
            public sealed record Order(Status Status);
            """,
            enumNaming: NamingConvention.CamelCase);

        var status = Assert.Single(types.OfType<EnumType>());
        Assert.Equal(3, status.Members.Count);
        Assert.Equal("placed", status.Members[0].WireName);
        Assert.Equal("accepted", status.Members[1].WireName);
        Assert.Equal("outForDelivery", status.Members[2].WireName);
        Assert.IsType<StringEnumWireFormat>(status.WireFormat);
    }

    [Fact]
    public void Polymorphic_Record_Emits_Both_RecordType_And_UnionType()
    {
        var (registry, types) = WalkSource("""
            using System.Text.Json.Serialization;
            namespace Test;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(A), "a")]
            [JsonDerivedType(typeof(B), "b")]
            public abstract record Payment;

            public sealed record A(int X) : Payment;
            public sealed record B(int Y) : Payment;

            public sealed record Holder(Payment P);
            """);

        Assert.Contains(types, t => t is RecordType && t.Name == "Payment");
        Assert.Contains(types, t => t is UnionType && t.Name == "Payment");
        Assert.Contains(types, t => t is RecordType && t.Name == "A");
        Assert.Contains(types, t => t is RecordType && t.Name == "B");

        var union = Assert.Single(types.OfType<UnionType>());
        Assert.Equal("type", union.Discriminator.PropertyName);
        Assert.Equal(2, union.Variants.Count);
    }

    [Fact]
    public void Generic_Record_Emits_TypeParameters()
    {
        var (registry, types) = WalkSource("""
            using System.Collections.Generic;
            namespace Test;

            public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);
            public sealed record Holder(Page<int> P);
            """);

        var page = Assert.Single(types.OfType<RecordType>(), r => r.Name == "Page");
        Assert.Single(page.TypeParameters);
        Assert.Equal("T", page.TypeParameters[0].Name);
    }

    /// <summary>#320: whether the parameter stands for value types only decides what its <c>T?</c> is.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("where T : notnull", false)]
    [InlineData("where T : class", false)]
    [InlineData("where T : struct", true)]
    [InlineData("where T : unmanaged", true)]
    [InlineData("where T : struct, System.Enum", true)]
    public void A_Type_Parameter_Says_Whether_It_Stands_For_Value_Types_Only(string constraint, bool isValueType)
    {
        var (_, types) = WalkSource($$"""
            namespace Test;

            public class Box<T> {{constraint}} { public T Value { get; set; } = default!; }
            public class Holder<T> {{constraint}} { public Box<T>? P { get; set; } }
            """);

        Assert.All(types.OfType<RecordType>(), r => Assert.Equal(isValueType, Assert.Single(r.TypeParameters).IsValueType));
        Assert.Contains(types, t => t.Name == "Box");
    }

    [Fact]
    public void Skips_External_Assembly_Types()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public sealed record Foo(System.Guid Id, System.DateTime When);
            """);

        // Foo is from the source compilation; Guid and DateTime are external (System.Private.CoreLib).
        Assert.Single(types);
        Assert.Equal("Foo", types[0].Name);
    }

    [Fact]
    public void Skips_JsonIgnore_Properties()
    {
        var (registry, types) = WalkSource("""
            using System.Text.Json.Serialization;
            namespace Test;
            public sealed class Foo
            {
                public string Public { get; set; } = "";
                [JsonIgnore]
                public string Hidden { get; set; } = "";
            }
            """);

        var foo = Assert.Single(types.OfType<RecordType>());
        var fieldName = Assert.Single(foo.Fields).Name;
        Assert.Equal("Public", fieldName);
    }

    [Fact]
    public void Handles_Base_Record_Reference()
    {
        var (registry, types) = WalkSource("""
            namespace Test;
            public abstract record Animal(string Name);
            public sealed record Dog(string Name, string Breed) : Animal(Name);
            public sealed record Holder(Animal A);
            """);

        var dog = Assert.Single(types.OfType<RecordType>(), r => r.Name == "Dog");
        Assert.NotNull(dog.BaseType);
        Assert.Contains(types, t => t.Name == "Animal");
    }

    [Fact]
    public void Plain_Class_Inheritance_Records_The_Base_And_Only_Own_Fields()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            public class BaseDto { public int BaseId { get; set; } }
            public class DerivedDto : BaseDto { public bool Extra { get; set; } }
            public sealed record Holder(DerivedDto D);
            """);

        var derived = Assert.Single(types.OfType<RecordType>(), r => r.Name == "DerivedDto");
        Assert.Equal(new TypeId("Test.BaseDto"), derived.BaseType);
        Assert.Equal("Extra", Assert.Single(derived.Fields).Name);
        Assert.Contains(types, t => t.Name == "BaseDto");
    }

    [Fact]
    public void Generic_Base_Class_Is_Flattened_With_Substituted_Type_Arguments()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            using System.Collections.Generic;
            public sealed record Item(int Id);
            public class PageBase<T> { public List<T> Items { get; set; } = new(); public int Total { get; set; } }
            public class ItemPage : PageBase<Item> { public int PageNo { get; set; } }
            public sealed record Holder(ItemPage P);
            """);

        var page = Assert.Single(types.OfType<RecordType>(), r => r.Name == "ItemPage");
        Assert.Null(page.BaseType);
        Assert.Equal(["Items", "Total", "PageNo"], page.Fields.Select(f => f.Name));
        var items = Assert.IsType<ListTypeRef>(page.Fields[0].Type);
        Assert.Equal(new TypeId("Test.Item"), Assert.IsType<NamedTypeRef>(items.Element).Target);
    }

    [Fact]
    public void Excluded_Base_Class_Is_Flattened_Into_The_Derived_Record()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            [SignWeave.ClientExclude]
            public class InternalBase { public int BaseId { get; set; } }
            public class PublicDto : InternalBase { public bool Extra { get; set; } }
            public sealed record Holder(PublicDto D);
            """);

        var dto = Assert.Single(types.OfType<RecordType>(), r => r.Name == "PublicDto");
        Assert.Null(dto.BaseType);
        Assert.Equal(["BaseId", "Extra"], dto.Fields.Select(f => f.Name));
        Assert.DoesNotContain(types, t => t.Name == "InternalBase");
    }

    // #49 — [JsonExtensionData] members are additional properties, not a field.

    [Theory]
    [InlineData("global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.JsonElement>")]
    [InlineData("global::System.Collections.Generic.Dictionary<string, object>")]
    public void JsonExtensionData_Member_Becomes_Additional_Properties(string dictionaryType)
    {
        var (_, types) = WalkSource($$"""
            namespace Test;
            public class Payload
            {
                public int Id { get; set; }
                [System.Text.Json.Serialization.JsonExtensionData]
                public {{dictionaryType}}? Extra { get; set; }
            }
            public sealed record Holder(Payload P);
            """);

        var payload = Assert.Single(types.OfType<RecordType>(), r => r.Name == "Payload");
        Assert.Equal("Id", Assert.Single(payload.Fields).Name);
        Assert.Equal("Extra", payload.AdditionalProperties!.MemberName);
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), payload.AdditionalProperties.ValueType);
        Assert.DoesNotContain(types, t => t.Id.Value.Contains("JsonElement", StringComparison.Ordinal));
    }

    [Fact]
    public void Extension_Data_Of_A_Flattened_Base_Moves_Into_The_Derived_Record()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            public class EnvelopeBase<T>
            {
                public T? Data { get; set; }
                [System.Text.Json.Serialization.JsonExtensionData]
                public global::System.Collections.Generic.Dictionary<string, object>? Meta { get; set; }
            }
            public class IntEnvelope : EnvelopeBase<int> { }
            public sealed record Holder(IntEnvelope E);
            """);

        var envelope = Assert.Single(types.OfType<RecordType>(), r => r.Name == "IntEnvelope");
        Assert.Equal("Data", Assert.Single(envelope.Fields).Name);
        Assert.Equal("Meta", envelope.AdditionalProperties!.MemberName);
    }

    [Fact]
    public void BuildEnum_Produces_IntegerEnumWireFormat_When_StringEnumsEnabled_Is_False()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            public enum Priority { Low, Medium, High }
            public sealed record Item(Priority Level);
            """,
            stringEnumsEnabled: false);
        var e = Assert.Single(types.OfType<EnumType>());
        Assert.IsType<IntegerEnumWireFormat>(e.WireFormat);
    }

    [Fact]
    public void BuildEnum_Produces_StringEnumWireFormat_When_StringEnumsEnabled_Is_True()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            public enum Priority { Low, Medium, High }
            public sealed record Item(Priority Level);
            """,
            enumNaming: NamingConvention.CamelCase,
            stringEnumsEnabled: true);
        var e = Assert.Single(types.OfType<EnumType>());
        Assert.IsType<StringEnumWireFormat>(e.WireFormat);
    }

    [Fact]
    public void Referenced_Assembly_DTO_Is_Emitted_When_OwnedAssemblies_Includes_It()
    {
        var (models, entry) = CompilationFixture.BuildWithReference(
            modelsSource: "namespace Mdl; public sealed record RemoteDto(string Name, int Count);",
            entrySource: """
                using Mdl;
                using Microsoft.AspNetCore.Mvc;
                namespace Ent;
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<RemoteDto> Get() => default!;
                }
                """);

        var owned = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default)
        {
            models.Assembly,
            entry.Assembly,
        };
        var (_, types) = WalkSource(entry, ownedAssemblies: owned);

        Assert.Contains(types, t => t.Name == "RemoteDto");
    }

    [Fact]
    public void Referenced_Assembly_DTO_Not_Emitted_Without_OwnedAssemblies_Set()
    {
        var (models, entry) = CompilationFixture.BuildWithReference(
            modelsSource: "namespace Mdl; public sealed record RemoteDto(string Name, int Count);",
            entrySource: """
                using Mdl;
                using Microsoft.AspNetCore.Mvc;
                namespace Ent;
                [ApiController, Route("items")]
                public sealed class ItemsController : ControllerBase
                {
                    [HttpGet] public ActionResult<RemoteDto> Get() => default!;
                }
                """);

        var (_, types) = WalkSource(entry, ownedAssemblies: null);
        // Without the owned-assembly set, RemoteDto is dropped (it is in models.Assembly, not entry.Assembly).
        Assert.DoesNotContain(types, t => t.Name == "RemoteDto");
    }

    [Fact]
    public void Extracts_Obsolete_On_Record_And_Enum_Types()
    {
        var (_, types) = WalkSource("""
            namespace Test;
            [System.Obsolete("Use FooV2 instead.")]
            public sealed record Foo(string Name);
            [System.Obsolete]
            public enum Legacy { A, B }
            public sealed record Fresh(int X);
            """);

        var foo = Assert.Single(types.OfType<RecordType>(), r => r.Name == "Foo");
        Assert.Equal("Use FooV2 instead.", foo.Obsolete!.Message);
        Assert.False(foo.Obsolete.IsError);

        var legacy = Assert.Single(types.OfType<EnumType>(), e => e.Name == "Legacy");
        Assert.NotNull(legacy.Obsolete);
        Assert.Null(legacy.Obsolete!.Message);

        Assert.Null(Assert.Single(types.OfType<RecordType>(), r => r.Name == "Fresh").Obsolete);
    }

    // ── helpers ──

    private static (TypeRegistry Registry, IReadOnlyList<TypeDefinition> Types) WalkSource(
        string source,
        NamingConvention enumNaming = NamingConvention.AsWritten,
        NamingConvention propertyNaming = NamingConvention.AsWritten,
        bool stringEnumsEnabled = true,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies = null)
    {
        var compilation = CompilationFixture.Build(source);
        return WalkSource(compilation,
            enumNaming: enumNaming,
            propertyNaming: propertyNaming,
            stringEnumsEnabled: stringEnumsEnabled,
            ownedAssemblies: ownedAssemblies);
    }

    private static (TypeRegistry Registry, IReadOnlyList<TypeDefinition> Types) WalkSource(
        Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation,
        NamingConvention enumNaming = NamingConvention.AsWritten,
        NamingConvention propertyNaming = NamingConvention.AsWritten,
        bool stringEnumsEnabled = true,
        IReadOnlySet<IAssemblySymbol>? ownedAssemblies = null)
    {
        var registry = new TypeRegistry();

        // When ownedAssemblies is provided, translate those assembly symbols to this compilation's
        // own perspective. This is necessary in tests that build referenced projects via
        // MetadataReference (binary): `models.Assembly` (source symbol) and
        // `RemoteDto.ContainingAssembly` (metadata symbol inside entry compilation) are not
        // reference-equal even though they represent the same assembly, so direct HashSet.Contains
        // would fail. In production (MSBuildWorkspace) project compilations share the same symbol
        // objects across references, so no translation is needed there.
        IReadOnlySet<IAssemblySymbol>? walkerOwned = null;
        if (ownedAssemblies is { Count: > 0 })
        {
            var ownedIdentities = ownedAssemblies.Select(a => a.Identity).ToHashSet();
            var translated = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default);
            if (ownedIdentities.Contains(compilation.Assembly.Identity))
                translated.Add(compilation.Assembly);
            foreach (var r in compilation.References)
                if (compilation.GetAssemblyOrModuleSymbol(r) is IAssemblySymbol refAsm
                    && ownedIdentities.Contains(refAsm.Identity))
                    translated.Add(refAsm);
            walkerOwned = translated;
        }

        // When walkerOwned is provided, collect types from all owned assemblies via the
        // merged GlobalNamespace (which spans referenced assemblies too). Otherwise fall back
        // to the entry assembly's own namespace — preserving existing single-assembly behavior.
        var rootNs = walkerOwned is { Count: > 0 }
            ? compilation.GlobalNamespace
            : compilation.Assembly.GlobalNamespace;

        Func<INamedTypeSymbol, bool> isOwned = walkerOwned is { Count: > 0 }
            ? t => t.ContainingAssembly is not null && walkerOwned.Contains(t.ContainingAssembly)
            : t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly);

        // Collect all owned named types as the seed (for testing — in production
        // the seed comes from controllers/hubs).
        var seed = rootNs
            .GetMembers().OfType<INamespaceSymbol>()
            .SelectMany(EnumerateNamespace)
            .Concat(rootNs.GetMembers().OfType<INamedTypeSymbol>())
            .Where(isOwned)
            .Where(t => t.TypeKind is TypeKind.Class or TypeKind.Struct or TypeKind.Enum)
            .Where(t => !t.IsAbstract || t.IsRecord);  // include abstract records (polymorphic bases)

        var serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = propertyNaming, DefaultEnumNaming = enumNaming, StringEnumsEnabled = stringEnumsEnabled },
            SignalR = new JsonContext { PropertyNaming = propertyNaming, DefaultEnumNaming = enumNaming, StringEnumsEnabled = stringEnumsEnabled },
        };

        TypeGraphWalker.Walk(seed, registry, serialization, compilation, new FilterContext("typescript", null), walkerOwned);

        return (registry, registry.SnapshotOrdered());
    }

    private static IEnumerable<INamedTypeSymbol> EnumerateNamespace(INamespaceSymbol ns)
    {
        foreach (var member in ns.GetMembers())
        {
            if (member is INamespaceSymbol child)
                foreach (var t in EnumerateNamespace(child))
                    yield return t;
            else if (member is INamedTypeSymbol type)
                yield return type;
        }
    }
}
