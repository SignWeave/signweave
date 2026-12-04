using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// Issue #54: a type-level <c>[ClientRename]</c> lands in <see cref="TypeDefinition.Name"/>. Every
/// place the .NET adapter emits a type's identifier — declarations, references, polymorphic
/// <c>[JsonDerivedType]</c> variants and base types — must use that name rather than re-deriving
/// the simple name from the <see cref="TypeId"/>.
/// </summary>
public sealed class TypeRenameEmissionTests
{
    private static readonly TypeId ItemId = new("B.Contracts.Item");
    private static readonly TypeId StatusId = new("B.Contracts.Status");
    private static readonly TypeId PageId = new("B.Contracts.Page<T>");
    private static readonly TypeId ShapeId = new("B.Contracts.Shape");
    private static readonly TypeId CircleId = new("B.Contracts.Circle");
    private static readonly TypeId SquareId = new("B.Contracts.Square");

    [Fact]
    public void Contracts_Use_Renamed_Names_For_Declarations_References_Variants_And_Base_Types()
    {
        var contracts = Generate("Contracts.cs");

        Assert.Contains("public sealed record BItem(BStatus Status, BShape Shape);", contracts);
        Assert.Contains("public enum BStatus", contracts);
        Assert.Contains("public sealed record BPage<T>(", contracts);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(BCircle), \"circle\")]", contracts);
        Assert.Contains("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(Square), \"square\")]", contracts);
        Assert.Contains("public abstract record BShape", contracts);
        Assert.Contains("public sealed record BCircle(double Radius) : BShape;", contracts);
        Assert.Contains("public sealed record Square(double Side) : BShape;", contracts);

