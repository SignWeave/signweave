using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #275: what model binding does with a collection whose key a query or a form does not have,
/// for arrays, lists, sets and <c>IEnumerable&lt;T&gt;</c>, with and without an initializer and
/// a nullable annotation: as a member of a query object, as a member of a form and as a
/// <c>[FromQuery]</c> parameter. An empty collection has no representation in a query or a form:
/// no key is all a client can send for it. Asked of a hosted backend under <c>[ApiController]</c>.
/// </summary>
public sealed class CollectionBindingTests
{
    /// <summary>The collection member <c>X</c> of each type, as it is declared; <c>Y</c> is always sent.</summary>
    internal static readonly (string Name, string Type, string Initializer)[] Members =
    [
        ("Array", "int[]", ""),
        ("ArrayEmpty", "int[]", " = [];"),
        ("ArrayNullable", "int[]?", ""),
        ("List", "List<int>", ""),
        ("ListEmpty", "List<int>", " = [];"),
        ("ListNullable", "List<int>?", ""),
        ("Set", "HashSet<int>", ""),
        ("SetEmpty", "HashSet<int>", " = [];"),
        ("SetNullable", "HashSet<int>?", ""),
        ("Sequence", "IEnumerable<int>", ""),
        ("SequenceEmpty", "IEnumerable<int>", " = [];"),
        ("SequenceNullable", "IEnumerable<int>?", ""),
    ];

    /// <summary>
    /// The collection member <c>X</c> with the attributes and modifiers that ask for a value, and
    /// without nullable annotations; each type as it is declared.
    /// </summary>
    internal static readonly (string Name, string Declaration)[] Demanded =
    [
        ("RequiredWithInitializer", "public class RequiredWithInitializer { [Required] public List<int> X { get; set; } = []; public int Y { get; set; } }"),
        ("RequiredWithout", "public class RequiredWithout { [Required] public List<int> X { get; set; } public int Y { get; set; } }"),
        ("ModifierWithInitializer", "public class ModifierWithInitializer { public required List<int> X { get; set; } = []; public int Y { get; set; } }"),
        ("ModifierWithout", "public class ModifierWithout { public required List<int> X { get; set; } public int Y { get; set; } }"),
        ("BindRequiredWithInitializer", "public class BindRequiredWithInitializer { [BindRequired] public List<int> X { get; set; } = []; public int Y { get; set; } }"),
        ("NullForgiving", "public class NullForgiving { public List<int> X { get; set; } = default!; public int Y { get; set; } }"),
        ("Oblivious", "#nullable disable\npublic class Oblivious { public List<int> X { get; set; } public int Y { get; set; } }\n#nullable restore"),
        ("ObliviousArray", "#nullable disable\npublic class ObliviousArray { public int[] X { get; set; } public int Y { get; set; } }\n#nullable restore"),
        ("ObliviousRequired", "#nullable disable\npublic class ObliviousRequired { [Required] public List<int> X { get; set; } public int Y { get; set; } }\n#nullable restore"),
        ("ObliviousBindRequired", "#nullable disable\npublic class ObliviousBindRequired { [BindRequired] public List<int> X { get; set; } public int Y { get; set; } }\n#nullable restore"),
        ("Positional", "public record Positional(List<int> X, int Y);"),
        ("InConstructor", "public class InConstructor { public InConstructor() { X = []; } public List<int> X { get; set; } public int Y { get; set; } }"),
        ("InBaseConstructor", "public class WithIds { protected WithIds() { X = new(); } public List<int> X { get; set; } }\npublic class InBaseConstructor : WithIds { public int Y { get; set; } }"),
        ("ByMethod", "public class ByMethod { public ByMethod() { Reset(); } public List<int> X { get; set; } public int Y { get; set; } private void Reset() => X = []; }"),
        ("OwnGetter", "public class OwnGetter { private List<int>? _x; public List<int> X { get => _x ??= []; set => _x = value; } public int Y { get; set; } }"),
        ("PositionalDefault", "public record PositionalDefault(List<int> X = default!, int Y = 0);"),
    ];

