using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #293, ADR 0042: a type with <c>[JsonDerivedType]</c> and no <c>[JsonPolymorphic]</c> is a
/// union; a variant's discriminator is a string, an integer, or none. A resolver with modifiers
/// in the JSON options is reported (SW1004): it can make any type polymorphic at run time.
/// </summary>
public sealed class DerivedTypeExtractionTests
{
    private static ExtractionResult Extract(string target, string options = "")
    {
        var compilation = CompilationFixture.Build($$"""
            using System.Text.Json.Serialization;
            using System.Text.Json.Serialization.Metadata;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;

            namespace Test;

            [JsonDerivedType(typeof(Cat), "cat")]
            [JsonDerivedType(typeof(Dog), 2)]
            [JsonDerivedType(typeof(Car))]
            public abstract class Animal { public string Name { get; set; } = ""; }
            public sealed class Cat : Animal { public int Lives { get; set; } }
            public sealed class Dog : Animal { public bool Good { get; set; } }
            public sealed class Car : Animal { public int Wheels { get; set; } }

            public static class Startup
            {
                public static void Configure(IServiceCollection services) => services.AddControllers().AddJsonOptions(o => { {{options}} });
            }

            [ApiController, Route("animals")]
            public sealed class AnimalsController : ControllerBase
            {
                [HttpGet] public ActionResult<Animal> Get() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });
    }

    [Fact]
    public void The_Union_Has_A_Variant_For_Each_Derived_Type_With_The_Kind_Of_Its_Discriminator()
    {
        var union = Extract("typescript").Model.Types.OfType<UnionType>().Single();

        Assert.Equal("$type", union.Discriminator.PropertyName);
        Assert.Equal(
            ["Cat String cat", "Dog Integer 2", "Car None "],
            union.Variants.Select(v => $"{v.Target.Value.Split('.')[^1]} {v.DiscriminatorKind} {v.Discriminator}"));
        // Only a variant with a discriminator is in the mapping.
        Assert.Equal(["cat", "2"], union.Discriminator.Mapping.Keys);
    }

    [Theory]
    [InlineData("typescript", 0)]
    [InlineData("dotnet", 1)]
    public void A_Variant_Without_A_Discriminator_Is_Reported_For_The_Dotnet_Target_Only(string target, int count)
    {
        var warnings = Extract(target).Diagnostics.Where(d => d.Code == "SW4007").ToList();

        Assert.Equal(count, warnings.Count);
        Assert.All(warnings, w => Assert.Equal("Test.Animal", w.Subject));
        Assert.All(warnings, w => Assert.Contains("'Car'", w.Message, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { info => { } } };", true)]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver().WithAddedModifier(info => { });", true)]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, new DefaultJsonTypeInfoResolver().WithAddedModifier(info => { }));", true)]
    [InlineData("o.JsonSerializerOptions.TypeInfoResolver = new DefaultJsonTypeInfoResolver();", false)]
    public void A_Resolver_With_Modifiers_Is_Reported(string options, bool reported)
    {
        var warnings = Extract("typescript", options).Diagnostics.Where(d => d.Code == "SW1004").ToList();

        Assert.Equal(reported ? 1 : 0, warnings.Count);
        Assert.All(warnings, w => Assert.Contains("modifiers", w.Message, StringComparison.Ordinal));
    }

    private const string GenericAndAbstractSource = """
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;

        namespace Test;

        [JsonDerivedType(typeof(Wrap<int>), "wi")]
        [JsonDerivedType(typeof(Wrap<string>), "ws")]
        public class Thing { public int Id { get; set; } }
        public sealed class Wrap<T> : Thing { public T? Inner { get; set; } }

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Plain), "p")]
        [JsonDerivedType(typeof(Pair<int>), "pi")]
        public class Shape { public int Id { get; set; } }
        public sealed class Plain : Shape { }
        public sealed class Pair<T> : Shape { public T? Second { get; set; } }

        [JsonDerivedType(typeof(Abs), "abs")]
        [JsonDerivedType(typeof(AbsLeaf), "leaf")]
        public abstract class Abs { public int Id { get; set; } }
        public sealed class AbsLeaf : Abs { public int V { get; set; } }

        [JsonDerivedType(typeof(Lone), "lone")]
        public abstract class Lone { public int Id { get; set; } }

        [ApiController, Route("things")]
        public sealed class ThingsController : ControllerBase
        {
            [HttpGet] public ActionResult<Thing> Get() => default!;
            [HttpGet("shape")] public ActionResult<Shape> GetShape() => default!;
            [HttpGet("abs")] public ActionResult<Abs> GetAbs() => default!;
            [HttpGet("lone")] public ActionResult<Lone> GetLone() => default!;
        }
        """;

    private static ExtractionResult ExtractGenericAndAbstract(string target)
        => SymbolExtractor.ExtractFromCompilation(CompilationFixture.Build(GenericAndAbstractSource), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        });

    [Theory]
    [InlineData("typescript")]
    [InlineData("dotnet")]
    public void A_Type_That_Lists_A_Generic_Derived_Type_Is_A_Plain_Record_And_Is_Reported(string target)
    {
        var result = ExtractGenericAndAbstract(target);

        // With [JsonPolymorphic] or without it: no union, and no record of the generic derived type.
        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value is "Test.Thing:union" or "Test.Shape:union");
        Assert.DoesNotContain(result.Model.Types, t => t.Name is "Wrap" or "Pair");
        Assert.Equal(
            [
                "Test.Shape [JsonDerivedType] lists the generic type 'Pair<int>'.",
                "Test.Thing [JsonDerivedType] lists the generic types 'Wrap<int>', 'Wrap<string>'.",
            ],
            result.Diagnostics.Where(d => d.Code == "SW4008").Select(d => $"{d.Subject} {d.Message[..d.Message.IndexOf(". ", StringComparison.Ordinal)]}.").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void An_Abstract_Base_That_Lists_Itself_Is_No_Variant_Of_Its_Union()
    {
        var types = ExtractGenericAndAbstract("typescript").Model.Types;

        var union = Assert.Single(types.OfType<UnionType>(), u => u.Id.Value == "Test.Abs:union");
        Assert.Equal(["Test.AbsLeaf"], union.Variants.Select(v => v.Target.Value));
        Assert.Equal(["leaf"], union.Discriminator.Mapping.Keys);
        // Without another derived type, the base is a plain record.
        Assert.DoesNotContain(types, t => t.Id.Value == "Test.Lone:union");
        Assert.Contains(types, t => t is RecordType && t.Id.Value == "Test.Lone");
    }
}
