using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #171, the premise of what a client holds and sends for bytes: what the real System.Text.Json
/// writes and reads for each byte collection, and what the real model binder reads from a path,
/// a query and a form. No generated client is involved; the requests are written by hand.
/// </summary>
public sealed class BytesPremiseTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public void A_Byte_Array_And_The_Two_Memory_Types_Are_One_Base64_String()
    {
        Assert.Equal("\"+//+AA==\"", JsonSerializer.Serialize(new byte[] { 0xFB, 0xFF, 0xFE, 0x00 }, Web));
        Assert.Equal("\"AQID\"", JsonSerializer.Serialize(new ReadOnlyMemory<byte>([1, 2, 3]), Web));
        Assert.Equal("\"AQID\"", JsonSerializer.Serialize(new Memory<byte>([1, 2, 3]), Web));

        Assert.Equal([1, 2, 3], JsonSerializer.Deserialize<byte[]>("\"AQID\"", Web)!);
        Assert.Equal([1, 2, 3], JsonSerializer.Deserialize<ReadOnlyMemory<byte>>("\"AQID\"", Web).ToArray());
        Assert.Equal([1, 2, 3], JsonSerializer.Deserialize<Memory<byte>>("\"AQID\"", Web).ToArray());
    }

    [Fact]
    public void An_Array_Of_Numbers_Is_Refused_For_Them()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<byte[]>("[1,2,3]", Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ReadOnlyMemory<byte>>("[1,2,3]", Web));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Memory<byte>>("[1,2,3]", Web));
    }

    [Fact]
    public void Every_Other_Collection_Of_Bytes_Is_An_Array_Of_Numbers()
    {
        Assert.Equal("[1,2,3]", JsonSerializer.Serialize(new List<byte> { 1, 2, 3 }, Web));
        Assert.Equal("[1,2,3]", JsonSerializer.Serialize<IEnumerable<byte>>(new List<byte> { 1, 2, 3 }, Web));
        Assert.Equal("[1,null]", JsonSerializer.Serialize(new byte?[] { 1, null }, Web));
        Assert.Equal("[1,2]", JsonSerializer.Serialize(new sbyte[] { 1, 2 }, Web));

        Assert.Equal([1, 2, 3], JsonSerializer.Deserialize<List<byte>>("[1,2,3]", Web)!);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<List<byte>>("\"AQID\"", Web));
    }

    [Fact]
    public async Task The_Server_Writes_And_Reads_A_Packet_That_Way()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        const string Json = """{"data":"+//+AA==","maybe":null,"frozen":"AQID","buffer":"BAU=","chunks":["AQ==","AgM="],"listed":[6,7],"sparse":[8,null]}""";
        Assert.Equal(Json, await http.GetStringAsync("/packets/sample"));

        var described = await http.PostAsync("/packets/describe", new StringContent(Json, Encoding.UTF8, "application/json"));
        Assert.Equal(["FBFFFE00", "none", "010203", "0405", "01|0203", "0607", "8,null"], (await described.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task Model_Binding_Reads_A_Byte_Array_From_One_Base64_Value_In_A_Path_A_Query_And_A_Form()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(["010203"], await Echo(http, "/packets/path/AQID"));
        Assert.Equal(["FBFFFE00", "none"], await Echo(http, "/packets/query?q=" + Uri.EscapeDataString("+//+AA==")));
        Assert.Equal(["010203", "0405"], await Echo(http, "/packets/query?q=AQID&n=BAU%3D"));
        Assert.Equal(["010203", "a"], await Echo(http, "/packets/search?Hash=AQID&Name=a"));

        Assert.Equal(["010203", "a"], await Post(http, "/packets/form", ("hash", "AQID"), ("name", "a")));
        Assert.Equal(["FBFFFE00", "a"], await Post(http, "/packets/upload", ("hash", "+//+AA=="), ("name", "a")));
    }

    [Fact]
    public async Task An_Empty_Byte_Array_Is_No_Value_In_A_Query_And_A_Form_And_A_Value_In_JSON()
    {
        // #237: the Base64 text of no bytes is "", and ByteArrayModelBinder binds nothing from an
        // empty value. A required parameter is missing, as without the key.
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal("400 q: The q field is required.", await Problem(http.GetAsync("/packets/query?q=")));
        Assert.Equal("400 q: The q field is required.", await Problem(http.GetAsync("/packets/query")));
        Assert.Equal("400 hash: The hash field is required.", await Problem(http.PostAsync("/packets/form", Form(("hash", ""), ("name", "a")))));

        // An optional parameter is not bound either, and its entry in the model state is never
        // validated: [ApiController] answers 400 without naming an error. Without the key it is null.
        Assert.Equal("400 ", await Problem(http.GetAsync("/packets/query?q=AQ%3D%3D&n=")));
        Assert.Equal(["01", "none"], await Echo(http, "/packets/query?q=AQ%3D%3D"));

        // A member of an object is validated with its object: an empty value is null.
        Assert.Equal(["none", "a"], await Echo(http, "/packets/search?Hash=&Name=a"));
        Assert.Equal(["none", "a"], await Post(http, "/packets/upload", ("hash", ""), ("name", "a")));

        // An empty segment is no segment: the route is not matched (ADR 0030 refuses it).
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/packets/path/")).StatusCode);

        // In JSON "" is a string, and the serializer reads it as no bytes.
        Assert.Equal([], JsonSerializer.Deserialize<byte[]>("\"\"", Web)!);
        var raw = await http.PostAsync("/packets/raw", new StringContent("\"\"", Encoding.UTF8, "application/json"));
        Assert.Equal("\"\"", await raw.Content.ReadAsStringAsync());
        var described = await http.PostAsync("/packets/describe", new StringContent("""{"data":"","maybe":""}""", Encoding.UTF8, "application/json"));
        Assert.Equal("", (await described.Content.ReadFromJsonAsync<string[]>())![1]);
    }

    [Fact]
    public async Task Model_Binding_Refuses_A_Value_Per_Byte()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/packets/query?q=1&q=2&q=3")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/packets/path/1,2,3")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/packets/form", Form(("hash", "1"), ("hash", "2"), ("hash", "3")))).StatusCode);
    }

    [Fact]
    public async Task A_Base64_Value_With_A_Slash_Is_No_Path_Value()
    {
        // ASP.NET Core does not decode %2F in a route value (ADR 0028), so the binder gets text
        // that is no Base64.
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync("/packets/path/" + Uri.EscapeDataString("+//+AA=="))).StatusCode);
    }

    [Fact]
    public async Task Model_Binding_Has_No_Binder_For_A_Memory_Type()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        // It takes the struct for an object to bind member by member and cannot create it, whatever
        // is sent. The test server hands the exception of the action's binding through.
        var failure = await Record.ExceptionAsync(() => http.GetAsync("/packets/memory?q=AQID"));

        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains("Could not create an instance of type 'System.ReadOnlyMemory", failure.Message);
    }

    /// <summary>The status and the errors of a ValidationProblemDetails, e.g. <c>400 q: The q field is required.</c></summary>
    private static async Task<string> Problem(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var errors = json.RootElement.GetProperty("errors").EnumerateObject().Select(e => $"{e.Name}: {string.Join(" ", e.Value.EnumerateArray().Select(m => m.GetString()))}");
        return $"{(int)response.StatusCode} {string.Join("; ", errors)}";
    }

    private static async Task<string[]> Echo(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        Assert.True(response.IsSuccessStatusCode, $"{url} was answered with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<string[]>())!;
    }

    private static async Task<string[]> Post(HttpClient http, string url, params (string Key, string Value)[] fields)
    {
        using var response = await http.PostAsync(url, Form(fields));
        Assert.True(response.IsSuccessStatusCode, $"{url} was answered with {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<string[]>())!;
    }

    private static MultipartFormDataContent Form(params (string Key, string Value)[] fields)
    {
        var content = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
            content.Add(new StringContent(value), key);
        return content;
    }

    internal static async Task<WebApplication> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        BytesEcho.Startup.Configure(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(BytesEcho.PacketsController).Assembly));
        });

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}
