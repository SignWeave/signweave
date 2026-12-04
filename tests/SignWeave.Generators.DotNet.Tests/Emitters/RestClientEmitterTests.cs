using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class RestClientEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model BuildModel(params RestResource[] resources) => new()
    {
        Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = [],
        Hubs = [],
        Rest = resources,
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = true },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase, StringEnumsEnabled = true },
        },
    };

    [Fact]
    public void Emits_File_At_Rest_Path()
    {
        var file = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Equal("Rest/RestClients.cs", file.RelativePath);
    }

    [Fact]
    public void Wraps_Output_In_Rest_Subnamespace_With_Contracts_Using()
    {
        var file = RestClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Contains("namespace Test.Generated.Rest;", file.Contents);
        Assert.Contains("using Test.Generated.Contracts;", file.Contents);
    }

    [Fact]
    public void Emits_Interface_And_Class_Per_Resource()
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("public interface IRestaurantsClient", file.Contents);
        Assert.Contains("public sealed class RestaurantsClient : IRestaurantsClient", file.Contents);
        Assert.Contains("ListAsync(int? pageSize = null, string? cursor = null, global::System.Threading.CancellationToken ct = default)", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task<RestaurantsListResult> ListAsync(", file.Contents);
        Assert.Contains("    public Page<RestaurantSummary> EnsureSuccess()", file.Contents);
    }

    [Fact]
    public void Emits_Path_Parameter_With_Interpolation_And_Encoding()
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
                    Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.Guid), Location = RestParameterLocation.Path, IsRequired = true }],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.RestaurantDetails") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        // Path segments are pre-declared as locals so that global:: qualifiers do not
        // appear inside $"..." interpolation holes (invalid on netstandard2.0).
        Assert.Contains("var __seg_id = global::System.Uri.EscapeDataString(id.ToString());", file.Contents);
        Assert.Contains("var path = $\"restaurants/{__seg_id}\";", file.Contents);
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
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("var path = $\"orders/{__seg_id}/note\";", file.Contents);
        Assert.DoesNotContain("api/v1/orders", file.Contents);
    }

    [Fact]
    public void Emits_Post_With_Body_Parameter_And_Json_Serialisation()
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("PlaceAsync(PlaceOrderRequest body, global::System.Threading.CancellationToken ct = default)", file.Contents);
        Assert.Contains("global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(body, _json)", file.Contents);
        Assert.Contains("global::System.Net.Http.HttpMethod.Post", file.Contents);
    }

    [Fact]
    public void Required_Body_Precedes_Optional_Query_Params()
    {
        // A POST /teams/{id}/members shape: a required path param,
        // an optional query param, and a required body. Naive path→query→body ordering
        // would emit `AddMemberAsync(string id, bool? notifyOwner = null, AddTeamMemberRequest body, ...)`
        // — a required param after an optional one, which is CS1737. Required params
        // (path, required query, body) must precede optional query params; ct = default stays last.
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        // The required body must precede the optional query param in the emitted signature.
        Assert.Contains("AddMemberAsync(string id, AddTeamMemberRequest body, bool? notifyOwner = null, global::System.Threading.CancellationToken ct = default)", file.Contents);
        // Guard against regression: the broken CS1737 shape must not be emitted.
        Assert.DoesNotContain("bool? notifyOwner = null, AddTeamMemberRequest body", file.Contents);
    }

    [Fact]
    public void Emits_Delete_With_No_Return_As_Task()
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("global::System.Threading.Tasks.Task<ThingsDeleteResult> DeleteAsync(", file.Contents);
        // No body: EnsureSuccess() returns nothing, and the 204 is not read (#267).
        Assert.Contains("    public void EnsureSuccess()", file.Contents);
        Assert.Contains("if ((int)response.StatusCode == 204) return global::Test.Generated.ApiResult.Received(new ThingsDeleteResult.NoContent(), response, null);", file.Contents);
        Assert.Contains("new global::System.Net.Http.HttpRequestMessage(global::System.Net.Http.HttpMethod.Delete, url)", file.Contents);
        Assert.Contains("_http.SendAsync(request, ct)", file.Contents);
        Assert.DoesNotContain("ReadJson", file.Contents);
    }

    [Fact]
    public void Emits_Abstract_Union_Record_For_Multi_Status_Operation()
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("public abstract record ItemsGetResult", file.Contents);
        Assert.Contains("public sealed record Ok(ItemDto Value) : ItemsGetResult(200);", file.Contents);
        Assert.Contains("public sealed record NotFound() : ItemsGetResult(404);", file.Contents);
        // The catch-all case keeps its two positional members; the JSON is a member next to them (#195).
        Assert.Contains("public sealed record Unexpected(int Status, string Body) : ItemsGetResult(Status, Body)\n", file.Contents);
        Assert.Contains("public global::System.Text.Json.JsonElement? Json { get; init; }", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task<ItemsGetResult>", file.Contents);
    }

    // ADR 0017 — merged arms: optional bodies and several bodies per status.

    private static string EmitItemsGet(params RestResponse[] responses)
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
        return RestClientEmitter.Emit(BuildModel(resource), DefaultOptions).Contents;
    }

    private static NamedTypeRef Named(string name) => new() { Target = new TypeId("Test." + name) };

    [Fact]
    public void Optional_Body_Case_Is_Nullable_And_Deserialized_Only_When_Present()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 200, BodyTypes = [Named("ItemDto")], IsBodyOptional = true },
            new RestResponse { StatusCode = 404 });

        Assert.Contains("public sealed record Ok(ItemDto? Value) : ItemsGetResult(200);", contents);
        Assert.Contains(
            "200 => new ItemsGetResult.Ok(string.IsNullOrEmpty(__body) ? null : global::System.Text.Json.JsonSerializer.Deserialize<ItemDto>(__body, _json)),",
            contents);
    }

    // ADR 0027 — declared error arms never throw on a body that isn't the declared JSON (#154).

    [Fact]
    public void Declared_Error_Case_Is_Nullable_And_Read_Without_Throwing()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404, Type = Named("ProblemDetails") });

        Assert.Contains("public sealed record NotFound(ProblemDetails? Value) : ItemsGetResult(404);", contents);
        Assert.Contains("404 => new ItemsGetResult.NotFound(TryReadJson<ProblemDetails>(response, __body, _json)),", contents);
        Assert.Contains("private static T? TryReadJson<T>(", contents);
    }

    [Fact]
    public void Success_Case_Next_To_An_Error_Case_Keeps_Its_Required_Value()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404, Type = Named("ProblemDetails") });

        Assert.Contains("public sealed record Ok(ItemDto Value) : ItemsGetResult(200);", contents);
        // A body that has to be there is read from the stream, not kept as text (#297).
        Assert.Contains("        if ((int)response.StatusCode == 200)\n        {\n            if (response.Content.Headers.ContentLength == 0)", contents);
        Assert.Contains("var __value = await global::System.Text.Json.JsonSerializer.DeserializeAsync<ItemDto>(stream, _json, ct).ConfigureAwait(false)", contents);
        Assert.Contains("return global::Test.Generated.ApiResult.Received(new ItemsGetResult.Ok(__value), response, null);", contents);
        Assert.DoesNotContain("200 => new ItemsGetResult.Ok(", contents);
    }

    [Fact]
    public void Declared_Error_Case_With_A_Value_Type_Or_Merged_Body_Is_Read_As_Nullable()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 204 },
            new RestResponse { StatusCode = 400, Type = new PrimitiveRef(PrimitiveKind.Int32) },
            new RestResponse { StatusCode = 409, BodyTypes = [Named("A"), Named("B")] });

        Assert.Contains("public sealed record BadRequest(int? Value) : ItemsGetResult(400);", contents);
        Assert.Contains("400 => new ItemsGetResult.BadRequest(TryReadJson<int?>(response, __body, _json)),", contents);
        Assert.Contains("public sealed record Conflict(global::System.Text.Json.JsonElement? Value) : ItemsGetResult(409);", contents);
        Assert.Contains("409 => new ItemsGetResult.Conflict(TryReadJson<global::System.Text.Json.JsonElement?>(response, __body, _json)),", contents);
    }

    [Fact]
    public void Client_Without_Error_Bodies_Has_No_TryReadJson_Helper()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 200, Type = Named("ItemDto") },
            new RestResponse { StatusCode = 404 });

        Assert.DoesNotContain("TryReadJson", contents);
    }

    [Fact]
    public void Several_Bodies_For_One_Status_Fall_Back_To_JsonElement()
    {
        var contents = EmitItemsGet(
            new RestResponse { StatusCode = 200, BodyTypes = [Named("A"), Named("B")] },
            new RestResponse { StatusCode = 404 });

        Assert.Contains("public sealed record Ok(global::System.Text.Json.JsonElement Value) : ItemsGetResult(200);", contents);
        Assert.Contains("200 => new ItemsGetResult.Ok(ReadJson<global::System.Text.Json.JsonElement>(response, __body, _json)),", contents);
    }

    [Fact]
    public void Single_Optional_Body_Response_Returns_Null_For_An_Empty_Body()
    {
        var contents = EmitItemsGet(new RestResponse { StatusCode = 200, BodyTypes = [Named("ItemDto")], IsBodyOptional = true });

        Assert.Contains("global::System.Threading.Tasks.Task<ItemsGetResult> GetAsync(", contents);
        Assert.Contains("    public ItemDto? EnsureSuccess()", contents);
        Assert.Contains("200 => new ItemsGetResult.Ok(string.IsNullOrEmpty(__body) ? null : global::System.Text.Json.JsonSerializer.Deserialize<ItemDto>(__body, _json)),", contents);
    }

    [Fact]
    public void Multi_Status_Method_Switches_On_StatusCode_Without_EnsureSuccessStatusCode()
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

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("(int)response.StatusCode switch", file.Contents);
        Assert.Contains("if ((int)response.StatusCode == 200)", file.Contents);
        // An error arm without a body reads the text, for the exception of EnsureSuccess() (#297).
        Assert.Contains("404 => new ItemsGetResult.NotFound(),", file.Contents);
        Assert.Contains("_ => new ItemsGetResult.Unexpected((int)response.StatusCode, __body) { Json = ReadUnexpectedJson(response, __body) },", file.Contents);
        Assert.Contains("private static global::System.Text.Json.JsonElement? ReadUnexpectedJson(", file.Contents);
        Assert.DoesNotContain("EnsureSuccessStatusCode", file.Contents);
    }

    [Fact]
    public void Multi_Status_Response_Local_Does_Not_Collide_With_Body_Parameter()
    {
        // A multi-status op WITH a request body has a parameter named `body`; the local that
        // captures the response payload must not redeclare it (CS0136/CS0841).
        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "items",
            Operations = [new RestOperation
            {
                Name = "Create",
                Method = RestMethod.Post,
                Path = "",
                Parameters = [],
                Body = new RestBody { Type = new NamedTypeRef { Target = new TypeId("Test.CreateItemRequest") }, ContentType = "application/json" },
                Responses =
                [
                    new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.ItemDto") }, ContentType = "application/json" },
                    new RestResponse { StatusCode = 404, Type = null, ContentType = null },
                ],
                Filter = FilterMetadata.Empty,
            }],
            Filter = FilterMetadata.Empty,
        };

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("CreateAsync(CreateItemRequest body,", file.Contents);
        Assert.Contains("SerializeToUtf8Bytes(body, _json)", file.Contents);
        Assert.Contains("var __body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);", file.Contents);
        Assert.Contains("DeserializeAsync<ItemDto>(stream, _json, ct)", file.Contents);
        Assert.DoesNotContain("var body = ", file.Contents);
    }

    [Fact]
    public void Patch_Uses_Constructed_HttpMethod_For_Netstandard20()
    {
        // HttpMethod.Patch does not exist on netstandard2.0 (CS0117) — the emitter must
        // construct the method by name instead.
        var resource = new RestResource
        {
            Name = "Items",
            RoutePrefix = "items",
            Operations = [new RestOperation
            {
                Name = "Update",
                Method = RestMethod.Patch,
                Path = "{id}",
                Parameters = [new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true }],
                Body = new RestBody { Type = new NamedTypeRef { Target = new TypeId("Test.UpdateItemRequest") }, ContentType = "application/json" },
                Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.ItemDto") } }],
                Filter = FilterMetadata.Empty,
            }],
            Filter = FilterMetadata.Empty,
        };

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("new global::System.Net.Http.HttpMethod(\"PATCH\")", file.Contents);
        Assert.DoesNotContain("global::System.Net.Http.HttpMethod.Patch", file.Contents);
    }

    [Fact]
    public void Collection_Of_Enum_Query_Param_Encodes_As_Repeated_Keys()
    {
        // A GET /projects/{id}/activity shape (IReadOnlyList<EventCategory>? categories):
        // the fallback previously called ToString() on the collection itself, emitting the CLR
        // type name (?categories=System.Collections.Generic.List`1[...]). ASP.NET Core's default
        // collection binding expects one repeated key per element (?categories=a&categories=b).
        var enumId = new TypeId("Test.EventCategory");
        var enumType = new EnumType
        {
            Id = enumId,
            Name = "EventCategory",
            WireFormat = new StringEnumWireFormat(NamingConvention.CamelCase),
            Members =
            [
                new EnumMember { Name = "Orders", WireName = "orders" },
                new EnumMember { Name = "Moderation", WireName = "moderation" },
            ],
            Filter = FilterMetadata.Empty,
        };
        var resource = new RestResource
        {
            Name = "Activity",
            RoutePrefix = "activity",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter
                        {
                            Name = "categories",
                            Type = new ListTypeRef { Element = new NamedTypeRef { Target = enumId }, Shape = CollectionShape.ReadOnlyList },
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

        var model = BuildModel(resource) with { Types = [enumType] };
        var file = RestClientEmitter.Emit(model, DefaultOptions);

        // One repeated key=value pair per element, null guarded, enum elements ToString()'d
        // (same casing as the single-value path; enums are non-nullable value types, so `?.`
        // would not compile).
        Assert.Contains("if (categories is not null)", file.Contents);
        Assert.Contains("foreach (var __item in categories)", file.Contents);
        Assert.Contains("query.Add(\"categories=\" + global::System.Uri.EscapeDataString(__item.ToString()));", file.Contents);
        // The broken collection-ToString() shape must be gone.
        Assert.DoesNotContain("categories?.ToString()", file.Contents);
    }

    [Fact]
    public void Collection_Of_String_Query_Param_Encodes_As_Repeated_Keys()
    {
        // A GET /me/messages shape (IReadOnlyList<string>? kind).
        var resource = new RestResource
        {
            Name = "Inbox",
            RoutePrefix = "me/messages",
            Operations =
            [
                new RestOperation
                {
                    Name = "List",
                    Method = RestMethod.Get,
                    Path = "",
                    Parameters =
                    [
                        new RestParameter
                        {
                            Name = "kind",
                            Type = new ListTypeRef { Element = new PrimitiveRef(PrimitiveKind.String), Shape = CollectionShape.ReadOnlyList },
                            Location = RestParameterLocation.Query,
                            IsRequired = false,
                            IsNullable = true,
                        },
                    ],
                    Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Test.MessagePage") } }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("if (kind is not null)", file.Contents);
        Assert.Contains("foreach (var __item in kind)", file.Contents);
        Assert.Contains("query.Add(\"kind=\" + global::System.Uri.EscapeDataString(__item));", file.Contents);
        Assert.DoesNotContain("kind?.ToString()", file.Contents);
    }

    [Fact]
    public void StringEnumsEnabled_Emits_JsonStringEnumConverter_Even_When_EnumNaming_IsAsWritten()
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            Rest =
            [
                new RestResource
                {
                    Name = "Things",
                    RoutePrefix = "things",
                    Operations = [],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten, StringEnumsEnabled = true },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten, StringEnumsEnabled = false },
            },
        };

        var file = RestClientEmitter.Emit(model, DefaultOptions);

        Assert.Contains("CreateDefaultJsonOptions", file.Contents);
        Assert.Contains("JsonStringEnumConverter", file.Contents);
    }

    [Fact]
    public void Default_Json_Options_Use_CamelCase_When_Backend_Is_CamelCase()
    {
        // BuildModel already sets both PropertyNaming and DefaultEnumNaming to CamelCase.
        // We need at least one resource so the class body (and helper) is emitted.
        var resource = new RestResource
        {
            Name = "Things",
            RoutePrefix = "things",
            Operations = [],
            Filter = FilterMetadata.Empty,
        };
        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Contains("_json = json ?? CreateDefaultJsonOptions();", file.Contents);
        Assert.Contains("private static global::System.Text.Json.JsonSerializerOptions CreateDefaultJsonOptions()", file.Contents);
        Assert.Contains("global::System.Text.Json.JsonNamingPolicy.CamelCase", file.Contents);
    }

    [Fact]
    public void Default_Json_Options_Skipped_When_Backend_Uses_AsWritten()
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Hubs = [],
            Rest =
            [
                new RestResource
                {
                    Name = "Things",
                    RoutePrefix = "things",
                    Operations = [],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };

        var file = RestClientEmitter.Emit(model, DefaultOptions);

        Assert.DoesNotContain("CreateDefaultJsonOptions", file.Contents);
        Assert.Contains("_json = json ?? new global::System.Text.Json.JsonSerializerOptions();", file.Contents);
    }

    [Fact]
    public void Emits_Obsolete_Attribute_On_Interface_And_Implementation()
    {
        var resource = BuildObsoleteResource(new Obsolescence { Message = "Use ListV2 instead." });

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        // On the interface member and on the class implementation, for both the …Async method
        // and the …Url method (#272), so CS0618 fires wherever either is called.
        Assert.Equal(4, CountOccurrences(file.Contents, "[global::System.Obsolete(\"Use ListV2 instead.\")]"));
        Assert.DoesNotContain("Obsolete(\"Use ListV2 instead.\", ", file.Contents);
    }

    [Fact]
    public void Emits_Obsolete_Error_Flag_And_Escapes_Message()
    {
        var resource = BuildObsoleteResource(new Obsolescence
        {
            Message = "Use \"V2\" \\ now.\nSecond line.",
            IsError = true,
        });

        var file = RestClientEmitter.Emit(BuildModel(resource), DefaultOptions);

        Assert.Equal(4, CountOccurrences(file.Contents,
            "[global::System.Obsolete(\"Use \\\"V2\\\" \\\\ now.\\nSecond line.\", true)]"));
    }

    [Fact]
    public void Emits_Pragma_Suppression_Only_When_Model_Has_Obsolete_Types()
    {
        var resource = BuildObsoleteResource(obsolete: null);
        var obsoleteDto = new RecordType
        {
            Id = new TypeId("Test.OldDto"),
            Name = "OldDto",
            Obsolete = new Obsolescence { Message = "old" },
            Fields = [],
            SourceKind = RecordSourceKind.Record,
            Filter = FilterMetadata.Empty,
        };

        var withObsoleteType = BuildModel(resource) with { Types = [obsoleteDto] };
        var without = BuildModel(resource);

        Assert.Contains("#pragma warning disable CS0612, CS0618, CS0619", RestClientEmitter.Emit(withObsoleteType, DefaultOptions).Contents);
        Assert.DoesNotContain("#pragma warning disable", RestClientEmitter.Emit(without, DefaultOptions).Contents);
    }

    private static RestResource BuildObsoleteResource(Obsolescence? obsolete) => new()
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
                Obsolete = obsolete,
                Filter = FilterMetadata.Empty,
            },
        ],
        Filter = FilterMetadata.Empty,
    };

    private static int CountOccurrences(string haystack, string needle)
        => haystack.Split(needle).Length - 1;
}
