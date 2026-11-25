using Microsoft.CodeAnalysis;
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
    public void Skips_Variants_With_Integer_Discriminators()
    {
        // Integer-discriminator variants are not modelled in v1; mixing them
        // with string ones means we only collect the string ones.
        var symbol = LoadType("""
            using System.Text.Json.Serialization;

            [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
            [JsonDerivedType(typeof(StringVariant), "s")]
            [JsonDerivedType(typeof(IntVariant), 42)]
            public abstract record Mixed;

            public sealed record StringVariant : Mixed;
            public sealed record IntVariant : Mixed;
            """);

        var result = PolymorphismAnalyzer.Analyze(symbol);

        Assert.NotNull(result);
        Assert.Single(result!.Variants);
        Assert.Equal("StringVariant", result.Variants[0].VariantType.Name);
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
