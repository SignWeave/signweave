using SignWeave.Core.IR;
using SignWeave.Generators.TypeScript.Emitters;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

public sealed class RestClientEmitterTests
{
    private static GeneratorOptions DefaultOptions => new()
    {
        GeneratorVersion = "0.1.0-test",
        EmitBanner = false,
    };

    private static Model BuildModel(params RestResource[] resources)
        => new()
        {
            Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            Rest = resources,
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };

    /// <summary>The model with an integer enum of each id, which a query value of that type needs (#290).</summary>
    private static Model WithEnums(Model model, params string[] ids)
        => model with
        {
            Types = [.. model.Types, .. ids.Select(id => new EnumType
            {
                Id = new TypeId(id),
                Name = id[(id.LastIndexOf('.') + 1)..],
                Filter = FilterMetadata.Empty,
                WireFormat = new IntegerEnumWireFormat(),
                Members = [new EnumMember { Name = "First", IntegerValue = 0, WireName = "First" }],
            })],
        };

    [Fact]
    public void Emits_The_Main_Client_And_The_Two_Runtime_Files()
    {
        var resource = new RestResource { Name = "Foos", RoutePrefix = "foos", Operations = [], Filter = FilterMetadata.Empty };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Equal(3, files.Count);
        Assert.Contains(files, f => f.RelativePath == "rest-client.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-adapter.ts");
        Assert.Contains(files, f => f.RelativePath == "runtime/http-client.ts");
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
        Assert.Contains("list(params?: RestaurantsListParams, options?: RequestOptions): Promise<ApiResponse<200, Page<RestaurantSummary>> | UnexpectedResponse>;", client);
        Assert.Contains("export function createRestaurantsClient(adapter: HttpAdapter): RestaurantsClientWithUrls {", client);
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

        Assert.Contains("get(id: string, options?: RequestOptions): Promise<ApiResponse<200, RestaurantDetails> | UnexpectedResponse>;", client);
        Assert.Contains("path: `/restaurants/${pathSegment(\"id\", id)}`", client);
    }