    private static string Backend()
    {
        var types = string.Join("\n", Members.Select(m => $"public class {m.Name} {{ public {m.Type} X {{ get; set; }}{m.Initializer} public int Y {{ get; set; }} }}")
            .Concat(Demanded.Select(d => d.Declaration)));
        var actions = string.Join("\n", Demanded.Select(d => $"""
                [HttpPost("body/{d.Name}")] public string[] Body{d.Name}([FromBody] {d.Name} value) => [Show(value.X)];
                [HttpGet("query/{d.Name}")] public string[] Query{d.Name}([FromQuery] {d.Name} value) => [Show(value.X)];
                [HttpPost("form/{d.Name}")] public string[] Form{d.Name}([FromForm] {d.Name} value) => [Show(value.X)];
            """)) + "\n" + string.Join("\n", Members.Select(m => $"""
                [HttpPost("body/{m.Name}")] public string[] Body{m.Name}([FromBody] {m.Name} value) => [Show(value.X)];
                [HttpGet("query/{m.Name}")] public string[] Query{m.Name}([FromQuery] {m.Name} value) => [Show(value.X)];
                [HttpPost("form/{m.Name}")] public string[] Form{m.Name}([FromForm] {m.Name} value) => [Show(value.X)];
                [HttpGet("parameter/{m.Name}")] public string[] Parameter{m.Name}([FromQuery] {m.Type} x, [FromQuery] int y) => [Show(x)];
                [HttpPost("formparameter/{m.Name}")] public string[] FormParameter{m.Name}([FromForm] {m.Type} x, [FromForm] int y) => [Show(x)];
            """));
        return $$"""
            #pragma warning disable CS8618
            using System.ComponentModel.DataAnnotations;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;

            namespace Backend;

            {{types}}

            [ApiController, Route("api/collections")]
            public class CollectionsController : ControllerBase
            {
                private static string Show(IEnumerable<int>? x) => x is null ? "null" : $"[{string.Join(",", x)}]";
            {{actions}}
            }
            """;
    }

    private static async Task<string> Answer(InlineBackend backend, string source, string member, string values)
    {
        using var request = source switch
        {
            // In JSON an empty value is an empty array, and two values an array of them.
            "body" => new HttpRequestMessage(HttpMethod.Post, $"/api/collections/body/{member}")
            {
                Content = new StringContent(
                    values switch { "" => """{"Y":1}""", "&X=" => """{"Y":1,"X":[]}""", _ => """{"Y":1,"X":[4,5]}""" },
                    System.Text.Encoding.UTF8, "application/json"),
            },
            "query" => new HttpRequestMessage(HttpMethod.Get, $"/api/collections/query/{member}?Y=1{values}"),
            "parameter" => new HttpRequestMessage(HttpMethod.Get, $"/api/collections/parameter/{member}?y=1{values.ToLowerInvariant()}"),
            "formparameter" => new HttpRequestMessage(HttpMethod.Post, $"/api/collections/formparameter/{member}") { Content = Form(values.ToLowerInvariant(), "y") },
            _ => new HttpRequestMessage(HttpMethod.Post, $"/api/collections/form/{member}") { Content = Form(values) },
        };
        using var response = await backend.Http.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return response.IsSuccessStatusCode ? body.Trim('[', ']').Replace("\\u0022", "", StringComparison.Ordinal).Trim('"') : $"{(int)response.StatusCode}";
    }

    private static MultipartFormDataContent Form(string values, string y = "Y")
    {
        var form = new MultipartFormDataContent { { new StringContent("1"), y } };
        foreach (var pair in values.Split('&', StringSplitOptions.RemoveEmptyEntries))
            form.Add(new StringContent(pair.Split('=')[1]), pair.Split('=')[0]);
        return form;
    }

