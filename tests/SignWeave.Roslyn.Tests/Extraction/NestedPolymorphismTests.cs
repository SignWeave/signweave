using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #67: what the model says of a polymorphic hierarchy whose variant is polymorphic itself, and
/// which hub methods SignalR writes otherwise than their declared union (ADR 0010, addendum).
/// </summary>
public sealed class NestedPolymorphismTests
{
    private const string Source = """
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;

        namespace Test;

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
        [JsonDerivedType(typeof(Mid), "mid")]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public abstract record Base(int A);

        [JsonPolymorphic(TypeDiscriminatorPropertyName = "sub", UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
        [JsonDerivedType(typeof(Leaf), "leaf")]
        public record Mid(int A, int M) : Base(A);

        public sealed record Leaf(int A, int M, int L) : Mid(A, M);

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Circle), "circle")]
        public abstract record Figure(int A);

        public sealed record Circle(int A, int R) : Figure(A);

        [JsonPolymorphic]
        [JsonDerivedType(typeof(Dog), "dog")]
        public interface IAnimal { }

        public sealed record Dog(string Name) : IAnimal;

        public sealed record Zoo(IAnimal Animal);

        public interface IShapesClient
        {
            Task Pushed(Base value);
            Task Drawn(Figure figure);
            Task Narrowed(Mid value);
        }

        public class ShapesHub : Hub<IShapesClient>
        {
            public Base Top() => default!;
            public Figure Draw() => default!;
            public Leaf Plain() => default!;
            public string Read(Base value) => "";
        }

        [ApiController, Route("zoo")]
        public class ZooController : ControllerBase
        {
            [HttpGet] public ActionResult<Zoo> Get() => default!;
        }
        """;

    private static ExtractionResult Extract(string target)
    {
        var compilation = CompilationFixture.Build(Source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
    }

    [Fact]
    public void Each_Level_Is_A_Union_And_A_Record_With_Its_Own_Abstractness_And_Base()
    {
        var types = Extract("typescript").Model.Types;

        var mid = Assert.IsType<RecordType>(types.Single(t => t.Id.Value == "Test.Mid"));
        Assert.False(mid.IsAbstract);
        Assert.Equal("Test.Base", mid.BaseType?.Value);
        Assert.True(Assert.IsType<RecordType>(types.Single(t => t.Id.Value == "Test.Base")).IsAbstract);
        Assert.Equal("Test.Mid", Assert.IsType<RecordType>(types.Single(t => t.Id.Value == "Test.Leaf")).BaseType?.Value);

        var midUnion = Assert.IsType<UnionType>(types.Single(t => t.Id.Value == "Test.Mid:union"));
        Assert.Equal(("sub", UnknownDerivedTypeHandling.FallBackToBaseType), (midUnion.Discriminator.PropertyName, midUnion.Discriminator.UnknownDerivedTypes));
        Assert.Equal(["mid", "leaf"], Assert.IsType<UnionType>(types.Single(t => t.Id.Value == "Test.Base:union")).Variants.Select(v => v.Discriminator));
    }

    [Theory]
    [InlineData("typescript", new[] { "Draw", "Plain", "Read" }, new[] { "Drawn", "Narrowed" })]
    // The .NET client writes an argument with its declared type, through a generated wrapper.
    [InlineData("dotnet", new[] { "Draw", "Plain", "Read" }, new[] { "Drawn", "Narrowed" })]
    public void What_SignalR_Writes_With_Another_Discriminator_Is_Left_Out(string target, string[] methods, string[] events)
    {
        var result = Extract(target);

        var hub = result.Model.Hubs.Single();
        Assert.Equal(methods, hub.ServerMethods.Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal(events, hub.ReceiverMethods.Select(m => m.Name).Order(StringComparer.Ordinal));
        var reported = result.Diagnostics.Where(d => d.Code == "SW3020").Select(d => d.Subject).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["ShapesHub.Pushed", "ShapesHub.Top"], reported);
        Assert.Contains("'Test.Mid'", result.Diagnostics.First(d => d.Code == "SW3020").Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Interface_As_The_Base_Is_No_Type_Of_The_Clients()
    {
        var result = Extract("typescript");

        var zoo = Assert.IsType<RecordType>(result.Model.Types.Single(t => t.Name == "Zoo"));
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), zoo.Fields.Single().Type);
        Assert.Contains(result.Diagnostics, d => d.Code == "SW4002" && d.Subject.Contains("Zoo", StringComparison.Ordinal));
    }
}
