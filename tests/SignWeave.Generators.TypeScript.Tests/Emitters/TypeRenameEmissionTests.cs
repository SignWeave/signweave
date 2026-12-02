using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// Issue #54: a type-level <c>[ClientRename]</c> lands in <see cref="TypeDefinition.Name"/>. Every
/// place the TS adapter emits a type's identifier — definitions, references, union variants and the
/// <c>import type { … }</c> lists — must use that name rather than re-deriving the simple name from
/// the <see cref="TypeId"/>.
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
    public void Schema_Uses_Renamed_Names_For_Definitions_References_And_Union_Variants()
    {
        var schema = Generate("schema.ts");

        Assert.Contains("export interface BItem {", schema);
        Assert.Contains("Status: BStatus;", schema);
        Assert.Contains("Shape: BShape;", schema);
        Assert.Contains("export type BStatus = \"Active\" | \"Inactive\";", schema);
        Assert.Contains("export interface BPage<T> {", schema);
        Assert.Contains("export type BShape =", schema);
        Assert.Contains("& BCircle)", schema);
        Assert.Contains("& Square)", schema);
        Assert.Contains("export interface BCircle {", schema);

        Assert.DoesNotContain("interface Item ", schema);
        Assert.DoesNotContain(" Status =", schema);
        Assert.DoesNotContain("interface Page<", schema);
        Assert.DoesNotContain("type Shape ", schema);
        Assert.DoesNotContain("& Circle)", schema);
    }

    [Fact]
    public void RestClient_Imports_And_References_Renamed_Names()
    {
        var client = Generate("rest-client.ts");

        Assert.Contains("import type { BItem, BPage, BShape } from \"./schema\";", client);
        Assert.Contains("get(options?: RequestOptions): Promise<ApiResponse<200, BPage<BItem>> | UnexpectedResponse>;", client);
        Assert.Contains("put(body: BShape, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<BPage<BItem>>(response, await response.text()) };", client);
    }

    [Fact]
    public void HubClient_Imports_And_References_Renamed_Names()
    {
        var client = Generate("hub-client.ts");

        Assert.Contains("import type { BItem, BStatus } from \"./schema\";", client);
        Assert.Contains("fetch(status: BStatus): Promise<BItem>;", client);
        Assert.Contains("return connection.invoke<BItem>(\"Fetch\", status);", client);
        Assert.Contains("onItemChanged(handler: (item: BItem) => void): Unsubscribe;", client);
        Assert.Contains("const wrapped = (item: BItem) => handler(item);", client);
    }

    [Fact]
    public void Id_Without_A_Definition_Falls_Back_To_The_Simple_Name()
    {
        var names = new TypeNameResolver([]);

        Assert.Equal("Page", names.Resolve(new TypeId("Ext.Page<T>")));
        Assert.Equal("Payment", names.Resolve(new TypeId("Ext.Payment:union")));
    }

    [Fact]
    public void ClientRename_From_Source_Reaches_Schema_And_Rest_Client()
    {
        var files = ExtractAndGenerate(RenamedBackendSource, "typescript");
        var schema = files["schema.ts"];
        var client = files["rest-client.ts"];

        Assert.Contains("export interface PlayerProfile {", schema);
        Assert.Contains(": TsRank;", schema);
        Assert.Contains("export const TsRank = {", schema);
        Assert.Contains("export type TsRank = ", schema);
        Assert.DoesNotContain("interface Profile ", schema);
        Assert.DoesNotContain(" Rank ", schema);

        Assert.Contains("import type { PlayerProfile } from \"./schema\";", client);
        Assert.Contains("get(options?: RequestOptions): Promise<ApiResponse<200, PlayerProfile> | UnexpectedResponse>;", client);
    }

    [Fact]
    public void Target_Scoped_ClientRename_Applies_Only_To_The_Named_Target()
    {
        // The enum is renamed for "typescript" and "dotnet" only — the react target keeps its
        // source name, while the unscoped rename on the record applies everywhere.
        var schema = ExtractAndGenerate(RenamedBackendSource, "react")["schema.ts"];

        Assert.Contains("export interface PlayerProfile {", schema);
        Assert.Contains("export const Rank = {", schema);
        Assert.Contains(": Rank;", schema);
        Assert.DoesNotContain("TsRank", schema);
        Assert.DoesNotContain("NetRank", schema);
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

        var files = TypeScriptGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            Target = target,
            EmitBanner = false,
        });
        return files.ToDictionary(f => f.RelativePath, f => f.Contents, StringComparer.Ordinal);
    }

    private static string Generate(string relativePath)
    {
        var files = TypeScriptGenerator.Generate(BuildRenamedModel(), new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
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
