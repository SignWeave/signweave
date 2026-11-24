using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #199, ADR 0033: the .NET client keeps one record per type. A property the server never reads
/// is left out of a record that is only sent, and one the server never writes out of a record
/// that is only received; a record that is sent and received keeps both.
/// </summary>
public sealed class RequestResponseShapeTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(ShapesBackend.Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Shapes",
            Target = "dotnet",
        });
        return DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Shapes.Client",
            EmitBanner = false,
        });
    }

    private static string Contracts => Files.Value.Single(f => f.RelativePath == "Contracts.cs").Contents;

    [Fact]
    public void A_Record_That_Is_Only_Sent_Has_No_Property_The_Server_Never_Reads()
        => Assert.Contains("public sealed record Paging(int Page = 1, int Size = 20);", Contracts);

    [Fact]
    public void A_Record_That_Is_Only_Sent_Forwards_To_Its_Base_What_The_Base_Has_Left()
    {
        Assert.Contains("public record Command(string Id);", Contracts);
        Assert.Contains("public sealed record Relabel(string Id, string Label) : Command(Id);", Contracts);
    }

    [Fact]
    public void A_Record_That_Is_Sent_And_Received_Keeps_Every_Property_And_Has_No_Second_Type()
    {
        Assert.Contains("public sealed record Customer(int Id, string Name, string Display, Address Address, ", Contracts);
        Assert.Contains("public sealed record Address(string City, string Label);", Contracts);
        Assert.Contains("public sealed record Circle(string Label, double Radius, double Area) : Figure(Label);", Contracts);
        Assert.DoesNotContain("Input", Contracts);
    }

    [Fact]
    public void A_Record_That_Is_Only_Received_Has_No_Property_The_Server_Never_Writes()
        => Assert.Contains("public sealed record Stats(int Count);", Contracts);

    [Fact]
    public void A_Member_A_Derived_Record_Reads_Otherwise_Than_Its_Base_Is_One_Property()
    {
        // The product redeclares `Id` in the model; in the client it is the base's property.
        Assert.Contains("public record Entity(int Id, string Version);", Contracts);
        Assert.Contains("public sealed record Product(int Id, string Version, string Name) : Entity(Id, Version);", Contracts);
    }

    [Fact]
    public void A_Type_That_Is_Only_Included_Explicitly_Keeps_Every_Property()
        => Assert.Contains("public sealed record Audit(string Who, string Stamp);", Contracts);

    [Fact]
    public void The_Whole_Client_Compiles()
        => GeneratedCodeCompiler.CompileWholeClient(Files.Value);
}
