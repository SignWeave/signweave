using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

public sealed class RestClientEmitterTests
{
    private static GeneratorOptions DefaultOptions => new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        EmitBanner = false,
    };

    private static Model BuildModel(params RestResource[] resources)
        => new()
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            Rest = resources,
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };

    [Fact]
    public void Emits_Two_Files_The_Main_Client_And_Runtime_Adapter()
    {
        var resource = new RestResource { Name = "Foos", RoutePrefix = "foos", Operations = [], Filter = FilterMetadata.Empty };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Equal(2, files.Count);
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
    }

    [Fact]
    public void Emits_Interface_And_Factory_For_Each_Resource()
    {
        var resource = new RestResource
        {
            Name = "Restaurants",
            RoutePrefix = "restaurants",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter { Name = "pageSize", Type = new PrimitiveRef(PrimitiveKind.Int32), Location = RestParameterLocation.Query, IsRequired = false },
                        new RestParameter { Name = "cursor", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Query, IsRequired = false, IsNullable = true },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.Page<T>"), TypeArguments = [new NamedTypeRef { Target = new TypeId("Test.RestaurantSummary") }] } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("export interface RestaurantsClient {", client);
        Assert.Contains("list(pageSize?: number, cursor?: string | null): Promise<Page<RestaurantSummary>>;", client);
        Assert.Contains("export function createRestaurantsClient(adapter: HttpAdapter): RestaurantsClient {", client);
        Assert.Contains("method: \"GET\"", client);
    }

    [Fact]
    public void Emits_Path_Parameter_Substitution_With_Template_Literal()
    {
        var resource = new RestResource
        {
            Name = "Restaurants",
            RoutePrefix = "restaurants",
            Operations =
            [
                new RestOperation
                {
                    Name = "Get",
                    Method = RestMethod.Get,
                    Path = "{id:guid}",
                    Parameters =
                    [
                        new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.Guid), Location = RestParameterLocation.Path, IsRequired = true },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.RestaurantDetails") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("get(id: string): Promise<RestaurantDetails>;", client);
        Assert.Contains("path: `/restaurants/${id}`", client);
    }

    [Fact]
    public void Emits_Body_Parameter_For_Post_Operations()
    {
        var resource = new RestResource
        {
            Name = "Orders",
            RoutePrefix = "orders",
            Operations =
            [
                new RestOperation
                {
                    Name = "Place",
                    Method = RestMethod.Post,
                    Path = "",
                    Parameters = [],
                    Body = new RestBody { Type = new NamedTypeRef { Target = new TypeId("Test.PlaceOrderRequest") }, ContentType = "application/json" },
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.Order") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("place(body: PlaceOrderRequest): Promise<Order>;", client);
        Assert.Contains("method: \"POST\"", client);
        Assert.Contains("body: JSON.stringify(body)", client);
    }

    [Fact]
    public void Emits_Void_Return_For_Untyped_Response()
    {
        var resource = new RestResource
        {
            Name = "Things",
            RoutePrefix = "things",
            Operations =
            [
                new RestOperation
                {
                    Name = "Delete",
                    Method = RestMethod.Delete,
                    Path = "{id:guid}",
                    Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.Guid), Location = RestParameterLocation.Path, IsRequired = true }],
                    Responses = [new RestResponse { StatusCode = 204, Type = null }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("delete(id: string): Promise<void>;", client);
        Assert.Contains("method: \"DELETE\"", client);
    }

    [Fact]
    public void Runtime_Adapter_File_Has_The_HttpAdapter_Interface()
    {
        var files = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        var runtime = files.First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("export interface HttpAdapter {", runtime);
        Assert.Contains("request(input: HttpRequest): Promise<HttpResponse>;", runtime);
    }

    [Fact]
    public void Emits_Schema_Import_For_MapTypeRef_With_Named_Type_Key()
    {
        var resource = new RestResource
        {
            Name = "Translations",
            RoutePrefix = "translations",
            Operations =
            [
                new RestOperation
                {
                    Name = "Get",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter
                        {
                            Name = "translations",
                            Type = new MapTypeRef
                            {
                                Key = new NamedTypeRef { Target = new TypeId("Test.Language") },
                                Value = new PrimitiveRef(PrimitiveKind.String),
                            },
                            Location = RestParameterLocation.Query,
                            IsRequired = true,
                        },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new PrimitiveRef(PrimitiveKind.String) }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("import type { Language } from \"./schema\";", client);
    }

    [Fact]
    public void Emits_Required_Body_Before_Optional_Query_Param()
    {
        // A POST /teams/{id}/members shape: a required path param,
        // an optional query param, and a required body. Naive path→query→body ordering
        // would emit `addMember(id, notifyOwner?, body)` — a required param after an
        // optional one, which is TS1016. Required params must precede optional ones.
        var resource = new RestResource
        {
            Name = "Teams",
            RoutePrefix = "teams",
            Operations =
            [
                new RestOperation
                {
                    Name = "AddMember",
                    Method = RestMethod.Post,
                    Path = "{id}/members",
                    Parameters =
                    [
                        new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true },
                        new RestParameter { Name = "notifyOwner", Type = new PrimitiveRef(PrimitiveKind.Boolean), Location = RestParameterLocation.Query, IsRequired = false },
                    ],
                    Body = new RestBody { Type = new NamedTypeRef { Target = new TypeId("Test.AddTeamMemberRequest") }, ContentType = "application/json" },
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.TeamMember") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // The required body must precede the optional query param in the emitted signature.
        Assert.Contains("addMember(id: string, body: AddTeamMemberRequest, notifyOwner?: boolean): Promise<TeamMember>;", client);

        // Guard against regression: no required parameter (one without `?`) may follow an
        // optional one (`?:`) within any emitted method signature.
        AssertNoRequiredParamAfterOptional(client);
    }

    /// <summary>
    /// Scans every emitted method signature for the TS1016 shape: a required parameter
    /// (declared as <c>name: Type</c>) following an optional one (<c>name?: Type</c>).
    /// </summary>
    private static void AssertNoRequiredParamAfterOptional(string client)
    {
        foreach (System.Text.RegularExpressions.Match m in
                 System.Text.RegularExpressions.Regex.Matches(client, @"\(([^()]*)\)\s*:\s*Promise<"))
        {
            var paramList = m.Groups[1].Value;
            if (string.IsNullOrWhiteSpace(paramList))
                continue;

            var seenOptional = false;
            foreach (var raw in paramList.Split(','))
            {
                var part = raw.Trim();
                if (part.Length == 0)
                    continue;
                var name = part.Split(':')[0].Trim();
                var isOptional = name.EndsWith("?", StringComparison.Ordinal);
                if (isOptional)
                    seenOptional = true;
                else
                    Assert.False(seenOptional, $"Required parameter '{name}' follows an optional one in signature: ({paramList})");
            }
        }
    }

    [Fact]
    public void Emits_Status_Discriminated_Union_For_Multi_Status_Operation()
    {
        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "items",
            Operations = [new RestOperation
            {
                Name = "Get",
                Method = RestMethod.Get,
                Path = "{id}",
                Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                Responses =
                [
                    new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.ItemDto") }, ContentType = "application/json" },
                    new RestResponse { StatusCode = 404, Type = null, ContentType = null },
                ],
                Filter = FilterMetadata.Empty,
            }],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // Interface uses inline union
        Assert.Contains("{ status: 200; body: ItemDto } | { status: 404 } | { status: number; body: string }", client);
        // Factory body has switch
        Assert.Contains("switch (response.status)", client);
        Assert.Contains("case 200: return { status: 200, body: JSON.parse(response.body) as ItemDto };", client);
        Assert.Contains("case 404: return { status: 404 };", client);
        Assert.Contains("default: return { status: response.status, body: response.body };", client);
    }
}
