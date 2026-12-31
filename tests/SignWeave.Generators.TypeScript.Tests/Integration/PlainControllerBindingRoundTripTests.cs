using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #230: the generated TypeScript client sends a parameter that names no source where a
/// controller without <c>[ApiController]</c> reads it: an object member by member, in a form
/// on <c>POST</c>, <c>PUT</c> and <c>PATCH</c> and in the query elsewhere, and never as a JSON
/// body. The backend is <see cref="InlineBackends.PlainBinding"/>; what the framework does is
/// pinned by the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class PlainControllerBindingRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.PlainBinding)));

    private const string Script = """
        import { createBehavedClient, createHomeClient, createPlainClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { Kind } from "./schema";
        import type { Full } from "./schema";

        async function main(): Promise<void> {
            const plain = createPlainClient(adapter);
            const filter = { page: 2, text: "a", sort: { field: "name", desc: false }, tags: ["x", "y"] };
            const full: Full = {
                page: 2, text: "a", sort: { field: "name", desc: true }, numbers: [1, 2], kind: Kind.Two, other: Kind.One,
                when: "2026-01-02T03:04:05.0000000Z", day: "2026-01-02", id: "6f9619ff-8b86-d011-b42d-00c04fc964ff", data: "AQID", search: "s",
            };
            const entry = { action: "deleted", controller: "users", note: "n" };
            await plain.search(filter);
            await plain.delete(filter);
            await plain.create(filter);
            await plain.put(4, filter);
            await plain.patch(filter);
            await plain.login({ email: "a@b.c", password: "secret" });
            await plain.opt();
            await plain.opt({ page: 0, text: null, sort: null, tags: null });
            await plain.member({ id: 7, name: "n" });
            await plain.named(filter);
            await plain.mixed(filter, { page: 3 });
            await plain.getFull(full);
            await plain.postFull(full);
            await plain.audit(entry);
            await plain.postAudit(entry);
            await plain.bound(filter);
            await plain.some(filter);
            await plain.postSome(filter);
            await plain.list({ names: ["a", "b"] });
            await plain.bytes({ data: "AQID" });
            await plain.postKind({ kind: Kind.Two });
            await plain.body({ id: 7 });
            await plain.both(4, filter, { id: 7 });
            await plain.objs();
            await createBehavedClient(adapter).create(filter);
            await createHomeClient(adapter).root();
            await plain.upload(full, { file: new File(["abc"], "a.bin") });
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task The_Client_Sends_An_Object_In_A_Form_Where_The_Method_Has_A_Body_And_In_The_Query_Elsewhere()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        const string Members = "Page=2&Text=a&Sort.Field=name&Sort.Desc=false&Tags=x&Tags=y";
        const string Full = "Page=2&Text=a&Sort.Field=name&Sort.Desc=true&Numbers=1&Numbers=2&Kind=1&Other=0&When=2026-01-02T03:04:05.0000000Z&Day=2026-01-02&Id=6f9619ff-8b86-d011-b42d-00c04fc964ff&Data=AQID&q=s";
        const string FullShown = "2 a name/True 1+2 Two One 2026-01-02T03:04:05.0000000Z 2026-01-02 6f9619ff-8b86-d011-b42d-00c04fc964ff 010203 s";
        var prefixed = string.Join("&", Members.Split('&').Select(pair => "filter." + pair));

        var answers = new List<string>();
        foreach (var request in requests.SkipLast(1))
        {
            var form = request.Form.Count == 0 ? "" : " {" + string.Join("&", request.Form.Select(pair => pair.Key + "=" + pair.Value)) + "}";
            var answer = request.Form.Count == 0
                ? await backend.SendAsync(request.Method, request.Url, request.Body)
                : "200 [\"" + string.Join("\",\"", await request.SendAsync(backend.Http)) + "\"]";
            answers.Add($"{request.Method} {request.Url}{form}{(request.Body is null ? "" : " " + request.Body)} → {answer}");
        }

        Assert.Equal(
            [
                // No body on GET and DELETE: the query.
                $"GET /api/plain/search?{Members} → 200 [\"Search 2 a name x+y\"]",
                $"DELETE /api/plain/del?{Members} → 200 [\"Delete 2 a name x+y\"]",
                // POST, PUT and PATCH: a form, with the keys of the query.
                $"POST /api/plain/create {{{Members}}} → 200 [\"Create 2 a name x+y\"]",
                $"PUT /api/plain/put/4 {{{Members}}} → 200 [\"Put 4 2 a name x+y\"]",
                $"PATCH /api/plain/patch {{{Members}}} → 200 [\"Patch 2 a name x+y\"]",
                "POST /api/plain/login {Email=a@b.c&Password=secret} → 200 [\"Login a@b.c secret\"]",
                // Without a value there is no form: an empty multipart form would be refused.
                "POST /api/plain/opt → 200 [\"Opt 0 - - \"]",
                "POST /api/plain/opt {Page=0} → 200 [\"Opt 0 - - \"]",
                // The form is read before the route; a route value of the parameter's name is the prefix.
                "POST /api/plain/item/%7Bid%7D {Id=7&Name=n} → 200 [\"Member 7 n\"]",
                $"POST /api/plain/named/%7Bfilter%7D {{{prefixed}}} → 200 [\"Named 2 a name x+y\"]",
                $"POST /api/plain/mixed?page=3 {{{prefixed}}} → 200 [\"Mixed 2 a name x+y | 3\"]",
                // Every kind of member, from the query and from the form.
                $"GET /api/plain/full?{Full.Replace(":", "%3A", StringComparison.Ordinal)} → 200 [\"GetFull {FullShown}\"]",
                $"POST /api/plain/full {{{Full}}} → 200 [\"PostFull {FullShown}\"]",
                // "action" and "controller" are route values of every action, read before the query.
                "GET /api/plain/audit?entry.Action=deleted&entry.Controller=users&entry.Note=n → 200 [\"Audit deleted users n\"]",
                "POST /api/plain/audit {Action=deleted&Controller=users&Note=n} → 200 [\"PostAudit deleted users n\"]",
                // [Bind]: the prefix, and the members that are bound.
                $"GET /api/plain/bound?{string.Join("&", Members.Split('&').Select(pair => "p." + pair))} → 200 [\"Bound 2 a name x+y\"]",
                "GET /api/plain/some?Page=2&Text=a → 200 [\"Some 2 a - \"]",
                "POST /api/plain/some {Page=2&Text=a} → 200 [\"PostSome 2 a - \"]",
                "POST /api/plain/list?names=a&names=b → 200 [\"List a+b\"]",
                "POST /api/plain/bytes?data=AQID → 200 [\"Bytes 3\"]",
                "POST /api/plain/kind?kind=1 → 200 [\"PostKind Two\"]",
                "POST /api/plain/body {\"id\":7} → 200 [\"Body 7\"]",
                // Next to [FromBody] the object stays in the query.
                $"POST /api/plain/both/4?{Members} {{\"id\":7}} → 200 [\"Both 4 7 | 2 a name x+y\"]",
                // What neither a query nor a form carries is no parameter.
                "POST /api/plain/objs → 200 [\"Objs \"]",
                // An attribute that implements IApiBehaviorMetadata: the body, as under [ApiController].
                "POST /api/behaved/create {\"page\":2,\"text\":\"a\",\"sort\":{\"field\":\"name\",\"desc\":false},\"tags\":[\"x\",\"y\"]} → 200 [\"Behaved 2 a\"]",
                "GET / → 200 [\"Root\"]",
            ],
            answers);

        // Next to a file: the members are fields of the same form.
        var upload = requests[^1];
        Assert.Equal("PUT /api/plain/upload", $"{upload.Method} {upload.Url}");
        Assert.Equal("file=[object File]&" + Full, string.Join("&", upload.Form.Select(pair => pair.Key + "=" + pair.Value)));
    }

    [Fact]
    public void An_Action_Only_The_Conventional_Route_Reaches_Has_No_Method()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains("root(", client);
        Assert.DoesNotContain("edit(", client);
        Assert.DoesNotContain("index(", client);
    }

    /// <summary>The form is built without anything a consumer's project may not have: no iteration over a FormData (DOM.Iterable).</summary>
    [TypeScriptFact]
    public void The_Whole_Output_Type_Checks_Without_Dom_Iterable()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)), """{ "lib": ["ES2022", "DOM"] }""");
}