    [Fact]
    public async Task A_Missing_Key_Of_A_Collection_Per_Binding_Source()
    {
        await using var backend = await InlineBackend.HostAsync(Backend());

        var lines = new List<string>();
        foreach (var (name, _, _) in Members)
        {
            var cells = new List<string>();
            foreach (var source in new[] { "body", "query", "form", "parameter", "formparameter" })
                cells.Add($"{source} {await Answer(backend, source, name, "")} / {await Answer(backend, source, name, "&X=")} / {await Answer(backend, source, name, "&X=4&X=5")}");
            lines.Add($"{name}: {string.Join(" | ", cells)}");
        }

        // Per source: no key / an empty value (an empty array in JSON) / two values. A member that
        // may not be null and has no initializer is refused without a key in every source
        // ([ApiController] validates it as required); one with an initializer keeps it, a nullable
        // one is null. A parameter is an empty collection without a key, whatever its annotation.
        // An empty value in a query or a form is no element (400). An IEnumerable<int> initialised with [] keeps that empty
        // array and drops the values sent: model binding cannot add to it.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            Array: body 400 / [] / [4,5] | query 400 / 400 / [4,5] | form 400 / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            ArrayEmpty: body [] / [] / [4,5] | query [] / 400 / [4,5] | form [] / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            ArrayNullable: body null / [] / [4,5] | query null / 400 / [4,5] | form null / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            List: body 400 / [] / [4,5] | query 400 / 400 / [4,5] | form 400 / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            ListEmpty: body [] / [] / [4,5] | query [] / 400 / [4,5] | form [] / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            ListNullable: body null / [] / [4,5] | query null / 400 / [4,5] | form null / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            Set: body 400 / [] / [4,5] | query 400 / 400 / [4,5] | form 400 / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            SetEmpty: body [] / [] / [4,5] | query [] / 400 / [4,5] | form [] / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            SetNullable: body null / [] / [4,5] | query null / 400 / [4,5] | form null / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            Sequence: body 400 / [] / [4,5] | query 400 / 400 / [4,5] | form 400 / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            SequenceEmpty: body [] / [] / [4,5] | query [] / 400 / [] | form [] / 400 / [] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            SequenceNullable: body null / [] / [4,5] | query null / 400 / [4,5] | form null / 400 / [4,5] | parameter [] / 400 / [4,5] | formparameter [] / 400 / [4,5]
            """, actual);
    }

    [Fact]
    public async Task A_Missing_Key_Of_A_Collection_That_Something_Asks_For()
    {
        await using var backend = await InlineBackend.HostAsync(Backend());

        var lines = new List<string>();
        foreach (var (name, _) in Demanded)
        {
            var cells = new List<string>();
            foreach (var source in new[] { "body", "query", "form" })
                cells.Add($"{source} {await Answer(backend, source, name, "")} / {await Answer(backend, source, name, "&X=4&X=5")}");
            lines.Add($"{name}: {string.Join(" | ", cells)}");
        }

        // Per source: no key / two values. In a query and a form the key is demanded exactly where
        // [BindRequired] is on the member, or where the member is null without it (no initializer,
        // the null-forgiving one, a positional parameter without a default) and something
        // validates it: [Required], or a type that may not be null in a nullable context. The
        // required modifier demands nothing there, and an initializer keeps [Required] content.
        // A constructor that sets the member, also a base's, also through a method, and a getter
        // of the type's own are values the member has without its key.
        var actual = string.Join("\n", lines);
        Assert.True(actual == """
            RequiredWithInitializer: body [] / [4,5] | query [] / [4,5] | form [] / [4,5]
            RequiredWithout: body 400 / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            ModifierWithInitializer: body 400 / [4,5] | query [] / [4,5] | form [] / [4,5]
            ModifierWithout: body 400 / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            BindRequiredWithInitializer: body [] / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            NullForgiving: body 400 / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            Oblivious: body null / [4,5] | query null / [4,5] | form null / [4,5]
            ObliviousArray: body null / [4,5] | query null / [4,5] | form null / [4,5]
            ObliviousRequired: body 400 / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            ObliviousBindRequired: body null / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            Positional: body 400 / [4,5] | query 400 / [4,5] | form 400 / [4,5]
            InConstructor: body [] / [4,5] | query [] / [4,5] | form [] / [4,5]
            InBaseConstructor: body [] / [4,5] | query [] / [4,5] | form [] / [4,5]
            ByMethod: body [] / [4,5] | query [] / [4,5] | form [] / [4,5]
            OwnGetter: body [] / [4,5] | query [] / [4,5] | form [] / [4,5]
            PositionalDefault: body null / [4,5] | query null / [4,5] | form null / [4,5]
            """, actual);
    }

    private const string Ids = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public class IdFilter { public List<int> Ids { get; init; } public List<int> Tags { get; init; } = []; public int[]? More { get; init; } }
        public class IdSheet { public List<int> Ids { get; set; } public HashSet<int> Tags { get; set; } = []; }

        [ApiController, Route("api/ids")]
        public class IdsController : ControllerBase
        {
            private static string Show(IEnumerable<int>? x) => x is null ? "null" : $"[{string.Join(",", x)}]";

            [HttpGet] public string[] Find([FromQuery] IdFilter filter) => [$"{Show(filter.Ids)} {Show(filter.Tags)} {Show(filter.More)}"];
            [HttpPost] public string[] Print([FromForm] IdSheet sheet) => [$"{Show(sheet.Ids)} {Show(sheet.Tags)}"];
            [HttpGet("plain")] public string[] Plain([FromQuery] int[] ids) => [Show(ids)];
        }
        """;

    [Fact]
    public async Task The_Dotnet_Client_Refuses_An_Empty_Collection_The_Server_Needs()
    {
        var client = InlineDotNetClient.Generate(Ids);
        await using var backend = await InlineBackend.HostAsync(Ids);

        Assert.Equal("GET /api/ids?Ids=1&Ids=2 → [1,2] [] null", await client.CallAsync(backend, "IdsClient", "FindAsync", client.Create("IdFilter", new List<int> { 1, 2 }, new List<int>(), null)));
        Assert.Equal("GET /api/ids?Ids=1 → [1] [] null", await client.CallAsync(backend, "IdsClient", "FindAsync", client.Create("IdFilter", new List<int> { 1 }, new List<int>(), Array.Empty<int>())));
        var query = await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "IdsClient", "FindAsync", client.Create("IdFilter", new List<int>(), new List<int>(), null)));
        Assert.Equal("The collection 'Ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it. (Parameter 'filter')", query.Message);