        Assert.DoesNotContain("record Item(", contracts);
        Assert.DoesNotContain("enum Status", contracts);
        Assert.DoesNotContain("record Page<", contracts);
        Assert.DoesNotContain("record Shape", contracts);
        Assert.DoesNotContain("typeof(Circle)", contracts);
    }

    [Fact]
    public void RestClients_Reference_Renamed_Names()
    {
        var rest = Generate("Rest/RestClients.cs");

        Assert.Contains("public global::Test.Generated.Contracts.BPage<global::Test.Generated.Contracts.BItem> EnsureSuccess()", rest);
        Assert.Contains("PutAsync(BShape body,", rest);
        Assert.DoesNotContain("Page<Item>", rest);
    }

    [Fact]
    public void HubClients_Reference_Renamed_Names()
    {
        var hubs = Generate("Hubs/HubClients.cs");

        Assert.Contains("global::System.Threading.Tasks.Task<BItem> FetchAsync(BStatus status,", hubs);
        Assert.Contains("OnItemChanged(global::System.Action<BItem> handler)", hubs);
        Assert.DoesNotContain("Task<Item>", hubs);
    }

    [Fact]
    public void Id_Without_A_Definition_Falls_Back_To_The_Simple_Name()
    {
        var names = new TypeNameResolver([]);

        Assert.Equal("Page", names.Resolve(new TypeId("Ext.Page<T>")));
        Assert.Equal("Payment", names.Resolve(new TypeId("Ext.Payment:union")));
    }

    [Fact]
    public void ClientRename_From_Source_Reaches_Contracts_And_Rest_Client_Per_Target()
    {
        // The record's rename is unscoped; the enum carries one rename per target, so the
        // dotnet output must pick "NetRank" and never the typescript-scoped "TsRank".
        var files = ExtractAndGenerate(RenamedBackendSource, "dotnet");
        var contracts = files["Contracts.cs"];
        var rest = files["Rest/RestClients.cs"];

        Assert.Contains("public sealed record PlayerProfile(string Name, NetRank Rank);", contracts);
        Assert.Contains("public enum NetRank", contracts);
        Assert.DoesNotContain("record Profile(", contracts);
        Assert.DoesNotContain("enum Rank", contracts);
        Assert.DoesNotContain("TsRank", contracts);

        Assert.Contains("public global::Test.Generated.Contracts.PlayerProfile EnsureSuccess()", rest);
    }

    private const string RenamedBackendSource = """
        using SignWeave;
        using Microsoft.AspNetCore.Mvc;

        namespace Test.Contracts
        {
            [ClientRename("PlayerProfile")]
            public sealed record Profile(string Name, Rank Rank);

            [ClientRename("TsRank", Targets = new[] { "typescript" })]
            [ClientRename("NetRank", Targets = new[] { "dotnet" })]
            public enum Rank { Bronze, Silver }
        }

        namespace Test.Api
        {
            [ApiController, Route("api/players")]
            public sealed class PlayersController : ControllerBase
            {
                [HttpGet] public ActionResult<Test.Contracts.Profile> Get() => default!;
            }
        }
        """;

    private static Dictionary<string, string> ExtractAndGenerate(string source, string target)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = target,
        }).Model;

        var files = DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        return files.ToDictionary(f => f.RelativePath, f => f.Contents, StringComparer.Ordinal);
    }

    private static string Generate(string relativePath)
    {
        var files = DotNetGenerator.Generate(BuildRenamedModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Test.Generated",
            EmitBanner = false,
        });
        return files.Single(f => f.RelativePath == relativePath).Contents;
    }

    /// <summary>
    /// Every type is renamed except <c>Square</c>, whose definition keeps its source name — so a
    /// union mixing renamed and un-renamed variants is covered too.
    /// </summary>
    private static Model BuildRenamedModel()
    {
        var item = new RecordType
        {
            Id = ItemId,
            Name = "BItem",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields =
            [
                Field("Status", new NamedTypeRef { Target = StatusId }),
                Field("Shape", new NamedTypeRef { Target = ShapeId }),
            ],
        };
        var status = new EnumType
        {
            Id = StatusId,
            Name = "BStatus",
            Filter = FilterMetadata.Empty,
            WireFormat = new StringEnumWireFormat(NamingConvention.AsWritten),
            Members =
            [
                new EnumMember { Name = "Active", IntegerValue = 0, WireName = "Active" },
                new EnumMember { Name = "Inactive", IntegerValue = 1, WireName = "Inactive" },
            ],
        };
        var page = new RecordType
        {
            Id = PageId,
            Name = "BPage",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            TypeParameters = [new TypeParameter("T")],
            Fields = [Field("Items", new ListTypeRef { Element = new TypeParameterRef("T"), Shape = CollectionShape.List })],
        };
        var shape = new RecordType
        {
            Id = ShapeId,
            Name = "BShape",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            IsAbstract = true,
            Fields = [],
        };
        var circle = new RecordType
        {
            Id = CircleId,
            Name = "BCircle",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [Field("Radius", new PrimitiveRef(PrimitiveKind.Double))],
        };
        var square = new RecordType
        {
            Id = SquareId,
            Name = "Square",
            Filter = FilterMetadata.Empty,
            SourceKind = RecordSourceKind.Record,
            Fields = [Field("Side", new PrimitiveRef(PrimitiveKind.Double))],
        };
        var shapeUnion = new UnionType
        {
            Id = new TypeId(ShapeId.Value + ":union"),
            Name = "BShape",
            Filter = FilterMetadata.Empty,
            Discriminator = new DiscriminatorStrategy
            {
                PropertyName = "$type",
                Mapping = new Dictionary<string, TypeId>(StringComparer.Ordinal) { ["circle"] = CircleId, ["square"] = SquareId },
            },
            Variants =
            [
                new UnionVariant { Discriminator = "circle", Target = CircleId },
                new UnionVariant { Discriminator = "square", Target = SquareId },
            ],
        };

        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "api/items",
            Operations =
            [
                new RestOperation
                {
                    Name = "Get",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters = [],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = PageId, TypeArguments = [new NamedTypeRef { Target = ItemId }] } }],
                    Filter = FilterMetadata.Empty,
                },
                new RestOperation
                {
                    Name = "Put",
                    Method = RestMethod.Put,
                    Path = "",
                    Parameters = [],
                    Body = new RestBody { Type = new NamedTypeRef { Target = ShapeId }, ContentType = "application/json" },
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var hub = new HubContract
        {
            Name = "Items",
            RoutePath = "/hubs/items",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "Fetch",
                    Parameters = [new HubParameter { Name = "status", Type = new NamedTypeRef { Target = StatusId } }],
                    ReturnType = new NamedTypeRef { Target = ItemId },
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "ItemChanged",
                    Parameters = [new HubParameter { Name = "item", Type = new NamedTypeRef { Target = ItemId } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        return new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [circle, item, page, shape, shapeUnion, square, status],
            Hubs = [hub],
            Rest = [resource],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten, StringEnumsEnabled = true },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten, StringEnumsEnabled = true },
            },
        };
    }

    private static FieldShape Field(string name, TypeRef type)
        => new() { Name = name, Type = type, IsRequired = true, Filter = FilterMetadata.Empty };
}
