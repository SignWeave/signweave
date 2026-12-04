using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #230: where a controller without <c>[ApiController]</c> reads a parameter from that names no
/// source. The first tests pin what ASP.NET Core does; the others hold the generated .NET
/// client to it for <see cref="InlineBackends.PlainBinding"/>.
/// </summary>
public sealed class PlainControllerBindingRoundTripTests
{
    private const string Json = "application/json";
    private const string Form = "application/x-www-form-urlencoded";
    private const string Multipart = "multipart/form-data";

    private static async Task<string> SendAsync(InlineBackend backend, string method, string url, string? content = null, string contentType = Json)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (content is not null && contentType == Multipart)
        {
            // k=v pairs; a value that starts with @ is a file of that name.
            var form = new MultipartFormDataContent();
            foreach (var pair in content.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var (key, value) = (pair[..pair.IndexOf('=')], pair[(pair.IndexOf('=') + 1)..]);
                if (value.StartsWith('@'))
                    form.Add(new ByteArrayContent([1, 2, 3]), key, value[1..]);
                else
                    form.Add(new StringContent(value), key);
            }
            request.Content = form;
        }
        else if (content is not null)
        {
            request.Content = new StringContent(content, System.Text.Encoding.UTF8, contentType);
        }
        using var response = await backend.Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? System.Text.Json.JsonSerializer.Deserialize<string[]>(body)![0] : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    // A JSON body is never read: the object is created, and its members keep their defaults.
    [InlineData("POST", "/api/plain/create", """{"page":7,"text":"a"}""", Json, "Create 0 - - ")]
    [InlineData("PUT", "/api/plain/put/4", """{"page":7}""", Json, "Put 4 0 - - ")]
    [InlineData("PATCH", "/api/plain/patch", """{"page":7}""", Json, "Patch 0 - - ")]
    [InlineData("POST", "/api/plain/rec", """{"id":7}""", Json, "Rec 0 -")]
    // The members are read from the query, on every HTTP method …
    [InlineData("GET", "/api/plain/search?Page=2&Text=a&Sort.Field=name&Tags=x&Tags=y", null, Json, "Search 2 a name x+y")]
    [InlineData("POST", "/api/plain/create?Page=2&Text=a&Sort.Field=name&Tags=x&Tags=y", null, Json, "Create 2 a name x+y")]
    [InlineData("PUT", "/api/plain/put/4?Page=2&Text=a", null, Json, "Put 4 2 a - ")]
    [InlineData("PATCH", "/api/plain/patch?Page=2", null, Json, "Patch 2 - - ")]
    [InlineData("DELETE", "/api/plain/del?Page=2", null, Json, "Delete 2 - - ")]
    [InlineData("POST", "/api/plain/rec?Id=7&Name=n", null, Json, "Rec 7 n")]
    // … also next to a JSON body nobody reads, and behind the parameter's name.
    [InlineData("POST", "/api/plain/create?Page=2", """{"page":7}""", Json, "Create 2 - - ")]
    [InlineData("POST", "/api/plain/create?filter.Page=2&filter.Sort.Field=name", null, Json, "Create 2 - name ")]
    // … and from a form, which is asked before the query.
    [InlineData("POST", "/api/plain/create", "Page=3&Text=f&Sort.Field=name", Form, "Create 3 f name ")]
    [InlineData("POST", "/api/plain/create?Page=2&Text=q", "Page=3", Form, "Create 3 q - ")]
    // An optional parameter is created all the same.
    [InlineData("POST", "/api/plain/opt", null, Json, "Opt 0 - - ")]
    [InlineData("POST", "/api/plain/opt?Page=2", null, Json, "Opt 2 - - ")]
    // A route value with a member's name is that member's value, before the query.
    [InlineData("POST", "/api/plain/item/5?Name=n", null, Json, "Member 5 n")]
    [InlineData("POST", "/api/plain/item/5?Id=7&Name=n", null, Json, "Member 5 n")]
    [InlineData("POST", "/api/plain/item/5?item.Id=7&item.Name=n", null, Json, "Member 7 n")]
    // A route value with the parameter's name is taken for the prefix: only keys behind it are read.
    [InlineData("POST", "/api/plain/named/x?Page=2", null, Json, "Named 0 - - ")]
    [InlineData("POST", "/api/plain/named/x?filter.Page=2", null, Json, "Named 2 - - ")]
    // Two objects read the same keys unless each has its prefix.
    [InlineData("POST", "/api/plain/two?Page=2&Id=7", null, Json, "Two 2 - -  | 7 -")]
    [InlineData("POST", "/api/plain/two?first.Page=2&second.Id=7", null, Json, "Two 2 - -  | 7 -")]
    [InlineData("POST", "/api/plain/mixed?Page=2", null, Json, "Mixed 2 - -  | 2")]
    [InlineData("POST", "/api/plain/mixed?filter.Page=2&page=3", null, Json, "Mixed 2 - -  | 3")]
    // A collection of values is a repeated key, a byte[] one Base64 value.
    [InlineData("POST", "/api/plain/list?names=a&names=b", """["x"]""", Json, "List a+b")]
    [InlineData("GET", "/api/plain/many?ids=1&ids=2", null, Json, "Many 1+2")]
    [InlineData("POST", "/api/plain/bytes?data=AQID", null, Json, "Bytes 3")]
    [InlineData("POST", "/api/plain/bytes", "\"AQID\"", Json, "Bytes null invalid")]
    // A collection of objects and a dictionary need indexed keys; a JSON body is not read.
    [InlineData("POST", "/api/plain/objs", """[{"id":1}]""", Json, "Objs ")]
    [InlineData("POST", "/api/plain/objs?items[0].Id=1&items[1].Id=2", null, Json, "Objs 1+2")]
    [InlineData("POST", "/api/plain/dict", """{"a":1}""", Json, "Dict ")]
    [InlineData("POST", "/api/plain/dict?map[a]=1", null, Json, "Dict a=1")]
    [InlineData("POST", "/api/plain/any", """{"a":1}""", Json, "Any Object")]
    // What is converted from one text is read from the query, not from the body.
    [InlineData("POST", "/api/plain/kind?kind=Two", null, Json, "PostKind Two")]
    [InlineData("POST", "/api/plain/kind", "\"Two\"", Json, "PostKind One")]
    // [FromBody] is read from the body, as everywhere; an object next to it from the query.
    [InlineData("POST", "/api/plain/body", """{"id":7}""", Json, "Body 7")]
    [InlineData("POST", "/api/plain/both/4?Page=2", """{"id":7}""", Json, "Both 4 7 | 2 - - ")]
    public async Task A_Plain_Controller_Reads_An_Object_From_The_Form_The_Route_And_The_Query(string method, string url, string? content, string contentType, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);

