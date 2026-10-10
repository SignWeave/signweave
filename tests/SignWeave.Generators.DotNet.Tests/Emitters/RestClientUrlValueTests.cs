using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #159, #32, ADR 0029: what the REST client writes into a URL, and the names its methods use.
/// These pin the generated text; <c>UrlValueRoundTripTests</c> checks that a server reads it.
/// </summary>
public sealed class RestClientUrlValueTests
{
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
    private const string Escape = "global::System.Uri.EscapeDataString";

    private static readonly TypeId KindId = new("Test.Kind");

    private static string Emit(params RestOperation[] operations)
    {
        var kind = new EnumType
        {
            Id = KindId,
            Name = "Kind",
            Filter = FilterMetadata.Empty,
            WireFormat = new IntegerEnumWireFormat(),
            Members = [new EnumMember { Name = "First", WireName = "First" }],
        };
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [kind],
            Hubs = [],
            Rest = [new RestResource { Name = "Things", RoutePrefix = "things", Operations = operations, Filter = FilterMetadata.Empty }],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.AsWritten, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };
        return RestClientEmitter.Emit(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "Test.Generated", EmitBanner = false }).Contents;
    }

    private static RestOperation Operation(string name, string path, params RestParameter[] parameters)
        => new()
        {
            Name = name,
            Method = RestMethod.Get,
            Path = path,
            Parameters = parameters,
            Responses = [new RestResponse { StatusCode = 204 }],
            Filter = FilterMetadata.Empty,
        };

    private static RestParameter Path(string name, TypeRef type) => new() { Name = name, Type = type, Location = RestParameterLocation.Path, IsRequired = true };

    private static RestParameter Query(string name, TypeRef type, bool required = true) => new() { Name = name, Type = type, Location = RestParameterLocation.Query, IsRequired = required };

    public static TheoryData<PrimitiveKind, string> Texts => new()
    {
        { PrimitiveKind.String, "{0}" },
        { PrimitiveKind.Boolean, "{0}.ToString(" + Invariant + ")" },
        { PrimitiveKind.Int32, "{0}.ToString(" + Invariant + ")" },
        { PrimitiveKind.Decimal, "{0}.ToString(" + Invariant + ")" },
        { PrimitiveKind.Guid, "{0}.ToString()" },
        { PrimitiveKind.DateTime, "{0}.ToString(\"O\", " + Invariant + ")" },
        { PrimitiveKind.DateTimeOffset, "{0}.ToString(\"O\", " + Invariant + ")" },
        { PrimitiveKind.DateOnly, "{0}.ToString(\"yyyy-MM-dd\", " + Invariant + ")" },
        { PrimitiveKind.TimeOnly, "global::System.TimeSpan.FromTicks({0}.Ticks).ToString(\"c\", " + Invariant + ")" },
        { PrimitiveKind.TimeSpan, "{0}.ToString(\"c\", " + Invariant + ")" },
        { PrimitiveKind.Uri, "{0}.OriginalString" },
        { PrimitiveKind.Bytes, "global::System.Convert.ToBase64String({0})" },
        { PrimitiveKind.Object, "(global::System.Convert.ToString({0}, " + Invariant + ") ?? string.Empty)" },
    };

    [Theory]
    [MemberData(nameof(Texts))]
    public void A_Value_Has_One_Text_In_The_Path_In_The_Query_And_In_A_Query_Collection(PrimitiveKind kind, string text)
    {
        var type = new PrimitiveRef(kind);
        var contents = Emit(
            Operation("ByPath", "a/{value}", Path("value", type)),
            Operation("ByQuery", "b", Query("value", type)),
            Operation("ByList", "c", Query("value", new ListTypeRef { Element = type, Shape = CollectionShape.ReadOnlyList })));

        // In the path, a text that could be empty or a dot segment is checked first (ADR 0030).
        var segment = kind is PrimitiveKind.String or PrimitiveKind.Uri or PrimitiveKind.Bytes or PrimitiveKind.Object
            ? $"PathSegment({string.Format(text, "value")}, \"value\")"
            : string.Format(text, "value");
        Assert.Contains($"var __seg_value = {Escape}({segment});", contents);
        Assert.Contains($"query.Add(\"value=\" + {Escape}({string.Format(text, "value")}));", contents);
        Assert.Contains($"query.Add(\"value=\" + {Escape}({string.Format(text, "__item")}));", contents);
    }

    [Fact]
    public void An_Enum_Is_Written_By_Its_Member_Name()
    {
        var kind = new NamedTypeRef { Target = KindId };
        var contents = Emit(Operation("ByPath", "a/{kind}", Path("kind", kind)), Operation("ByQuery", "b", Query("kind", kind)));

        // Not `kind?.ToString()`, which does not compile for a value type (CS0023).
        Assert.Contains($"var __seg_kind = {Escape}(kind.ToString());", contents);
        Assert.Contains($"query.Add(\"kind=\" + {Escape}(kind.ToString()));", contents);
    }

    [Fact]
    public void A_Nullable_Value_Type_Is_Unwrapped_And_A_Nullable_Reference_Type_Is_Not()
    {
        var contents = Emit(Operation(
            "Find",
            "find",
            Query("owner", new PrimitiveRef(PrimitiveKind.Guid), required: false),
            Query("link", new PrimitiveRef(PrimitiveKind.Uri), required: false)));

        Assert.Contains("if (owner is not null)", contents);
        Assert.Contains($"query.Add(\"owner=\" + {Escape}(owner.Value.ToString()));", contents);
        Assert.Contains($"query.Add(\"link=\" + {Escape}(link.OriginalString));", contents);
    }

    [Fact]
    public void A_Byte_Array_Is_One_Base64_Value_Not_A_Value_Per_Byte()
    {
        // The extractor describes byte[] as an array of bytes; model binding reads one string.
        var bytes = new ArrayTypeRef { Element = new PrimitiveRef(PrimitiveKind.Byte) };
        var contents = Emit(Operation("Find", "find", Query("hash", bytes)));

        Assert.Contains($"query.Add(\"hash=\" + {Escape}(global::System.Convert.ToBase64String(hash)));", contents);
        Assert.DoesNotContain("foreach", contents);
    }

    [Fact]
    public void A_Local_Steps_Aside_For_A_Parameter_Of_The_Same_Name()
    {
        var text = new PrimitiveRef(PrimitiveKind.String);
        var contents = Emit(Operation("Search", "search", Query("query", text), Query("url", text), Query("response", text)));

        Assert.Contains("SearchAsync(string query, string url, string response, global::System.Threading.CancellationToken ct = default)", contents);
        Assert.Contains("var __query = new global::System.Collections.Generic.List<string>();", contents);
        Assert.Contains($"__query.Add(\"query=\" + {Escape}(query));", contents);
        Assert.Contains("var __url = __query.Count > 0 ? path + \"?\" + string.Join(\"&\", __query) : path;", contents);
        Assert.Contains("var __response = await _http.GetAsync(__url, ct).ConfigureAwait(false);", contents);
        Assert.Contains("__response.EnsureSuccessStatusCode();", contents);
    }

    [Fact]
    public void The_Cancellation_Token_Steps_Aside_For_A_Parameter_Named_Ct()
    {
        var contents = Emit(Operation("Find", "find", Query("ct", new PrimitiveRef(PrimitiveKind.String))));

        Assert.Contains("FindAsync(string ct, global::System.Threading.CancellationToken __ct = default)", contents);
        Assert.Contains("await _http.GetAsync(url, __ct).ConfigureAwait(false);", contents);
    }

    [Fact]
    public void A_Keyword_Is_Written_With_An_At_Sign_And_Stays_The_Query_Key()
    {
        var contents = Emit(Operation("Find", "find/{class}", Path("class", new PrimitiveRef(PrimitiveKind.String)), Query("event", new PrimitiveRef(PrimitiveKind.Int32))));

        Assert.Contains("FindAsync(string @class, int @event, global::System.Threading.CancellationToken ct = default)", contents);
        Assert.Contains($"var __seg_class = {Escape}(PathSegment(@class, \"class\"));", contents);
        Assert.Contains($"query.Add(\"event=\" + {Escape}(@event.ToString({Invariant})));", contents);
    }

    [Fact]
    public void A_Field_Hidden_By_A_Parameter_Is_Reached_Through_This()
    {
        var text = new PrimitiveRef(PrimitiveKind.String);
        var contents = Emit(Operation("Find", "find", Query("_http", text), Query("_json", text)) with
        {
            Responses = [new RestResponse { StatusCode = 200, Type = text }],
        });

        Assert.Contains("await this._http.GetAsync(url, ct).ConfigureAwait(false);", contents);
        Assert.Contains("(stream, this._json, ct)", contents);
    }

    [Fact]
    public void Nothing_Steps_Aside_For_A_Header_Parameter()
    {
        // A header parameter is not a parameter of the generated method, so its name is free.
        var header = new RestParameter { Name = "ct", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Header, IsRequired = true };
        var contents = Emit(Operation("Find", "find", header, Query("q", new PrimitiveRef(PrimitiveKind.String))));

        Assert.Contains("FindAsync(string q, global::System.Threading.CancellationToken ct = default)", contents);
    }

    [Fact]
    public void Null_For_A_Segment_The_Route_Needs_Is_Refused()
    {
        // The signature admits null for a nullable parameter, but the route does not match
        // without the segment. Null is refused like an empty value (ADR 0030), also for a type
        // whose text is never empty.
        var id = new RestParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String), Location = RestParameterLocation.Path, IsRequired = true, IsNullable = true };
        var owner = new RestParameter { Name = "owner", Type = new PrimitiveRef(PrimitiveKind.Guid), Location = RestParameterLocation.Path, IsRequired = true, IsNullable = true };
        var contents = Emit(Operation("Get", "{owner}/{id}", owner, id));

        Assert.Contains($"var __seg_id = {Escape}(PathSegment(id, \"id\"));", contents);
        Assert.Contains($"var __seg_owner = {Escape}(PathSegment(owner is null ? null : owner.Value.ToString(), \"owner\"));", contents);
    }
}
