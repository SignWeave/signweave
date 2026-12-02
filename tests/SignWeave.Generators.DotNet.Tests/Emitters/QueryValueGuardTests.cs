using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #290: no type reaches a query or a form as its <c>ToString()</c>. Every kind of type reference
/// the IR has (<see cref="TypeRefSamples"/>) is put into a query parameter, a member of a query
/// object and a form field: what <see cref="FlatValues"/> lists is written, anything else makes
/// the generator throw. The extractor leaves such a value out with a warning, so the throw
/// guards against a new kind of type, or a new position, that nobody gave a rule.
/// </summary>
public sealed class QueryValueGuardTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public enum Color { Red, Green }
        public class Item { public int X { get; set; } }
        public class Filter { public string? Text { get; set; } }

        [ApiController, Route("api/guard")]
        public class GuardController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] string? q, [FromQuery] Filter filter, [FromQuery] Color color, [FromQuery] Item item) => [];
            [HttpPost] public string[] Send([FromForm] string? field) => [];
        }
        """;

    private static readonly Lazy<Model> Base = new(() => SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Backend), new ExtractionOptions
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Backend",
        Target = "dotnet",
        Config = TestConfig.WithoutValidationArm(),
    }).Model);

    private static IReadOnlyList<(TypeRef Type, FlatValueKind Kind)> Samples(Model model)
        => TypeRefSamples.All(
            model.Types.OfType<EnumType>().Single(t => t.Id.Value.EndsWith("Color", StringComparison.Ordinal)).Id,
            model.Types.OfType<RecordType>().Single(t => t.Id.Value.EndsWith("Item", StringComparison.Ordinal)).Id);

    [Fact]
    public void The_Table_Says_What_A_Query_Carries_Of_Every_Kind_Of_Type()
    {
        var model = Base.Value;
        var objects = model.Types.Where(FlatValues.IsObject).Select(t => t.Id).ToHashSet();
        Assert.All(Samples(model), sample => Assert.Equal(sample.Kind, FlatValues.KindOf(sample.Type, objects.Contains)));
    }

    [Fact]
    public void A_Type_The_Table_Does_Not_List_Makes_The_Generator_Throw_Instead_Of_Writing_Its_Text()
    {
        var model = Base.Value;
        foreach (var (type, kind) in Samples(model))
        {
            foreach (var changed in Positions(model, type))
            {
                var generate = () => DotNetGenerator.Generate(changed, new GeneratorOptions
                {
                    IrVersion = "0.1.0",
                    GeneratorVersion = "0.1.0-test",
                    RootNamespace = "Backend.Client",
                    EmitBanner = false,
                });
                if (kind == FlatValueKind.None)
                    Assert.Contains("has no text for a value", Assert.Throws<InvalidOperationException>(generate).Message);
                else
                    Assert.NotEmpty(generate());
            }
        }
    }

    /// <summary>The model with <paramref name="type"/> in each position a builder writes: a query parameter, a member of a query object, a form field.</summary>
    private static IEnumerable<Model> Positions(Model model, TypeRef type)
    {
        Model Change(Func<RestOperation, RestOperation> change)
            => model with { Rest = [.. model.Rest.Select(r => r with { Operations = [.. r.Operations.Select(change)] })] };

        yield return Change(op => op with { Parameters = [.. op.Parameters.Select(p => p.Name == "q" ? p with { Type = type } : p)] });
        yield return Change(op => op with
        {
            Parameters = [.. op.Parameters.Select(p => p.QueryMembers is [{ Field: "Text" } member] ? p with { QueryMembers = [member with { Type = type }] } : p)],
        });
        // A file is what a form carries as it is; every other kind is a value of a field.
        if (type is not BinaryRef)
            yield return Change(op => op.Form is { } form ? op with { Form = form with { Fields = [.. form.Fields.Select(f => f with { Type = type })] } } : op);
    }
}
