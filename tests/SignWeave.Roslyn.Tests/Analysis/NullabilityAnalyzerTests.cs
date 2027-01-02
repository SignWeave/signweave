using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Analysis;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Analysis;

public sealed class NullabilityAnalyzerTests
{
    // ── IsNullable: properties ──

    [Fact]
    public void IsNullable_True_For_Annotated_Reference_Type()
    {
        var prop = LoadProperty("public class Foo { public string? Bar { get; set; } }");
        Assert.True(NullabilityAnalyzer.IsNullable(prop));
    }

    [Fact]
    public void IsNullable_False_For_NonNullable_Reference_Type()
    {
        var prop = LoadProperty("public class Foo { public string Bar { get; set; } = string.Empty; }");
        Assert.False(NullabilityAnalyzer.IsNullable(prop));
    }

    [Fact]
    public void IsNullable_True_For_Nullable_Value_Type()
    {
        var prop = LoadProperty("public class Foo { public int? Bar { get; set; } }");
        Assert.True(NullabilityAnalyzer.IsNullable(prop));
    }

    [Fact]
    public void IsNullable_False_For_NonNullable_Value_Type()
    {
        var prop = LoadProperty("public class Foo { public int Bar { get; set; } }");
        Assert.False(NullabilityAnalyzer.IsNullable(prop));
    }

    /// <summary>#477: a <c>T?</c> without <c>where T : struct</c> is <c>T</c> itself for a value type.</summary>
    [Theory]
    [InlineData("class Box<T> { public T? Value { get; set; } }", "Box<int>", false)]
    [InlineData("class Box<T> { public T? Value { get; set; } }", "Box<System.DateOnly>", false)]
    [InlineData("class Box<T> { public T? Value { get; set; } }", "Box<int?>", true)]
    [InlineData("class Box<T> { public T? Value { get; set; } }", "Box<string>", true)]
    [InlineData("class Box<T> where T : notnull { public T? Value { get; set; } }", "Box<int>", false)]
    [InlineData("class Box<T> where T : struct { public T? Value { get; set; } }", "Box<int>", true)]
    [InlineData("class Box<T> where T : class { public T? Value { get; set; } }", "Box<string>", true)]
    [InlineData("class Box<T> { public T Value { get; set; } = default!; }", "Box<string>", false)]
    [InlineData("class Box<T> { public T Value { get; set; } = default!; }", "Box<string?>", true)]
    public void A_Member_Of_A_Type_Parameter_Is_Nullable_As_What_Stands_For_It(string box, string type, bool nullable)
    {
        var use = LoadProperty($"public {box} public class Foo {{ public {type} Bar {{ get; set; }} = new(); }}");
        var value = ((INamedTypeSymbol)use.Type).GetMembers("Value").OfType<IPropertySymbol>().Single();

        Assert.Equal(nullable, NullabilityAnalyzer.IsNullable(value));
    }

    [Theory]
    [InlineData("class Box<T> { public T? Value { get; set; } }", true)]
    [InlineData("class Box<T> where T : struct { public T? Value { get; set; } }", true)]
    [InlineData("class Box<T> where T : struct { public T Value { get; set; } }", false)]
    [InlineData("class Box<T> { public T Value { get; set; } = default!; }", false)]
    public void The_Declaration_Of_Such_A_Member_Is_Nullable_Where_It_Says_So(string box, bool nullable)
    {
        var use = LoadProperty($"public {box} public class Foo {{ public Box<int> Bar {{ get; set; }} = new(); }}");
        var value = ((INamedTypeSymbol)use.Type).OriginalDefinition.GetMembers("Value").OfType<IPropertySymbol>().Single();

        Assert.Equal(nullable, NullabilityAnalyzer.IsNullable(value));
    }

    // ── IsRequired: properties ──

