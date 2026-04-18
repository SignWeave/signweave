using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Tests.Fixtures;
using AttributeReader = SignWeave.Roslyn.Analysis.AttributeReader;

namespace SignWeave.Roslyn.Tests.Analysis;

public sealed class AttributeReaderTests
{
    [Fact]
    public void Returns_Null_For_Symbol_Without_SignWeave_Attributes()
    {
        var symbol = LoadType("""
            namespace Test;
            public sealed record Foo(int X);
            """);

        Assert.Null(AttributeReader.Read(symbol));
    }

    [Fact]
    public void Reads_Bare_ClientInclude()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientInclude]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        Assert.True(info!.HasInclude);
        Assert.Empty(info.IncludeTargets);
        Assert.False(info.HasExclude);
    }

    [Fact]
    public void Reads_ClientInclude_With_Targets()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientInclude(Targets = new[] { "typescript", "dotnet" })]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        Assert.True(info!.HasInclude);
        Assert.Equal(new[] { "typescript", "dotnet" }, info.IncludeTargets);
    }

    [Fact]
    public void Reads_Bare_ClientExclude()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientExclude]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        Assert.True(info!.HasExclude);
        Assert.Empty(info.ExcludeTargets);
    }

    [Fact]
    public void Reads_ClientRename_With_Name_And_Targets()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientRename("Renamed", Targets = new[] { "typescript" })]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        var rename = Assert.Single(info!.Renames);
        Assert.Equal("Renamed", rename.NewName);
        Assert.Equal(new[] { "typescript" }, rename.Targets);
    }

    [Fact]
    public void Reads_Multiple_Renames_On_Same_Symbol()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientRename("TsName", Targets = new[] { "typescript" })]
            [ClientRename("NetName", Targets = new[] { "dotnet" })]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        Assert.Equal(2, info!.Renames.Count);
        Assert.Contains(info.Renames, r => r.NewName == "TsName" && r.Targets.Contains("typescript"));
        Assert.Contains(info.Renames, r => r.NewName == "NetName" && r.Targets.Contains("dotnet"));
    }

    [Fact]
    public void Reads_Mixed_Include_And_Rename_On_Same_Symbol()
    {
        var symbol = LoadType("""
            using SignWeave;
            namespace Test;
            [ClientInclude(Targets = new[] { "typescript" })]
            [ClientRename("FooBar")]
            public sealed record Foo(int X);
            """);

        var info = AttributeReader.Read(symbol);
        Assert.NotNull(info);
        Assert.True(info!.HasInclude);
        Assert.Equal(new[] { "typescript" }, info.IncludeTargets);
        Assert.Single(info.Renames);
        Assert.Equal("FooBar", info.Renames[0].NewName);
    }

    private static INamedTypeSymbol LoadType(string source)
    {
        var compilation = CompilationFixture.Build(source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            "Test source had compilation errors:\n" + string.Join("\n", errors.Select(e => e.ToString())));

        return (INamedTypeSymbol)compilation.GetSymbolsWithName(n => n == "Foo", SymbolFilter.Type).Single();
    }
}
