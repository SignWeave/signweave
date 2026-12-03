using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #302: how model binding reads a class derived from a collection (<c>Tags : List&lt;string&gt;</c>)
/// from a query and a form, asked of a hosted backend under <c>[ApiController]</c>. It reads the
/// collection the class derives from, as repeated keys, and none of the class's own members.
/// A class it cannot create fails the request; a read-only one keeps its own items.
/// </summary>
public sealed class CollectionClassBindingTests
{
    internal const string Backend = """
        using System.Collections;
        using System.Collections.ObjectModel;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public sealed class Tags : List<string> { public int Extra { get; set; } = 5; }
        public sealed class IdSet : HashSet<int> { }
        public sealed class Nums : Collection<int> { }
        public sealed class Item { public string Name { get; set; } = ""; }
        public sealed class Items : List<Item> { }
        public sealed class ReadOnlyNums : ReadOnlyCollection<int> { public ReadOnlyNums() : base(new List<int> { 1 }) { } }
        public sealed class Sized : List<int> { public Sized(int size) : base(size) { } }
        public sealed class Filter { public Tags? Tags { get; set; } public int Max { get; set; } }
        public sealed class Upload { public Tags? Tags { get; set; } public IdSet? Ids { get; set; } public int Max { get; set; } }

        public static class Show
        {
            public static string Of(IEnumerable? values) => values is null ? "null" : "[" + string.Join(" ", values.Cast<object>()) + "]";
        }

        [ApiController, Route("api/sets")]
        public class SetsController : ControllerBase
        {
            [HttpGet("tags")] public string QueryTags([FromQuery] Tags tags) => $"{Show.Of(tags)} {tags.Extra}";
            [HttpGet("ids")] public string QueryIds([FromQuery] IdSet? ids, [FromQuery] Nums? nums) => $"{Show.Of(ids)} {Show.Of(nums)}";
            [HttpGet("filter")] public string Find([FromQuery] Filter filter) => $"{Show.Of(filter.Tags)} {filter.Max}";
            [HttpGet("items")] public string QueryItems([FromQuery] Items? items) => string.Join(" ", items?.Select(i => i.Name) ?? ["null"]);
            [HttpGet("readonly")] public string QueryReadOnly([FromQuery] ReadOnlyNums? numbers) => Show.Of(numbers);
            [HttpGet("sized")] public string QuerySized([FromQuery] Sized? numbers) => Show.Of(numbers);
            [HttpPost("tags")] public string PostTags([FromForm] Tags tags) => $"{Show.Of(tags)} {tags.Extra}";
            [HttpPost("upload")] public string Save([FromForm] Upload upload) => $"{Show.Of(upload.Tags)} {Show.Of(upload.Ids)} {upload.Max}";
        }
        """;

    private static async Task<string> Answer(InlineBackend backend, string method, string path, params (string Key, string Value)[] pairs)
    {
        using var request = method == "GET"
            ? new HttpRequestMessage(HttpMethod.Get, path + "?" + string.Join("&", pairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value))))
            : new HttpRequestMessage(HttpMethod.Post, path) { Content = Form(pairs) };
        try
        {
            using var response = await backend.Http.SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : $"{(int)response.StatusCode}";
        }
        catch (ArgumentException)
        {
            // The test host hands the action's exception to the caller; a server answers 500.
            return "fails";
        }
    }

    private static MultipartFormDataContent Form(IEnumerable<(string Key, string Value)> pairs)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in pairs)
            form.Add(new StringContent(value), key);
        return form;
    }

    [Fact]
    public async Task A_Class_Derived_From_A_Collection_Is_Read_As_That_Collection_And_None_Of_Its_Members()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        string[] lines =
        [
            // Repeated keys; Extra is read neither on its own nor behind the name.
            await Answer(backend, "GET", "/api/sets/tags", ("tags", "a"), ("tags", "b"), ("Extra", "7"), ("tags.Extra", "8")),
            await Answer(backend, "GET", "/api/sets/ids", ("ids", "1"), ("ids", "2"), ("ids", "1"), ("nums", "3")),
            // As a member of a query object, read the same way.
            await Answer(backend, "GET", "/api/sets/filter", ("Tags", "a"), ("Tags", "b"), ("Max", "9")),
            // A collection of objects, with indexed keys, as a List<Item> is.
            await Answer(backend, "GET", "/api/sets/items", ("items[0].Name", "x")),
            // Read-only: the binder adds nothing. Without a constructor without parameters, the request fails.
            await Answer(backend, "GET", "/api/sets/readonly", ("numbers", "5")),
            await Answer(backend, "GET", "/api/sets/sized", ("numbers", "5")),
            // From a form, the same.
            await Answer(backend, "POST", "/api/sets/tags", ("tags", "a"), ("tags", "b"), ("Extra", "7")),
            await Answer(backend, "POST", "/api/sets/upload", ("Tags", "a"), ("Ids", "1"), ("Ids", "2"), ("Max", "3")),
        ];

        Assert.Equal(["[a b] 5", "[1 2] [3]", "[a b] 9", "x", "[1]", "fails", "[a b] 5", "[a] [1 2] 3"], lines);
    }
}
