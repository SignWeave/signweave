using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #242: a parameter or member the server requires is required in the generated TypeScript
/// client, whatever its C# default. The backend is <see cref="InlineBackends.Required"/>; what
/// the framework refuses is pinned by <c>RequiredValueBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RequiredValueRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.Required)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    [Theory]
    [InlineData("NeedBindParams", "page: number;", "bind(params: NeedBindParams, options?: RequestOptions)")]
    [InlineData("NeedBindTextParams", "q: string;", "bindText(params: NeedBindTextParams, options?: RequestOptions)")]
    [InlineData("NeedReqIntParams", "page: number;", "reqInt(params: NeedReqIntParams, options?: RequestOptions)")]
    [InlineData("NeedReqNullableParams", "page: number;", "reqNullable(params: NeedReqNullableParams, options?: RequestOptions)")]
    [InlineData("NeedReqTextParams", "q: string;", "reqText(params: NeedReqTextParams, options?: RequestOptions)")]
    [InlineData("NeedReqTextNullableParams", "q: string;", "reqTextNullable(params: NeedReqTextNullableParams, options?: RequestOptions)")]
    [InlineData("NeedHeaderParams", "n: number;", "header(params: NeedHeaderParams, options?: RequestOptions)")]
    // Neither attribute: the default makes it optional, also under another validation attribute.
    [InlineData("NeedTextParams", "q?: string | undefined;", "text(params?: NeedTextParams, options?: RequestOptions)")]
    [InlineData("NeedIntParams", "page?: number | undefined;", "int(params?: NeedIntParams, options?: RequestOptions)")]
    [InlineData("NeedRangedParams", "page?: number | undefined;", "ranged(params?: NeedRangedParams, options?: RequestOptions)")]
    // A plain controller's parameter is required alike.
    [InlineData("PlainNeedBindParams", "page: number;", "bind(params: PlainNeedBindParams, options?: RequestOptions)")]
    public void A_Value_The_Server_Requires_Is_No_Optional_Member_And_Makes_The_Object_Required(string type, string member, string signature)
    {
        Assert.Contains($"export interface {type} {{\n    {member}\n}}\n", File("rest-client.ts"));
        Assert.Contains("    " + signature, File("rest-client.ts"));
    }

    [Fact]
    public void A_Route_Value_Is_A_Parameter_Of_Its_Own()
        => Assert.Contains("route(page: number, options?: RequestOptions)", File("rest-client.ts"));

    [Theory]
    // [BindRequired]: required whatever the initializer.
    [InlineData("export interface Filter {", "    Page: number;")]
    // Explicitly required: null is not a value a caller can pass.
    [InlineData("export interface Filter {", "    Tag: string;")]
    [InlineData("export interface Filter {", "    Limit: number;")]
    [InlineData("export interface Filter {", "    Depth: number;")]
    [InlineData("export interface Filter {", "    Note: string;")]
    [InlineData("export interface Filter {", "    Plain?: string | undefined;")]
    // The binder asks a record's constructor parameter, not its property.
    [InlineData("export interface Rec {", "    A: number;")]
    [InlineData("export interface Rec {", "    B?: number | undefined;")]
    [InlineData("export interface Rec {", "    D?: number | null | undefined;")]
    // [BindRequired] on the class.
    [InlineData("export interface Whole {", "    A: number;")]
    [InlineData("export interface DerivedQ {", "    B: number;")]
    [InlineData("export interface DerivedQ {", "    A: number;")]
    [InlineData("export interface BaseQ {", "    A: number;")]
    [InlineData("export interface RecCls {", "    A?: number | undefined;")]
    [InlineData("export interface RecCls {", "    Extra: number;")]
    // [BindRequired] means nothing in a JSON body, and [Required] there keeps the type.
    [InlineData("export interface Body {", "    A?: number;")]
    [InlineData("export interface Body {", "    B: number | null;")]
    public void A_Member_The_Server_Requires_Is_No_Optional_Field(string type, string field)
    {
        var schema = File("schema.ts");
        var declaration = schema[schema.IndexOf(type, StringComparison.Ordinal)..];

        Assert.Contains(field, declaration[..declaration.IndexOf("\n}", StringComparison.Ordinal)]);
    }

    [Theory]
    // A member that is never bound is no member of a type that is only ever bound.
    [InlineData("export interface Whole {", "    B")]
    [InlineData("export interface Never {", "    A")]
    [InlineData("export interface RecNever {", "    A")]
    public void A_Member_That_Is_Never_Bound_Is_No_Field(string type, string field)
    {
        var schema = File("schema.ts");
        var declaration = schema[schema.IndexOf(type, StringComparison.Ordinal)..];

        Assert.DoesNotContain(field, declaration[..declaration.IndexOf("\n}", StringComparison.Ordinal)]);
    }

    [Fact]
    public void A_Form_Member_The_Server_Requires_Is_No_Optional_Key_And_Not_Nullable()
        => Assert.Contains("form(form: { count: number; title: string; copies?: number | undefined }, options?: RequestOptions)", File("rest-client.ts"));

    private const string Script = """
        import { createNeedClient } from "./rest-client";
        import { adapter } from "./recorder";

        async function main(): Promise<void> {
            const need = createNeedClient(adapter);
            await need.bind({ page: 2 });
            await need.reqInt({ page: 2 });
            await need.reqNullable({ page: 2 });
            await need.reqText({ q: "a" });
            await need.header({ n: 2 });
            await need.route(3);
            await need.int();
            await need.filtered({ Tag: "t", Size: 6, Limit: 7, Depth: 8, Text: "y", Note: "n", Page: 5 });
            await need.recorded({ A: 5 });
            await need.wholly({ A: 5 });
            // @ts-expect-error The server refuses a request without the page.
            void (() => need.bind());
            // @ts-expect-error The same with an object that leaves it out.
            void (() => need.bind({}));
            // @ts-expect-error A member with [BindRequired] has to be given.
            void (() => need.recorded({}));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_What_The_Server_Asks_For()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        var answers = new List<string>();
        foreach (var request in requests)
            answers.Add($"{request.Method} {request.Url} [{request.HeaderText}] → {await backend.SendAsync(request.Method, request.Url, request.Body, request.Headers)}");

        Assert.Equal(
            [
                "GET /api/r/bind?page=2 [] → 200 [\"Bind 2\"]",
                "GET /api/r/req-int?page=2 [] → 200 [\"ReqInt 2\"]",
                "GET /api/r/req-nullable?page=2 [] → 200 [\"ReqNullable 2\"]",
                "GET /api/r/req-text?q=a [] → 200 [\"ReqText a\"]",
                "GET /api/r/header [n: 2] → 200 [\"Header 2\"]",
                "GET /api/r/route/3 [] → 200 [\"Route 3\"]",
                "GET /api/r/int [] → 200 [\"Int 1\"]",
                "GET /api/r/filter?Tag=t&Size=6&Limit=7&Depth=8&Text=y&Note=n&Page=5 [] → 200 [\"Filtered 5 t 6 7 8 y n p\"]",
                "GET /api/r/rec?A=5 [] → 200 [\"Recorded 5 2 3 4\"]",
                "GET /api/r/whole?A=5 [] → 200 [\"Wholly 5 2\"]",
            ],
            answers);
    }
}