        Assert.EndsWith("→ [3] []", await client.CallAsync(backend, "IdsClient", "PrintAsync", client.Create("IdsPrintForm", new List<int> { 3 }, null)));
        var form = await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "IdsClient", "PrintAsync", client.Create("IdsPrintForm", new List<int>(), null)));
        Assert.Equal("The collection 'ids' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it. (Parameter 'form')", form.Message);

        // A parameter is an empty collection without its key.
        Assert.Equal("GET /api/ids/plain → []", await client.CallAsync(backend, "IdsClient", "PlainAsync", Array.Empty<int>()));

        // The record says so where a caller builds it.
        Assert.Contains("/// <param name=\"Ids\">Must not be empty: an empty collection cannot be sent in a query or a form, and the server requires the key. The client throws an ArgumentException for an empty one.</param>", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents);
    }

    private const string Lenient = """
        using System.ComponentModel.DataAnnotations;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.ModelBinding;

        namespace Backend;

        public class Marks { [Required] public List<int> Marked { get; set; } = []; public required List<int> Modified { get; set; } = []; }
        #nullable disable
        public class Loose { public List<int> Ids { get; set; } [BindRequired] public List<int> Must { get; set; } }
        #nullable restore
        public class Built { public Built() { Ids = []; } public List<int> Ids { get; set; } }
        public class WithIds { protected WithIds() { Ids = new(); } public List<int> Ids { get; set; } }
        public class BuiltBelow : WithIds { }

        [ApiController, Route("api/lenient")]
        public class LenientController : ControllerBase
        {
            private static string Show(IEnumerable<int>? x) => x is null ? "null" : $"[{string.Join(",", x)}]";

            [HttpGet("built")] public string[] BuiltQuery([FromQuery] Built value) => [Show(value.Ids)];
            [HttpPost("built")] public string[] BuiltForm([FromForm] BuiltBelow value) => [Show(value.Ids)];
            [HttpGet("must")] public string[] Must([FromQuery, BindRequired] List<int> ids) => [Show(ids)];
            [HttpGet("marked")] public string[] Marked([FromQuery, Required] List<int> ids) => [Show(ids)];

            [HttpGet("marks")] public string[] Marks([FromQuery] Marks value) => [$"{Show(value.Marked)} {Show(value.Modified)}"];
            [HttpPost("marks")] public string[] MarksForm([FromForm] Marks value) => [$"{Show(value.Marked)} {Show(value.Modified)}"];
            [HttpGet("loose")] public string[] Loose([FromQuery] Loose value) => [$"{Show(value.Ids)} {Show(value.Must)}"];
            [HttpPost("loose")] public string[] LooseForm([FromForm] Loose value) => [$"{Show(value.Ids)} {Show(value.Must)}"];
        }
        """;

    [Fact]
    public async Task The_Dotnet_Client_Sends_An_Empty_Collection_The_Server_Accepts_Without_Its_Key()
    {
        // [Required] and the required modifier with an initializer, and a collection without
        // nullable annotations: the server binds the initializer or null. [BindRequired] demands the key.
        var client = InlineDotNetClient.Generate(Lenient);
        await using var backend = await InlineBackend.HostAsync(Lenient);

        Assert.EndsWith("→ [] []", await client.CallAsync(backend, "LenientClient", "MarksAsync", client.Create("Marks", new List<int>(), new List<int>())));
        Assert.EndsWith("→ [] []", await client.CallAsync(backend, "LenientClient", "MarksFormAsync", client.Create("LenientMarksFormForm", new List<int>(), new List<int>())));
        Assert.EndsWith("→ null [7]", await client.CallAsync(backend, "LenientClient", "LooseAsync", client.Create("Loose", new List<int>(), new List<int> { 7 })));
        Assert.EndsWith("→ null [7]", await client.CallAsync(backend, "LenientClient", "LooseFormAsync", client.Create("LenientLooseFormForm", new List<int> { 7 }, new List<int>())));
        await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "LenientClient", "LooseAsync", client.Create("Loose", new List<int>(), new List<int>())));

        // A constructor sets the collection, also a base's: the server has it without the key.
        Assert.EndsWith("→ []", await client.CallAsync(backend, "LenientClient", "BuiltQueryAsync", client.Create("Built", new List<int>())));
        Assert.EndsWith("→ []", await client.CallAsync(backend, "LenientClient", "BuiltFormAsync", client.Create("LenientBuiltFormForm", new List<int>())));
    }

    [Fact]
    public async Task A_Collection_Parameter_Is_Refused_Empty_Only_With_BindRequired()
    {
        var client = InlineDotNetClient.Generate(Lenient);
        await using var backend = await InlineBackend.HostAsync(Lenient);

        // The server: [BindRequired] refuses a request without the key; [Required] binds an empty collection.
        using (var response = await backend.Http.GetAsync("/api/lenient/must"))
            Assert.Equal(400, (int)response.StatusCode);
        Assert.Equal("""["[]"]""", await backend.Http.GetStringAsync("/api/lenient/marked"));

        var refused = await Assert.ThrowsAsync<ArgumentException>(() => client.CallAsync(backend, "LenientClient", "MustAsync", new List<int>()));
        Assert.StartsWith("The collection 'ids' must not be empty", refused.Message, StringComparison.Ordinal);
        Assert.EndsWith("→ [4]", await client.CallAsync(backend, "LenientClient", "MustAsync", new List<int> { 4 }));
        Assert.EndsWith("→ []", await client.CallAsync(backend, "LenientClient", "MarkedAsync", new List<int>()));
    }
}