        Assert.Equal(answer, await SendAsync(backend, method, url, content, contentType));
    }

    private const string FullPairs =
        "Page=2&Text=a&Sort.Field=name&Sort.Desc=True&Numbers=1&Numbers=2&Kind=Two&Other=One&When=2026-01-02T03:04:05.0000000Z&Day=2026-01-02&Id=6f9619ff-8b86-d011-b42d-00c04fc964ff&Data=AQID&q=s";

    // What the .NET client writes into a form: an enum by number, as for every value of a form.
    private static readonly string FormPairs = FullPairs.Replace("Kind=Two&Other=One", "Kind=1&Other=0", StringComparison.Ordinal);

    private const string FullShown = "2 a name/True 1+2 Two One 2026-01-02T03:04:05.0000000Z 2026-01-02 6f9619ff-8b86-d011-b42d-00c04fc964ff 010203 s";

    [Theory]
    // Every kind of member is read from a form as it is read from the query, under the same keys:
    // a nested member, a collection of values, an enum, dates, a Guid, a byte[], an explicit name.
    [InlineData("GET", "/api/plain/full?" + FullPairs, null, Json, "GetFull " + FullShown)]
    [InlineData("POST", "/api/plain/full", FullPairs, Multipart, "PostFull " + FullShown)]
    [InlineData("POST", "/api/plain/full", FullPairs, Form, "PostFull " + FullShown)]
    // A member that is left out keeps its default; a form without any part is a form.
    [InlineData("POST", "/api/plain/full", "Page=2", Multipart, "PostFull 2 - -/-  One - 0001-01-01T00:00:00.0000000 - - - -")]
    // A multipart form without any part is refused: the parameter is null. No body at all is read as no key.
    [InlineData("POST", "/api/plain/full", "", Multipart, "PostFull null invalid")]
    [InlineData("POST", "/api/plain/full", null, Json, "PostFull 0 - -/-  One - 0001-01-01T00:00:00.0000000 - - - -")]
    // Next to a file, in the same form.
    [InlineData("PUT", "/api/plain/upload", "file=@a.bin&" + FullPairs, Multipart, "Upload a.bin:3 " + FullShown)]
    // What the URL should not carry.
    [InlineData("POST", "/api/plain/login", "Email=a@b.c&Password=secret", Multipart, "Login a@b.c secret")]
    // The form is asked before the route: a route value with a member's name does not win …
    [InlineData("POST", "/api/plain/item/5", "Id=7&Name=n", Multipart, "Member 7 n")]
    [InlineData("POST", "/api/plain/audit", "Action=deleted&Controller=users&Note=n", Multipart, "PostAudit deleted users n")]
    // … but a route value with the parameter's name is still taken for the prefix.
    [InlineData("POST", "/api/plain/named/x", "Page=2", Multipart, "Named 0 - - ")]
    [InlineData("POST", "/api/plain/named/x", "filter.Page=2", Multipart, "Named 2 - - ")]
    // A plain parameter reads the form too: its key is the object's, unless the object has its prefix.
    [InlineData("POST", "/api/plain/mixed?page=3", "Page=2", Multipart, "Mixed 2 - -  | 2")]
    [InlineData("POST", "/api/plain/mixed?page=3", "filter.Page=2", Multipart, "Mixed 2 - -  | 3")]
    public async Task A_Form_Is_Bound_Like_The_Query_And_Before_The_Route(string method, string url, string? content, string contentType, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);

        Assert.Equal(answer, await SendAsync(backend, method, url, content, contentType));
    }

    [Theory]
    // The route values every action has, "action" and "controller", are read before the query …
    [InlineData("GET", "/api/plain/audit?Action=deleted&Controller=users&Note=n", null, "Audit Audit Plain n")]
    // … unless the keys are behind the parameter's name.
    [InlineData("GET", "/api/plain/audit?entry.Action=deleted&entry.Controller=users&entry.Note=n", null, "Audit deleted users n")]
    // [Bind(Prefix)] names the prefix, and nothing is read without it.
    [InlineData("GET", "/api/plain/bound?Page=2", null, "Bound 0 - - ")]
    [InlineData("GET", "/api/plain/bound?p.Page=2&p.Sort.Field=name", null, "Bound 2 - name ")]
    // [Bind("…")] names the members that are bound; the others keep their defaults.
    [InlineData("GET", "/api/plain/some?Page=2&Text=a&Sort.Field=name&Tags=x", null, "Some 2 a - ")]
    [InlineData("POST", "/api/plain/some", "Page=2&Text=a&Sort.Field=name&Tags=x", "PostSome 2 a - ")]
    // An attribute that implements IApiBehaviorMetadata makes the framework infer the body.
    [InlineData("POST", "/api/behaved/create", """{"page":7,"text":"a"}""", "Behaved 7 a")]
    [InlineData("POST", "/api/behaved/create?Page=2", null, "415")]
    // A controller without a route attribute is reached by the conventional route, not at "/" …
    [InlineData("POST", "/Home/Edit?Id=7", null, "Edit 7")]
    [InlineData("POST", "/?Id=7", null, "Index")]
    [InlineData("GET", "/Home/Index", null, "Index")]
    // … but for an action with a template of its own, also an empty one.
    [InlineData("GET", "/", null, "Root")]
    public async Task Route_Values_Bind_Attributes_And_Routing_Decide_What_Is_Read(string method, string url, string? content, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);

        Assert.Equal(answer, await SendAsync(backend, method, url, content, content?.StartsWith('{') == false ? Multipart : Json));
    }

    [Fact]
    public async Task ApiExplorer_Names_No_Body_But_For_FromBody()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        var sources = backend.Describe(InlineBackend.Sources);

        // The controller whose attribute implements IApiBehaviorMetadata has an inferred body.
        Assert.Equal(["POST api/behaved/create filter:Body", "POST api/plain/body item:Body", "POST api/plain/both/{id} id:Path item:Body Page:ModelBinding Text:ModelBinding Sort.Field:ModelBinding Sort.Desc:ModelBinding Tags:ModelBinding"],
            sources.Where(s => s.Contains(":Body", StringComparison.Ordinal)));
        Assert.Contains("POST api/plain/create Page:ModelBinding Text:ModelBinding Sort.Field:ModelBinding Sort.Desc:ModelBinding Tags:ModelBinding", sources);
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.PlainBinding));

    [Fact]
    public void No_Parameter_Is_A_Body_Without_FromBody()
    {
        var client = Client.Value;

        Assert.Equal(["filter"], client.Parameters("PlainClient", "SearchAsync"));
        Assert.Equal(["filter"], client.Parameters("PlainClient", "CreateAsync"));
        Assert.Equal(["id", "filter"], client.Parameters("PlainClient", "PutAsync"));
        Assert.Equal(["[filter]"], client.Parameters("PlainClient", "OptAsync"));
        Assert.Equal(["item"], client.Parameters("PlainClient", "MemberAsync"));
        Assert.Equal(["names"], client.Parameters("PlainClient", "ListAsync"));
        Assert.Equal(["data"], client.Parameters("PlainClient", "BytesAsync"));
        Assert.Equal(["kind"], client.Parameters("PlainClient", "PostKindAsync"));
        Assert.Equal(["body"], client.Parameters("PlainClient", "BodyAsync"));
        Assert.Equal(["id", "filter", "body"], client.Parameters("PlainClient", "BothAsync"));
        // What a query cannot carry is left out.
        Assert.Equal([], client.Parameters("PlainClient", "ObjsAsync"));
        // A dictionary of values is sent from the query, which binds it (#290).
        Assert.Equal(["map"], client.Parameters("PlainClient", "DictAsync"));
        Assert.Equal([], client.Parameters("PlainClient", "AnyAsync"));
    }

    [Fact]
    public void What_Is_Left_Out_Is_Reported_With_The_Attributes_That_Change_It()
    {
        var warnings = Client.Value.Diagnostics.Where(d => d.Code == "SW2030").OrderBy(d => d.Subject, StringComparer.Ordinal).ToList();

        Assert.Equal(["Plain.Any", "Plain.Objs"], warnings.Select(d => d.Subject));
        Assert.All(warnings, d => Assert.Contains("[FromBody]", d.Message, StringComparison.Ordinal));
        Assert.All(warnings, d => Assert.Contains("[ApiController]", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_Client_Sends_An_Object_In_A_Form_Where_The_Method_Has_A_Body_And_In_The_Query_Elsewhere()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        var client = Client.Value;
        var filter = client.Create("Filter", 2, "a", client.Create("Sort", "name", false), new List<string> { "x", "y" });
        var item = client.Create("Item", 7, "n");
        var two = Enum.Parse(client.Type("Kind"), "Two");
        Task<string> Call(string method, params object?[] arguments) => client.CallAsync(backend, "PlainClient", method, arguments);
        const string Members = "Page=2&Text=a&Sort.Field=name&Sort.Desc=False&Tags=x&Tags=y";
        var prefixed = string.Join("&", Members.Split('&').Select(pair => "filter." + pair));

        // No body on GET and DELETE: the query.
        Assert.Equal($"GET /api/plain/search?{Members} → Search 2 a name x+y", await Call("SearchAsync", filter));
        Assert.Equal($"DELETE /api/plain/del?{Members} → Delete 2 a name x+y", await Call("DeleteAsync", filter));
        // POST, PUT and PATCH: a form, with the keys of the query.
        Assert.Equal($"POST /api/plain/create {{{Members}}} → Create 2 a name x+y", await Call("CreateAsync", filter));
        Assert.Equal($"PUT /api/plain/put/4 {{{Members}}} → Put 4 2 a name x+y", await Call("PutAsync", 4, filter));
        Assert.Equal($"PATCH /api/plain/patch {{{Members}}} → Patch 2 a name x+y", await Call("PatchAsync", filter));
        Assert.Equal("POST /api/plain/rec {Id=7&Name=n} → Rec 7 n", await Call("RecAsync", item));
        Assert.Equal("POST /api/plain/login {Email=a@b.c&Password=secret} → Login a@b.c secret", await Call("LoginAsync", client.Create("LoginModel", "a@b.c", "secret")));
        // Without a value there is no form: an empty multipart form would be refused.
        Assert.Equal("POST /api/plain/opt → Opt 0 - - ", await Call("OptAsync", [null]));

        // The form is read before the route, so a route value of a member's name needs no prefix …
        Assert.Equal("POST /api/plain/item/%7Bid%7D {Id=7&Name=n} → Member 7 n", await Call("MemberAsync", item));
        // … but one of the parameter's name is taken for the prefix.
        Assert.Equal($"POST /api/plain/named/%7Bfilter%7D {{{prefixed}}} → Named 2 a name x+y", await Call("NamedAsync", filter));

        Assert.Equal($"POST /api/plain/two {{{Members}&Id=7&Name=n}} → Two 2 a name x+y | 7 n", await Call("TwoAsync", filter, item));
        Assert.Equal($"POST /api/plain/mixed?page=3 {{{prefixed}}} → Mixed 2 a name x+y | 3", await Call("MixedAsync", filter, 3));

        Assert.Equal("POST /api/plain/list?names=a&names=b → List a+b", await Call("ListAsync", new List<string> { "a", "b" }));
        Assert.Equal("GET /api/plain/many?ids=1&ids=2 → Many 1+2", await Call("ManyAsync", new[] { 1, 2 }));
        Assert.Equal("POST /api/plain/bytes?data=AQID → Bytes 3", await Call("BytesAsync", new byte[] { 1, 2, 3 }));
        Assert.Equal("POST /api/plain/kind?kind=Two → PostKind Two", await Call("PostKindAsync", two));
        Assert.Equal("POST /api/plain/body → Body 7", await Call("BodyAsync", item));
        // A JSON body and a form cannot both be the body: next to [FromBody] the object stays in the query.
        Assert.Equal($"POST /api/plain/both/4?{Members} → Both 4 7 | 2 a name x+y", await Call("BothAsync", 4, filter, item));

        // Nothing is sent for what was left out; the action gets what it gets without it.
        Assert.Equal("POST /api/plain/objs → Objs ", await Call("ObjsAsync"));
    }

    [Fact]
    public async Task Every_Kind_Of_Member_Arrives_From_The_Form_As_From_The_Query()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        var client = Client.Value;
        var kind = client.Type("Kind");
        var full = client.Create(
            "Full", 2, "a", client.Create("Sort", "name", true), new List<int> { 1, 2 }, Enum.Parse(kind, "Two"), Enum.Parse(kind, "One"),
            new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), new DateOnly(2026, 1, 2), Guid.Parse("6f9619ff-8b86-d011-b42d-00c04fc964ff"), new byte[] { 1, 2, 3 }, "s");
        Task<string> Call(string method, params object?[] arguments) => client.CallAsync(backend, "PlainClient", method, arguments);

        Assert.Equal($"GET /api/plain/full?{FullPairs.Replace(":", "%3A", StringComparison.Ordinal)} → GetFull {FullShown}", await Call("GetFullAsync", full));
        Assert.Equal($"POST /api/plain/full {{{FormPairs}}} → PostFull {FullShown}", await Call("PostFullAsync", full));

        // Next to a file: one form.
        using var stream = new MemoryStream([1, 2, 3]);
        var upload = client.Create("PlainUploadForm", Activator.CreateInstance(client.Type("FileUpload"), stream, "a.bin", null));
        Assert.Equal(["full", "form"], client.Parameters("PlainClient", "UploadAsync"));
        Assert.Equal($"PUT /api/plain/upload {{file=@a.bin&{FormPairs}}} → Upload a.bin:3 {FullShown}", await Call("UploadAsync", full, upload));
    }

    [Fact]
    public async Task Route_Values_And_Bind_Attributes_Decide_The_Keys()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        var client = Client.Value;
        var filter = client.Create("Filter", 2, "a", client.Create("Sort", "name", false), new List<string> { "x", "y" });
        var entry = client.Create("AuditEntry", "deleted", "users", "n");
        Task<string> Call(string method, params object?[] arguments) => client.CallAsync(backend, "PlainClient", method, arguments);

        // "action" and "controller" are route values of every action, and the route is read before the query.
        Assert.Equal(
            "GET /api/plain/audit?entry.Action=deleted&entry.Controller=users&entry.Note=n → Audit deleted users n",
            await Call("AuditAsync", entry));
        Assert.Equal("POST /api/plain/audit {Action=deleted&Controller=users&Note=n} → PostAudit deleted users n", await Call("PostAuditAsync", entry));

        // [Bind(Prefix = "p")] is the prefix.
        Assert.Equal(
            "GET /api/plain/bound?p.Page=2&p.Text=a&p.Sort.Field=name&p.Sort.Desc=False&p.Tags=x&p.Tags=y → Bound 2 a name x+y",
            await Call("BoundAsync", filter));
        // [Bind("Page", "Text")]: the other members are not read, so they are not sent.
        Assert.Equal("GET /api/plain/some?Page=2&Text=a → Some 2 a - ", await Call("SomeAsync", filter));
        Assert.Equal("POST /api/plain/some {Page=2&Text=a} → PostSome 2 a - ", await Call("PostSomeAsync", filter));
    }

    [Fact]
    public async Task An_Attribute_That_Implements_IApiBehaviorMetadata_Is_An_ApiController()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);
        var client = Client.Value;

        Assert.Equal(["body"], client.Parameters("BehavedClient", "CreateAsync"));
        Assert.Equal(
            "POST /api/behaved/create → Behaved 2 a",
            await client.CallAsync(backend, "BehavedClient", "CreateAsync", client.Create("Filter", 2, "a", null, null)));
    }

    [Fact]
    public void An_Action_Only_The_Conventional_Route_Reaches_Is_Left_Out_And_Reported()
    {
        var client = Client.Value;

        // The action with a template of its own is an attribute route, also at "".
        Assert.Equal(["RootAsync"], client.Methods("HomeClient"));
        var warning = Assert.Single(client.Diagnostics, d => d.Code == "SW2031");
        Assert.Equal("Home.Edit", warning.Subject);
        Assert.Contains("conventional rout", warning.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// ADR 0035: the automatic 400 of model validation is an <c>[ApiController]</c> behaviour. A
    /// plain controller answers no 400 by itself, so none of its operations gets the arm,
    /// whatever its parameters are: an object in a form, a query object, a file.
    /// </summary>
    [Fact]
    public async Task Only_The_Controller_With_Api_Behaviour_Gets_The_Validation_Arm()
    {
        var client = InlineDotNetClient.Generate(InlineBackends.PlainBinding, validationArm: true);
        await using var backend = await InlineBackend.HostAsync(InlineBackends.PlainBinding);

        // The framework: a plain controller runs the action with an invalid model state …
        Assert.Equal("Create 0 - -  invalid", await SendAsync(backend, "POST", "/api/plain/create", "Page=x", Multipart));
        Assert.Equal("Search 0 - -  invalid", await SendAsync(backend, "GET", "/api/plain/search?Page=x"));
        // … and one with the API behaviour answers 400 before it.
        Assert.Equal("400", await SendAsync(backend, "POST", "/api/behaved/create", """{"page":"x"}"""));

        string Returns(string type, string method) => client.Type(type).GetMethod(method)!.ReturnType.GetGenericArguments()[0].Name;
        foreach (var method in new[] { "CreateAsync", "SearchAsync", "PutAsync", "UploadAsync", "LoginAsync", "PostFullAsync", "BothAsync", "PostKindAsync" })
        {
            var result = client.Type(Returns("PlainClient", method));
            Assert.DoesNotContain("BadRequest", result.GetNestedTypes().Select(t => t.Name));
            Assert.Equal(typeof(string[]), result.GetMethod("EnsureSuccess")!.ReturnType);
        }
        Assert.Equal("BehavedCreateResult", Returns("BehavedClient", "CreateAsync"));
        Assert.Contains("BadRequest", client.Type("BehavedCreateResult").GetNestedTypes().Select(t => t.Name));
    }
}
