using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Analysis;

public sealed class PolymorphismAnalyzerTests
{
    [Fact]
    public void Returns_Null_For_NonPolymorphic_Record()
    {
        var symbol = LoadType("public sealed record Plain(int X);");

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.Null(result);
    }

    [Fact]
    public void Reads_Discriminator_Property_Name_And_Variants_From_Default_Configuration()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic]
            [JsonDerivedType(typeof(A), "a")]
            [JsonDerivedType(typeof(B), "b")]
            public abstract record Base;

            public sealed record A(int X) : Base;
            public sealed record B(int Y) : Base;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.NotNull(result);
        Assert.Equal("$type", result!.DiscriminatorPropertyName);
        Assert.Equal(2, result.Variants.Count);
        Assert.Contains(result.Variants, v => v.Discriminator == "a" && v.VariantType.Name == "A");
        Assert.Contains(result.Variants, v => v.Discriminator == "b" && v.VariantType.Name == "B");
    }

    [Fact]
    public void Reads_Custom_Discriminator_Property_Name()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(Card), "card")]
            [JsonDerivedType(typeof(Cash), "cash")]
            [JsonDerivedType(typeof(Wallet), "wallet")]
            public abstract record Payment;

            public sealed record Card(string Last4) : Payment;
            public sealed record Cash() : Payment;
            public sealed record Wallet(string Provider) : Payment;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.NotNull(result);
        Assert.Equal("type", result!.DiscriminatorPropertyName);
        Assert.Equal(3, result.Variants.Count);
    }

    [Fact]
    public void Returns_Null_When_Polymorphic_Attribute_Is_Present_But_Has_No_Variants()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            public abstract record EmptyBase;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.Null(result);
    }

    [Fact]
    public void Reads_String_Integer_And_Missing_Discriminators()
    {
        // ADR 0042: the serializer writes an integer discriminator as a number, and a variant
        // listed without one with its own fields and no discriminator.
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(StringVariant), "s")]
            [JsonDerivedType(typeof(IntVariant), 42)]
            [JsonDerivedType(typeof(PlainVariant))]
            public abstract record Mixed;

            public sealed record StringVariant : Mixed;
            public sealed record IntVariant : Mixed;
            public sealed record PlainVariant : Mixed;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.NotNull(result);
        Assert.Collection(result!.Variants,
            v => Assert.Equal(("StringVariant", "s", DiscriminatorKind.String), (v.VariantType.Name, v.Discriminator, v.Kind)),
            v => Assert.Equal(("IntVariant", "42", DiscriminatorKind.Integer), (v.VariantType.Name, v.Discriminator, v.Kind)),
            v => Assert.Equal(("PlainVariant", "", DiscriminatorKind.None), (v.VariantType.Name, v.Discriminator, v.Kind)));
    }

    [Fact]
    public void A_Derived_Type_Without_JsonPolymorphic_Makes_The_Type_Polymorphic_With_Dollar_Type()
    {
        // ADR 0042: measured; the serializer writes "$type" without [JsonPolymorphic].
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonDerivedType(typeof(Cat), "cat")]
            public class Base { public string Name { get; set; } = ""; }

            public sealed class Cat : Base { public int Lives { get; set; } }
            """);

        Assert.True(PolymorphismAnalyzer.IsPolymorphic(symbol));
        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.Equal("$type", result!.DiscriminatorPropertyName);
        Assert.Equal(("Cat", "cat"), (Assert.Single(result.Variants).VariantType.Name, result.Variants[0].Discriminator));
    }

    [Fact]
    public void The_Same_Text_As_String_And_As_Integer_Is_Not_A_Duplicate()
    {
        // The serializer tells "1" and 1 apart (measured: a string "1" does not read an int 1).
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonDerivedType(typeof(A), "1")]
            [JsonDerivedType(typeof(B), 1)]
            [JsonDerivedType(typeof(C))]
            [JsonDerivedType(typeof(D))]
            public abstract record Base;

            public sealed record A : Base;
            public sealed record B : Base;
            public sealed record C : Base;
            public sealed record D : Base;
            """);

        Assert.Equal(4, PolymorphismAnalyzer.Analyze(symbol)!.Variants.Count);
    }

    [Fact]
    public void Refuses_An_Integer_Discriminator_Listed_Twice()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonDerivedType(typeof(A), 1)]
            [JsonDerivedType(typeof(B), 1)]
            public abstract record Base;

            public sealed record A : Base;
            public sealed record B : Base;
            """);

        Assert.Contains("discriminator '1' twice", Assert.Throws<ExtractionException>(() => PolymorphismAnalyzer.Analyze(symbol)).Message);
    }

    [Fact]
    public void A_Variant_That_Is_Polymorphic_With_A_Property_Name_Of_Its_Own_Is_A_Variant_Like_Any_Other()
    {
        // #67: the property name belongs to the declared base; each level writes its own
        // (NestedPolymorphismPremiseTests). ADR 0010 refused this.
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(Inner), "inner")]
            public abstract record Conflict;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
            [JsonDerivedType(typeof(Leaf), "leaf")]
            public record Inner : Conflict;

            public sealed record Leaf : Inner;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.Equal("type", result!.DiscriminatorPropertyName);
        Assert.Equal("Inner", Assert.Single(result.Variants).VariantType.Name);
    }

    [Fact]
    public void The_Handling_Of_Unknown_Types_And_Discriminators_Is_Read()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor, IgnoreUnrecognizedTypeDiscriminators = true)]
            [JsonDerivedType(typeof(A), "a")]
            public record Base;

            public sealed record A : Base;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol)!;

        Assert.Equal(SignWeave.Core.IR.UnknownDerivedTypeHandling.FallBackToNearestAncestor, result.UnknownDerivedTypes);
        Assert.True(result.IgnoresUnrecognizedDiscriminators);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[JsonPolymorphic]")]
    public void A_Base_That_Lists_Itself_Is_A_Variant_Of_Its_Own_Union(string polymorphic)
    {
        // #293: the serializer accepts it, and writes the base with its own discriminator.
        var symbol = LoadType($$"""
            using System.Text.Json.Serialization;

            {{polymorphic}}
            [JsonDerivedType(typeof(Base), "base")]
            [JsonDerivedType(typeof(Leaf), "leaf")]
            public record Base;

            public sealed record Leaf : Base;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol)!;

        Assert.Equal(["Base base", "Leaf leaf"], result.Variants.Select(v => $"{v.VariantType.Name} {v.Discriminator}"));
    }

    [Theory]
    // The derived type is no subtype of the base.
    [InlineData("[JsonDerivedType(typeof(Stranger), \"s\")]", "public sealed record Stranger;", "Stranger", "derive")]
    // Two types with one discriminator.
    [InlineData("[JsonDerivedType(typeof(A), \"x\")][JsonDerivedType(typeof(B), \"x\")]", "public sealed record A : Conflict; public sealed record B : Conflict;", "'x'", "twice")]
    // One type listed twice.
    [InlineData("[JsonDerivedType(typeof(A), \"a\")][JsonDerivedType(typeof(A), \"b\")]", "public sealed record A : Conflict;", "Test.A", "twice")]
    public void A_Hierarchy_The_Serializer_Refuses_Is_Refused(string derived, string types, string named, string why)
    {
        var symbol = LoadType($$"""
            using System.Text.Json.Serialization;

            [JsonPolymorphic]
            {{derived}}
            public abstract record Conflict;

            {{types}}
            """);

        var ex = Assert.Throws<ExtractionException>(() => PolymorphismAnalyzer.Analyze(symbol));

        Assert.Contains("Test.Conflict", ex.Message, StringComparison.Ordinal);
        Assert.Contains(named, ex.Message, StringComparison.Ordinal);
        Assert.Contains(why, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Discriminator_Named_Like_A_Property_Is_Refused()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "label")]
            [JsonDerivedType(typeof(A), "a")]
            public abstract record Conflict;

            public sealed record A(string Label) : Conflict;
            """);

        var ex = Assert.Throws<ExtractionException>(() => PolymorphismAnalyzer.Analyze(symbol, p => p.Name.ToLowerInvariant()));

        Assert.Contains("'label'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Test.A.Label", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Allows_Variant_To_Re_Declare_Same_Discriminator_Property_Name()
    {
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(OkVariant), "ok")]
            public abstract record Compat;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            public sealed record OkVariant : Compat;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.NotNull(result);
        Assert.Equal("type", result!.DiscriminatorPropertyName);
        Assert.Single(result.Variants);
    }

    // ── helpers ──

    private static INamedTypeSymbol LoadType(string source)
    {
        var compilation = CompilationFixture.Build("namespace Test; " + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Test source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        // The polymorphic-base type is the first abstract record (or the first record-without-base).
        return (INamedTypeSymbol)compilation.GetSymbolsWithName(
            n => n is "Plain" or "Base" or "Payment" or "EmptyBase" or "Mixed" or "Conflict" or "Compat",
            SymbolFilter.Type).Single();
    }
}
