using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #269, ADR 0038 (addendum): which types of a body are closed, so that a member they lack tells
/// another form apart. The server writes the run-time type of a body, so a type is closed only
/// where no instance of another type can stand for it: sealed, a struct, or a class or record no
/// type of the source the generator reads derives from.
/// </summary>
public sealed class DerivedTypesTests
{
    private const string Source = """
        namespace Test;
        public record Plain(string A);
        public class PlainClass { public string A { get; set; } = ""; }
        public sealed record Sealed(string A);
        public struct Value { public int A { get; set; } }
        public record Base(string A);
        public sealed record Sub(string A, string B) : Base(A);
        public record Grand(string A);
        public record Middle(string A) : Grand(A);
        public sealed record Leaf(string A) : Middle(A);
        public record Root(string A);
        public record Wrapped<T>(string A, T Extra) : Root(A);
        public class Generic<T> { public T? Item { get; set; } }
        public class Closing : Generic<int> { }
        public abstract record Abstract(string A);
        public interface IThing { string A { get; } }
        """;

    private static readonly Lazy<(Compilation Compilation, DerivedTypes Types)> Built = new(() =>
    {
        var compilation = CompilationFixture.Build(Source);
        return (compilation, DerivedTypes.Of(compilation, owned: null));
    });

    private static string? WhyOpen(string name)
        => Built.Value.Types.WhyOpen(Built.Value.Compilation.GetTypeByMetadataName("Test." + name)!);

    [Theory]
    [InlineData("Plain")]
    [InlineData("PlainClass")]
    [InlineData("Sealed")]
    [InlineData("Value")]
    [InlineData("Sub")]
    [InlineData("Leaf")]
    [InlineData("Closing")]
    public void A_Type_No_Type_Of_The_Source_Derives_From_Is_Closed(string name)
        => Assert.Null(WhyOpen(name));

    [Theory]
    [InlineData("Base", "Base has the derived type Sub, which may carry any member")]
    // Directly and through another: the first by name.
    [InlineData("Grand", "Grand has the derived type Leaf, which may carry any member")]
    [InlineData("Middle", "Middle has the derived type Leaf, which may carry any member")]
    // A generic record derives from a record; a class derives from a generic instantiation.
    [InlineData("Root", "Root has the derived type Wrapped<T>, which may carry any member")]
    [InlineData("Generic`1", "Generic<T> has the derived type Closing, which may carry any member")]
    [InlineData("Abstract", "Abstract is abstract: what arrives is an instance of another type, which may carry any member")]
    [InlineData("IThing", "IThing is an interface: what arrives is an instance of another type, which may carry any member")]
    public void A_Type_That_Something_Else_May_Stand_For_Is_Open(string name, string reason)
        => Assert.Equal(reason, WhyOpen(name));

    [Fact]
    public void Object_Is_Open()
        => Assert.NotNull(Built.Value.Types.WhyOpen(Built.Value.Compilation.GetSpecialType(SpecialType.System_Object)));

    [Fact]
    public void A_Type_Declared_In_A_Compiled_Assembly_Is_Open_Unless_Sealed()
    {
        var (_, entry) = CompilationFixture.BuildWithReference(
            "namespace Remote; public record Shipped(string A); public sealed record Fixed(string A);",
            "namespace Test; public record Local(string A);");
        var types = DerivedTypes.Of(entry, owned: null);

        Assert.Equal(
            "Shipped is declared in a compiled assembly, whose derived types are not known, so it may carry any member",
            types.WhyOpen(entry.GetTypeByMetadataName("Remote.Shipped")!));
        Assert.Null(types.WhyOpen(entry.GetTypeByMetadataName("Remote.Fixed")!));
        Assert.Null(types.WhyOpen(entry.GetTypeByMetadataName("Test.Local")!));
    }

    [Fact]
    public void A_Referenced_Project_Is_Source_And_Its_Types_Can_Have_Derived_Types_In_The_Backend()
    {
        var entry = CompilationFixture.BuildWithProjectReference(
            "namespace Library; public record Shared(string A); public record Unused(string A);",
            "namespace Test; public sealed record Local(string A, string B) : Library.Shared(A);");
        var owned = new HashSet<IAssemblySymbol>(SymbolEqualityComparer.Default) { entry.Assembly };
        foreach (var reference in entry.References.OfType<CompilationReference>())
            owned.Add((IAssemblySymbol)entry.GetAssemblyOrModuleSymbol(reference)!);
        var types = DerivedTypes.Of(entry, owned);

        Assert.Equal("Shared has the derived type Local, which may carry any member", types.WhyOpen(entry.GetTypeByMetadataName("Library.Shared")!));
        Assert.Null(types.WhyOpen(entry.GetTypeByMetadataName("Library.Unused")!));
    }
}