    [Fact]
    public void IsRequired_True_For_Required_Modifier()
    {
        var (prop, type) = LoadPropertyAndType("public class Foo { public required string? Bar { get; set; } }");
        Assert.True(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_True_For_Required_Attribute_Even_When_Nullable_Annotated()
    {
        var (prop, type) = LoadPropertyAndType("""
            using System.ComponentModel.DataAnnotations;
            public class Foo { [Required] public string? Bar { get; set; } }
            """);
        Assert.True(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_True_For_Positional_Record_Parameter()
    {
        var (prop, type) = LoadPropertyAndType("public sealed record Foo(string Bar);");
        Assert.True(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_False_For_Positional_Record_Parameter_With_Default_Value()
    {
        // Contract-additive convention: members appended with a default stay
        // optional for consumers — the constructor fills the default when omitted.
        var (prop, type) = LoadPropertyAndType("public sealed record Foo(string? Bar = null);");
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_False_For_NonNullable_Positional_Record_Parameter_With_Default_Value()
    {
        var (prop, type) = LoadPropertyAndType("public sealed record Foo(int Bar = 42);");
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_False_When_Property_Has_Initializer()
    {
        var (prop, type) = LoadPropertyAndType("public class Foo { public string Bar { get; init; } = string.Empty; }");
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_True_By_Default_For_NonNullable_Reference_Type_Without_Initializer()
    {
        // No required modifier, no [Required] attribute, no record parameter, no initializer,
        // type is non-nullable string under NRT-on. Default rule says required.
        var (prop, type) = LoadPropertyAndType("public class Foo { public string Bar { get; set; } = string.Empty; }");
        // Has initializer => not required. Re-test the same surface but without an initializer:
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));

        var (prop2, type2) = LoadPropertyAndType("public class Foo { public string Bar { get; set; } }");
        Assert.True(NullabilityAnalyzer.IsRequired(prop2, type2));
    }

    [Fact]
    public void IsRequired_False_By_Default_For_Nullable_Reference_Type()
    {
        var (prop, type) = LoadPropertyAndType("public class Foo { public string? Bar { get; set; } }");
        // Nullable + no required modifier + no [Required] + no initializer + not record param.
        // Falls through to default rule: required iff non-nullable. Type IS nullable, so NOT required.
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_True_By_Default_For_NonNullable_Value_Type()
    {
        var (prop, type) = LoadPropertyAndType("public class Foo { public int Bar { get; set; } }");
        Assert.True(NullabilityAnalyzer.IsRequired(prop, type));
    }

    [Fact]
    public void IsRequired_False_By_Default_For_Nullable_Value_Type()
    {
        var (prop, type) = LoadPropertyAndType("public class Foo { public int? Bar { get; set; } }");
        Assert.False(NullabilityAnalyzer.IsRequired(prop, type));
    }

    // ── IsRequired: parameters ──

    [Fact]
    public void Parameter_IsRequired_True_When_No_Default_Value()
    {
        var param = LoadFirstParameter("public class Foo { public void M(int x) { } }");
        Assert.True(NullabilityAnalyzer.IsRequired(param));
    }

    [Fact]
    public void Parameter_IsRequired_False_When_Has_Default_Value()
    {
        var param = LoadFirstParameter("public class Foo { public void M(int x = 42) { } }");
        Assert.False(NullabilityAnalyzer.IsRequired(param));
    }

    [Fact]
    public void Parameter_IsNullable_True_For_Annotated_Reference_Type()
    {
        var param = LoadFirstParameter("public class Foo { public void M(string? s) { } }");
        Assert.True(NullabilityAnalyzer.IsNullable(param));
    }

    [Fact]
    public void Parameter_IsNullable_False_For_NonNullable_Reference_Type()
    {
        var param = LoadFirstParameter("public class Foo { public void M(string s) { } }");
        Assert.False(NullabilityAnalyzer.IsNullable(param));
    }

    // ── helpers ──

    private static IPropertySymbol LoadProperty(string source)
        => LoadPropertyAndType(source).Property;

    private static (IPropertySymbol Property, INamedTypeSymbol ContainingType) LoadPropertyAndType(string source)
    {
        var compilation = CompilationFixture.Build("namespace Test; " + source);
        AssertNoErrors(compilation);

        var typeSymbol = (INamedTypeSymbol)compilation.GetSymbolsWithName(n => n == "Foo", SymbolFilter.Type).Single();
        var prop = typeSymbol.GetMembers().OfType<IPropertySymbol>()
            .First(p => p.Name == "Bar" && !p.IsImplicitlyDeclared || p.Name == "Bar");

        return (prop, typeSymbol);
    }

    private static IParameterSymbol LoadFirstParameter(string source)
    {
        var compilation = CompilationFixture.Build("namespace Test; " + source);
        AssertNoErrors(compilation);

        var typeSymbol = (INamedTypeSymbol)compilation.GetSymbolsWithName(n => n == "Foo", SymbolFilter.Type).Single();
        var method = typeSymbol.GetMembers().OfType<IMethodSymbol>().First(m => m.Name == "M");
        return method.Parameters.First();
    }

    private static void AssertNoErrors(Microsoft.CodeAnalysis.CSharp.CSharpCompilation compilation)
    {
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Test source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));
    }
}
