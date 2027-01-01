using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>#467: which generic definitions hold ever larger constructions of themselves, so that a walk through them has no end.</summary>
public sealed class EndlessGenericsTests
{
    private static readonly Compilation Types = CompilationFixture.Build("""
        using System.Collections.Generic;
        namespace Test;

        public class Direct<T> { public Direct<List<T>>? Next { get; set; } }
        public class Array<T> { public Array<T[,]>? Next { get; set; } }
        public class Nullable<T> where T : struct { public List<Nullable<(T, int)>?>? Next { get; set; } }
        public class First<T> { public Second<T>? Next { get; set; } }
        public class Second<T> { public First<List<T>>? Next { get; set; } }
        public class Swap<A, B> { public Swap<B, List<A>>? Next { get; set; } }
        public class Base<T> { public Derived<List<T>>? Next { get; set; } }
        public class Derived<T> : Base<T>;
        public class Outer<T> { public class Inner { public Outer<T[]>.Inner? Next { get; set; } } }
        public class Elements<T> : List<Elements<List<T>>>;

        public class Same<T> { public Same<T>? Next { get; set; } public List<Same<T>>? All { get; set; } }
        public class Closed<T> { public T? Value { get; set; } public Closed<List<int>>? Next { get; set; } }
        public class Permuted<A, B, C> { public Permuted<B, C, A>? Next { get; set; } }
        public class Wrapper<T> { public T? Value { get; set; } public List<Dictionary<string, T[]>>? More { get; set; } }
        public class Leads<T> { public Direct<T>? Next { get; set; } }
        public class Fixed<T> { public static Fixed<List<T>>? Empty { get; } public Fixed<List<T>>? Method() => null; }
        public class Hidden<T> { private Hidden<List<T>>? Next { get; set; } internal Hidden<List<T>>? Inside { get; set; } public Hidden<T[]> this[int at] => new(); }
        public class OtherOne<A, B> { public OtherOne<A, List<A>>? Next { get; set; } }

        public class Listed<T> : List<T> { public Listed<List<T>>? NotAnElement { get; set; } }
        """);

    private static INamedTypeSymbol Definition(string name) => Types.GetTypeByMetadataName("Test." + name) ?? throw new ArgumentException(name);

    [Theory]
    [InlineData("Direct`1")]
    [InlineData("Array`1")]
    [InlineData("Nullable`1")]
    [InlineData("First`1")]
    [InlineData("Second`1")]
    [InlineData("Swap`2")]
    [InlineData("Base`1")]
    [InlineData("Derived`1")]
    [InlineData("Outer`1+Inner")]
    [InlineData("Elements`1")]
    public void A_Definition_That_Holds_Larger_Constructions_Of_Itself(string name)
        => Assert.True(EndlessGenerics.HoldsLargerOnes(Definition(name), throughMembers: true));

    /// <summary><c>OtherOne&lt;A, B&gt;</c> has a larger second argument once, and the same one from then on.</summary>
    [Theory]
    [InlineData("Same`1")]
    [InlineData("Closed`1")]
    [InlineData("Permuted`3")]
    [InlineData("Wrapper`1")]
    [InlineData("Leads`1")]
    [InlineData("Fixed`1")]
    [InlineData("Hidden`1")]
    [InlineData("OtherOne`2")]
    public void A_Definition_That_Does_Not(string name)
        => Assert.False(EndlessGenerics.HoldsLargerOnes(Definition(name), throughMembers: true));

    [Theory]
    [InlineData("Listed`1", false)]
    [InlineData("Direct`1", false)]
    [InlineData("Elements`1", true)]
    public void Without_Members_Only_What_A_Type_Derives_From_Counts(string name, bool expected)
        => Assert.Equal(expected, EndlessGenerics.HoldsLargerOnes(Definition(name), throughMembers: false));

    /// <summary>A walk goes through the collections and wrappers of the framework all the time, so none of them may look endless.</summary>
    [Fact]
    public void No_Type_Of_The_Framework_Does()
    {
        var generic = new List<INamedTypeSymbol>();
        void Collect(INamespaceOrTypeSymbol container)
        {
            foreach (var member in container.GetMembers())
            {
                if (member is INamedTypeSymbol { IsGenericType: true, DeclaredAccessibility: Accessibility.Public } type)
                    generic.Add(type);
                if (member is INamespaceSymbol or INamedTypeSymbol { DeclaredAccessibility: Accessibility.Public })
                    Collect((INamespaceOrTypeSymbol)member);
            }
        }
        foreach (var assembly in Types.SourceModule.ReferencedAssemblySymbols)
            Collect(assembly.GlobalNamespace);

        Assert.True(generic.Count > 300, $"{generic.Count} generic types");
        Assert.Empty(generic.Where(t => EndlessGenerics.HoldsLargerOnes(t, throughMembers: true)).Select(t => t.ToDisplayString()));
    }
}