    [Fact]
    public void Path_Parameters_Are_Percent_Encoded()
    {
        // #152: a raw `${id}` let a value such as "../../me" or "x?y=1" reach another route or
        // add a query string. Every path parameter is encoded, whatever its type.
        var resource = new RestResource
        {
            Name = "Orders",
            RoutePrefix = "orders",
            Operations =
            [
                new RestOperation
                {
                    Name = "GetLine",
                    Method = RestMethod.Get,
                    Path = "{orderId}/lines/{line:int}",
                    Parameters =
                    [
                        new RestParameter { Name = "orderId", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true },
                        new RestParameter { Name = "line", Type = new PrimitiveRef(PrimitiveKind.Int32), Location = RestParameterLocation.Path, IsRequired = true },
                    ],
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var client = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("path: `/orders/${pathSegment(\"orderId\", orderId)}/lines/${pathSegment(\"line\", line)}`", client);
        Assert.DoesNotContain("${orderId}", client);
        Assert.DoesNotContain("${line}", client);
    }

    // #153 — placeholders beyond {name}: catch-all, optional and default-valued segments.

    private static RestParameter PathParam(string name, PrimitiveKind kind = PrimitiveKind.String, bool required = true, bool nullable = false)
        => new() { Name = name, Type = new PrimitiveRef(kind), Location = RestParameterLocation.Path, IsRequired = required, IsNullable = nullable };

    private static string EmitThings(string path, params RestParameter[] parameters)
    {
        var resource = new RestResource
        {
            Name = "Things",
            RoutePrefix = "things",
            Operations =
            [
                new RestOperation
                {
                    Name = "Get",
                    Method = RestMethod.Get,
                    Path = path,
                    Parameters = parameters,
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };
        return RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;
    }

    [Theory]
    [InlineData("files/{*path}")]
    [InlineData("files/{**path}")]
    [InlineData("files/{*path:minlength(1)}")]
    public void A_Catch_All_Parameter_Is_Encoded_Segment_By_Segment(string path)
    {
        // The value is the rest of the path: its "/" separate segments and must stay.
        var client = EmitThings(path, PathParam("path"));

        Assert.Contains("path: `/things/files/${pathRest(\"path\", path)}`", client);
        Assert.DoesNotContain("query:", client);
    }

    [Theory]
    [InlineData("opt/{id?}")]
    [InlineData("opt/{id:guid?}")]
    [InlineData("opt/{id=none}")]
    public void An_Optional_Segment_Is_Left_Out_Without_A_Value(string path)
    {
        var client = EmitThings(path, PathParam("id", required: false, nullable: true));

        Assert.Contains("get(id?: string | null, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("path: `/things/opt${hasPathValue(id) ? \"/\" + pathSegment(\"id\", id) : \"\"}`", client);
    }

    [Fact]
    public void An_Optional_Catch_All_Is_Left_Out_Without_A_Value()
    {
        var client = EmitThings("files/{**path}", PathParam("path", required: false, nullable: true));

        Assert.Contains(
            "path: `/things/files${hasPathValue(path) ? \"/\" + pathRest(\"path\", path) : \"\"}`",
            client);
    }

    [Fact]
    public void A_Default_Valued_Segment_Of_A_Required_Parameter_Is_Always_Sent()
    {
        var client = EmitThings("def/{page:int=1}", PathParam("page", PrimitiveKind.Int32));

        Assert.Contains("get(page: number, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("path: `/things/def/${pathSegment(\"page\", page)}`", client);
    }

    [Fact]
    public void An_Optional_Path_Parameter_Follows_The_Required_Parameters()
    {
        // TS1016: a required parameter cannot follow an optional one.
        var client = EmitThings(
            "search/{term?}",
            PathParam("term", required: false, nullable: true),
            new RestParameter { Name = "limit", Type = new PrimitiveRef(PrimitiveKind.Int32), Location = RestParameterLocation.Query, IsRequired = true },
            new RestParameter { Name = "cursor", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Query, IsRequired = false });

        Assert.Contains("get(params: ThingsGetParams, term?: string | null, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
    }

    [Fact]
    public void A_Placeholder_Matches_Its_Parameter_Whatever_The_Case()
    {
        var client = EmitThings("{OrderId}/note", PathParam("orderId"));

        Assert.Contains("path: `/things/${pathSegment(\"orderId\", orderId)}/note`", client);
    }

    [Fact]
    public void A_Placeholder_Without_A_Path_Parameter_Stays_As_Written()
    {
        var client = EmitThings("v{version:apiVersion}/list");

        Assert.Contains("path: `/things/v{version:apiVersion}/list`", client);
    }

    [Fact]
    public void Single_Response_Void_Operation_Returns_Its_Arm_And_The_Catch_All_Arm()
    {
        // #50: a bodyless single-response operation used to return without looking at the status.
        // Since #292 it returns a result like every method: its arm, and the catch-all arm for any other status.
        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "items",
            Operations =
            [
                new RestOperation
                {
                    Name = "Forget",
                    Method = RestMethod.Delete,
                    Path = "{id}",
                    Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var client = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("forget(id: string, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("case 204: discardBody(response); return { status: 204 };", client);
        Assert.Contains("default: return readUnexpected(response);", client);
        Assert.DoesNotContain("void response;", client);
        // Nothing throws for a status, so nothing imports ApiError; a body it does not read is let go of (#267).
        Assert.Contains("import { discardBody, handledArm as handledArm$, pathSegment, queryString, readUnexpected } from \"./runtime/http-adapter\";", client);
        Assert.Contains("import type { ApiResponseNoBody, HttpAdapter, HttpResponse as HttpResponse$, RequestOptions, UnexpectedResponse } from \"./runtime/http-adapter\";", client);
    }

    [Fact]
    public void Absolute_Operation_Path_Replaces_The_Resource_Prefix()
    {
        // #123: an IR path starting with "/" is absolute (ASP.NET attribute routing).
        var resource = new RestResource
        {
            Name = "Orders",
            RoutePrefix = "api/v1",
            Operations =
            [
                new RestOperation
                {
                    Name = "SetNote",
                    Method = RestMethod.Put,
                    Path = "/orders/{id}/note",
                    Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "orders",
                    Parameters = [],
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var client = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("path: `/orders/${pathSegment(\"id\", id)}/note`", client);
        Assert.DoesNotContain("api/v1/orders/${", client);
        Assert.Contains("path: `/api/v1/orders`", client);
    }

    [Fact]
    public void Every_Method_Takes_Options_Last_And_Passes_The_Signal_To_The_Adapter()
    {
        // #219, ADR 0034.
        var resource = new RestResource
        {
            Name = "Orders",
            RoutePrefix = "orders",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters = [new RestParameter { Name = "limit", Type = new PrimitiveRef(PrimitiveKind.Int32), Location = RestParameterLocation.Query, IsRequired = false }],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.Order") } }],
                    Filter = FilterMetadata.Empty,
                },
                new RestOperation
                {
                    Name = "Clear",
                    Method = RestMethod.Delete,
                    Path = "",
                    Parameters = [],
                    Responses = [new RestResponse { StatusCode = 204 }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var client = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("import type { ApiResponse, ApiResponseNoBody, HttpAdapter, HttpResponse as HttpResponse$, RequestOptions, UnexpectedResponse } from \"./runtime/http-adapter\";", client);
        // In the interface and in the factory alike, after the optional parameters.
        Assert.Contains("    list(params?: OrdersListParams, options?: RequestOptions): Promise<ApiResponse<200, Order> | UnexpectedResponse>;", client);
        Assert.Contains("    clear(options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
        Assert.Contains("async list(params?: OrdersListParams, options?: RequestOptions): Promise<ApiResponse<200, Order> | UnexpectedResponse> {", client);
        Assert.Contains("async clear(options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse> {", client);
        // No signal member without a signal: an explicit undefined fails exactOptionalPropertyTypes.
        Assert.Equal(2, client.Split("                ...(options?.signal && { signal: options.signal }),\n            });").Length - 1);
    }

    [Fact]
    public void The_Runtime_Has_The_Shipped_Adapter_In_A_File_Of_Its_Own()
    {
        var files = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        var adapter = files.First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;
        var shipped = files.First(f => f.RelativePath == "runtime/http-client.ts").Contents;

        Assert.Contains("import { markHandled, queryString, type HttpAdapter, type HttpOperation, type HttpRequest, type HttpResponse } from \"./http-adapter\";", shipped);
        Assert.Contains("export function createHttpAdapter(options: HttpAdapterOptions): HttpAdapter & Required<Pick<HttpAdapter, \"sessionChanged\">> {", shipped);
        // The contract knows nothing of fetch: an adapter for another library never loads it.
        Assert.DoesNotContain("fetch(", adapter);
        Assert.DoesNotContain("http-client", adapter);
        // The runtime's public surface for URLs (#272): queryString, for an adapter of one's own.
        // How a client builds an operation's URL stays inside rest-client.ts.
        Assert.Contains("export function queryString(", adapter);
        Assert.DoesNotContain("operationUrl", adapter);
    }

    [Fact]
    public void The_Adapter_Contract_Gains_A_Signal_And_A_Body_Stream()
    {
        var runtime = RestClientEmitter.Emit(BuildModel(), DefaultOptions).First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("    signal?: AbortSignal;\n}\n\n/** What a caller can say about one call", runtime);
        Assert.Contains("export interface RequestOptions {\n    /** Aborts the request. */\n    signal?: AbortSignal;\n}", runtime);
        Assert.Contains("    readonly body?: ReadableStream<Uint8Array> | null;", runtime);
        Assert.Contains("export interface FileResponse {", runtime);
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

        Assert.Contains("place(body: PlaceOrderRequest, options?: RequestOptions): Promise<ApiResponse<200, Order> | UnexpectedResponse>;", client);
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

        Assert.Contains("delete(id: string, options?: RequestOptions): Promise<ApiResponseNoBody<204> | UnexpectedResponse>;", client);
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
    public void A_Dictionary_Parameter_Imports_No_Key_Type_And_Is_Sent_As_Entries()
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

        var files = RestClientEmitter.Emit(WithEnums(BuildModel(resource), "Test.Language"), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // A key is a string in TypeScript: its type is not imported, which noUnusedLocals would refuse (#290).
        Assert.DoesNotContain("Language", client.Split('\n')[0], StringComparison.Ordinal);
        Assert.Contains("...entries$(\"translations\", params?.translations, \"empty\", (k) => k, (v) => v == null ? \"\" : String(v)),", client, StringComparison.Ordinal);
    }

    [Fact]
    public void Emits_Required_Body_Before_Optional_Query_Param()
    {
        // A POST /teams/{id}/members shape: a required path param,
        // an optional query param, and a required body. Naive path→query→body ordering
        // would emit `addMember(id, params?, body)` — a required param after an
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

        // The required body must precede the optional params object in the emitted signature.
        Assert.Contains("addMember(id: string, body: AddTeamMemberRequest, params?: TeamsAddMemberParams, options?: RequestOptions): Promise<ApiResponse<200, TeamMember> | UnexpectedResponse>;", client);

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

        // The interface names the runtime's interface of each arm (#292).
        Assert.Contains("ApiResponse<200, ItemDto> | ApiResponseNoBody<404> | UnexpectedResponse", client);
        // Factory body has switch
        Assert.Contains("switch (response.status)", client);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<ItemDto>(response, await response.text()) };", client);
        // An arm without a body lets go of one the server sends all the same (#267).
        Assert.Contains("case 404: await keepProblem(response); return { status: 404 };", client);
        // The catch-all arm (ADR 0020) is read by the runtime: the text, and the JSON when it is JSON (#195).
        Assert.Contains("default: return readUnexpected(response);", client);
    }

    // ADR 0017 — merged arms: optional bodies and several bodies per status.

    private static string EmitClient(params RestResponse[] responses)
    {
        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "items",
            Operations = [new RestOperation
            {
                Name = "Get",
                Method = RestMethod.Get,
                Path = "",
                Parameters = [],
                Responses = responses,
                Filter = FilterMetadata.Empty,
            }],
            Filter = FilterMetadata.Empty,
        };
        return RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents;
    }

    private static NamedTypeRef Named(string name) => new() { Target = new TypeId("Test." + name) };

    [Fact]
    public void Optional_Body_Arm_Is_Typed_Optional_And_Parsed_Only_When_Present()
    {
        var client = EmitClient(
            new RestResponse { StatusCode = 200, BodyTypes = [Named("ItemDto")], IsBodyOptional = true },
            new RestResponse { StatusCode = 404 });

        Assert.Contains("ApiResponseOptionalBody<200, ItemDto>", client);
        Assert.Contains(
            "case 200: { const __text = await response.text(); return __text ? { status: 200, body: JSON.parse(__text) as ItemDto } : { status: 200 }; }",
            client);
        Assert.Contains("import type { ItemDto } from \"./schema\";", client);
    }

    // ADR 0027 — declared error arms never throw on a body that isn't the declared JSON.

    [Fact]
    public void Declared_Error_Arm_Reads_Its_Body_Leniently_And_Types_It_Optional()
    {
        // #151: a proxy or CDN may answer a declared status with text, HTML or nothing.
        // `JSON.parse` then threw a SyntaxError and the caller never saw the status.
        var client = EmitClient(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404, Type = Named("ProblemDetails") });

        Assert.Contains("ApiResponseOptionalBody<404, ProblemDetails>", client);
        Assert.Contains(
            "case 404: { const __body = await tryReadJson<ProblemDetails>(response); return __body === undefined ? { status: 404 } : { status: 404, body: __body }; }",
            client);
        Assert.Contains("import { handledArm as handledArm$, jsonBody, queryString, readUnexpected, tryReadJson } from \"./runtime/http-adapter\";", client);
    }

    [Fact]
    public void Success_Arm_Next_To_An_Error_Arm_Keeps_Its_Required_Body()
    {
        var client = EmitClient(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404, Type = Named("ProblemDetails") });

        Assert.Contains("ApiResponse<200, ItemDto>", client);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<ItemDto>(response, await response.text()) };", client);
    }

    [Fact]
    public void Error_Arm_With_An_Optional_Or_Merged_Body_Is_Read_Leniently_Too()
    {
        var client = EmitClient(
            new RestResponse { StatusCode = 204 },
            new RestResponse { StatusCode = 403, BodyTypes = [Named("ProblemDetails")], IsBodyOptional = true },
            new RestResponse { StatusCode = 409, BodyTypes = [Named("A"), Named("B")] });

        Assert.Contains("ApiResponseOptionalBody<403, ProblemDetails>", client);
        Assert.Contains("case 403: { const __body = await tryReadJson<ProblemDetails>(response); return __body === undefined ? { status: 403 } : { status: 403, body: __body }; }", client);
        Assert.Contains("ApiResponseOptionalBody<409, A | B>", client);
        Assert.Contains("case 409: { const __body = await tryReadJson<A | B>(response); return __body === undefined ? { status: 409 } : { status: 409, body: __body }; }", client);
    }

    [Fact]
    public void Client_Without_Error_Bodies_Does_Not_Import_TryReadJson()
    {
        var client = EmitClient(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404 });

        Assert.DoesNotContain("tryReadJson", client);
    }

    [Fact]
    public void Runtime_Adapter_Defines_TryReadJson_That_Never_Throws()
    {
        var runtime = RestClientEmitter.Emit(BuildModel(), DefaultOptions).First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("export async function tryReadJson<T>(response: HttpResponse): Promise<T | undefined> {", runtime);
        // The content type decides whether the body is parsed at all.
        Assert.Contains("response.headers.get(\"Content-Type\")", runtime);
        // Malformed JSON is no body, not an exception.
        Assert.Contains("} catch {", runtime);
        Assert.Contains("return undefined;", runtime);
    }

    [Fact]
    public void Several_Bodies_For_One_Status_Render_As_A_Union()
    {
        var client = EmitClient(
            new RestResponse { StatusCode = 200, BodyTypes = [Named("A"), Named("B")] },
            new RestResponse { StatusCode = 404 });

        Assert.Contains("ApiResponse<200, A | B>", client);
        Assert.Contains("case 200: return { status: 200, body: jsonBody<A | B>(response, await response.text()) };", client);
        Assert.Contains("import type { A, B } from \"./schema\";", client);
    }

    [Fact]
    public void Single_Optional_Body_Response_Has_An_Arm_Without_A_Body_For_An_Empty_Body()
    {
        var client = EmitClient(new RestResponse { StatusCode = 200, BodyTypes = [Named("ItemDto")], IsBodyOptional = true });

        Assert.Contains("get(options?: RequestOptions): Promise<ApiResponseOptionalBody<200, ItemDto> | UnexpectedResponse>;", client);
        Assert.Contains(
            "case 200: { const __text = await response.text(); return __text ? { status: 200, body: JSON.parse(__text) as ItemDto } : { status: 200 }; }",
            client);
    }

    [Fact]
    public void A_Single_Success_Arm_Is_A_Result_Whose_Other_Statuses_Are_The_Catch_All_Arm()
    {
        // A single-success-status endpoint (e.g. Ok<T[]>) previously generated a bare
        // `return JSON.parse(response.body) as T[];` with NO status check — a non-2xx body
        // would silently mis-type or throw a raw SyntaxError. Since #292 every other status is the
        // catch-all arm, and nothing throws for a status.
        var resource = new RestResource
        {
            Name = "Verifications",
            RoutePrefix = "verifications",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters = [],
                    Responses = [new RestResponse { StatusCode = 200, Type = new ArrayTypeRef { Element = new NamedTypeRef { Target = new TypeId("Test.Verification") } } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("list(options?: RequestOptions): Promise<ApiResponse<200, Verification[]> | UnexpectedResponse>;", client);
        // The status is looked at before the parse.
        Assert.Contains("case 200: return { status: 200, body: jsonBody<Verification[]>(response, await response.text()) };", client);
        Assert.Contains("default: return readUnexpected(response);", client);
        Assert.Contains("import { handledArm as handledArm$, jsonBody, queryString, readUnexpected } from \"./runtime/http-adapter\";", client);
        Assert.DoesNotContain("ApiError", client);
    }

    [Fact]
    public void Runtime_Adapter_Defines_ApiError_With_Status_And_Response()
    {
        // #292: the arm that arrived, not its text; a generic interface and a class behind it.
        var files = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        var runtime = files.First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("export interface ApiError<TResponse extends AnyApiResponse = AnyApiResponse> extends Error {", runtime);
        Assert.Contains("} = class ApiError<TResponse extends AnyApiResponse = AnyApiResponse> extends Error {", runtime);
        Assert.Contains("public readonly status: number;", runtime);
        Assert.Contains("public readonly response: TResponse;", runtime);
        Assert.DoesNotContain("public readonly body: string", runtime);
    }

    [Fact]
    public void Runtime_Response_Is_A_Lazy_Subset_Of_The_Fetch_Response()
    {
        // ADR 0026: a fetch-based adapter can return the fetch Response as it is.
        var runtime = RestClientEmitter.Emit(BuildModel(), DefaultOptions).First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("readonly status: number;", runtime);
        Assert.Contains("readonly headers: { get(name: string): string | null };", runtime);
        Assert.Contains("text(): Promise<string>;", runtime);
        Assert.Contains("blob(): Promise<Blob>;", runtime);
        Assert.Contains("body?: string | FormData;", runtime);
        Assert.Contains("export function fileResponse(response: HttpResponse): FileResponse {", runtime);
        Assert.DoesNotContain("readFile", runtime);
        // The response is no catch-all arm: it has no text of its own as a member.
        var response = runtime[runtime.IndexOf("export interface HttpResponse {", StringComparison.Ordinal)..];
        Assert.DoesNotContain("status: number;\n    body: string;", response[..response.IndexOf('}')].Replace("\r\n", "\n"));
    }

    [Fact]
    public void Does_Not_Import_ApiError_When_Only_Multi_Status_Operations_Exist()
    {
        // Every operation returns every status as data (ADR 0013, #292) and never throws for one,
        // so no client imports ApiError.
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
                    Responses = [new RestResponse { StatusCode = 204, Type = null }, new RestResponse { StatusCode = 404, Type = null }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.DoesNotContain("import { ApiError }", client);
    }

    [Fact]
    public void Guards_Every_Scalar_Query_Param_Against_Null_And_Undefined()
    {
        // Non-nullable OPTIONAL scalar (`limit?: number`): previously emitted `String(limit)`
        // unconditionally, so a runtime-undefined serialized to the literal "undefined"
        // (produced ?limit=undefined → HTTP 400). Every scalar query param must guard uniformly.
        var resource = new RestResource
        {
            Name = "Foos",
            RoutePrefix = "foos",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter { Name = "limit", Type = new PrimitiveRef(PrimitiveKind.Int32), Location = RestParameterLocation.Query, IsRequired = false },
                        new RestParameter { Name = "cursor", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Query, IsRequired = false, IsNullable = true },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.FooDto") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // Uniform guard applied regardless of declared nullability or scalar type.
        Assert.Contains("limit: params?.limit == null ? undefined : String(params.limit),", client);
        Assert.Contains("cursor: params?.cursor == null ? undefined : String(params.cursor),", client);
        // The unconditional-String() shape that turned undefined into "undefined" is gone.
        Assert.DoesNotContain("limit: String(params", client);
    }

    [Fact]
    public void Collection_Query_Params_Map_To_One_Entry_Per_Element()
    {
        // A GET /teams/{id}/activity shape
        // (IReadOnlyList<EventCategory>? categories, IReadOnlyList<string>? memberIds):
        // String(array) comma-joins the elements (?categories=a,b), which ASP.NET Core's
        // default collection binding does NOT split — the server binds null and the filter
        // silently no-ops. Collections must instead pass a string[] so the adapter appends
        // one repeated key=value pair per element (?categories=a&categories=b).
        var resource = new RestResource
        {
            Name = "Activity",
            RoutePrefix = "teams/{id}/activity",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true },
                        new RestParameter
                        {
                            Name = "categories",
                            Type = new ListTypeRef { Element = new NamedTypeRef { Target = new TypeId("Test.EventCategory") }, Shape = CollectionShape.ReadOnlyList },
                            Location = RestParameterLocation.Query,
                            IsRequired = false,
                            IsNullable = true,
                        },
                        new RestParameter
                        {
                            Name = "memberIds",
                            Type = new ListTypeRef { Element = new PrimitiveRef(PrimitiveKind.String), Shape = CollectionShape.ReadOnlyList },
                            Location = RestParameterLocation.Query,
                            IsRequired = false,
                            IsNullable = true,
                        },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.ActivityPage") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var files = RestClientEmitter.Emit(WithEnums(BuildModel(resource), "Test.EventCategory"), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // Enum-typed and string-typed collections both map element-wise, null/undefined guarded.
        Assert.Contains("categories: params?.categories == null ? undefined : params.categories.map((v) => String(v)),", client);
        Assert.Contains("memberIds: params?.memberIds == null ? undefined : params.memberIds.map((v) => String(v)),", client);
        // The comma-joining String(collection) shape must be gone.
        Assert.DoesNotContain("String(params.categories)", client);
        Assert.DoesNotContain("String(params.memberIds)", client);
    }

    [Fact]
    public void Runtime_Adapter_Query_Accepts_String_Arrays_For_Repeated_Keys()
    {
        var files = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        var runtime = files.First(f => f.RelativePath == "runtime/http-adapter.ts").Contents;

        Assert.Contains("query?: Record<string, string | readonly string[] | undefined>;", runtime);
    }

    [Fact]
    public void Emits_Deprecated_JsDoc_On_Obsolete_Operation()
    {
        var resource = BuildObsoleteResource(
            new Obsolescence { Message = "Use listV2 instead." }, xmlDoc: null);

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("    /** @deprecated Use listV2 instead. */", client);
        // The member with url repeats it (#272): an editor strikes a member through only for a
        // tag on that member, while the summary is inherited from the overridden method.
        var wide = client.Replace("\r\n", "\n")[client.Replace("\r\n", "\n").IndexOf("export interface WidgetsClientWithUrls", StringComparison.Ordinal)..];
        Assert.Contains("    /** @deprecated Use listV2 instead. */\n    list: WidgetsClient[\"list\"] & { url(", wide);
    }

    [Fact]
    public void A_Method_With_Url_Has_No_Doc_Of_Its_Own_Unless_Obsolete()
    {
        var resource = BuildObsoleteResource(obsolete: null, xmlDoc: "Lists all widgets.");

        var client = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).First(f => f.RelativePath == "rest-client.ts").Contents.Replace("\r\n", "\n");

        // The member with url shows the method's doc on hover and in completion, inherited; it is not repeated.
        Assert.Equal(1, client.Split("Lists all widgets.").Length - 1);
        Assert.Contains("/** WidgetsClient with url on each operation: what createWidgetsClient returns. */\nexport interface WidgetsClientWithUrls", client);
    }

    [Fact]
    public void Merges_Deprecated_Tag_Into_Existing_Summary_JsDoc_Block()
    {
        var resource = BuildObsoleteResource(
            new Obsolescence { Message = "Use listV2 instead." }, xmlDoc: "Lists all widgets.");

        var files = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);
        var client = files.First(f => f.RelativePath == "rest-client.ts").Contents;

        // One merged JSDoc block — summary and @deprecated together, not two blocks.
        var expected =
            "    /**\n" +
            "     * Lists all widgets.\n" +
            "     * @deprecated Use listV2 instead.\n" +
            "     */\n";
        Assert.Contains(expected, client.Replace("\r\n", "\n"));
        Assert.DoesNotContain("/** Lists all widgets. */", client);
    }

    private static RestResource BuildObsoleteResource(Obsolescence? obsolete, string? xmlDoc) => new()
    {
        Name = "Widgets",
        RoutePrefix = "widgets",
        Operations =
        [
            new RestOperation
            {
                Name = "List",
                Method = RestMethod.Get,
                Path = "",
                Parameters = [],
                Responses = [new RestResponse { StatusCode = 200, Type = new PrimitiveRef(PrimitiveKind.Int32) }],
                XmlDoc = xmlDoc,
                Obsolete = obsolete,
                Filter = FilterMetadata.Empty,
            },
        ],
        Filter = FilterMetadata.Empty,
    };
}
