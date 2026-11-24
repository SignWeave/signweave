using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #223, the premise of the defaults of a generated record (ADR 0033, addendum): what a real
/// <c>[ApiController]</c> has for a member when its key is left out, when it is <c>null</c> and
/// when it is empty, in a JSON body and in a query. No generated client is involved; the requests
/// are written by hand against <c>DefaultsEcho.DefaultsController</c>.
/// </summary>
public sealed class RecordDefaultsPremiseTests
{
    // ── A JSON body ──

    [Fact]
    public async Task Without_Its_Key_Every_Member_Has_The_Default_Of_The_Source_Constant_Or_Computed()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(
            """{"Name":"n","Text":null,"Page":1,"MaybeZero":0,"MaybeFalse":false,"Hint":"none","Mood":1,"MaybeMood":1}""",
            await Post(http, "/defaults/filter", """{"name":"n"}"""));
        Assert.Equal(
            """{"Title":"","Pinned":false,"Tags":[],"Note":null,"Size":20,"Limit":5,"At":"2000-01-02T03:04:05Z","Made":"constructor"}""",
            await Post(http, "/defaults/draft", "{}"));
    }

    [Fact]
    public async Task A_Null_Is_Not_The_Same_As_No_Key_Where_The_Default_Is_Not_Null()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        // The server has null where it would have had 0, false, "none", 5, a date, "constructor".
        Assert.Equal(
            """{"Name":"n","Text":null,"Page":1,"MaybeZero":null,"MaybeFalse":null,"Hint":null,"Mood":1,"MaybeMood":null}""",
            await Post(http, "/defaults/filter", """{"name":"n","text":null,"maybeZero":null,"maybeFalse":null,"hint":null,"maybeMood":null}"""));
        Assert.Equal(
            """{"Title":"","Pinned":false,"Tags":[],"Note":null,"Size":20,"Limit":null,"At":null,"Made":null}""",
            await Post(http, "/defaults/draft", """{"note":null,"limit":null,"at":null,"made":null}"""));
    }

    [Fact]
    public async Task A_Null_For_A_Member_That_Is_Not_Nullable_Is_Refused()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await PostRaw(http, "/defaults/filter", """{"name":"n","page":null}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PostRaw(http, "/defaults/draft", """{"title":null}""")).StatusCode);
    }

    // ── A query ──

    [Fact]
    public async Task In_A_Query_A_Member_Without_Its_Key_Has_The_Default_Of_The_Source_Too()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(
            """{"Name":"n","Text":null,"Page":1,"MaybeZero":0,"MaybeFalse":false,"Hint":"none","Mood":1,"MaybeMood":1}""",
            await Get(http, "/defaults/filter?Name=n"));
        Assert.Equal(
            """{"Title":"","Pinned":false,"Tags":[],"Note":null,"Size":20,"Limit":5,"At":"2000-01-02T03:04:05Z","Made":"constructor"}""",
            await Get(http, "/defaults/draft"));
    }

    [Fact]
    public async Task In_A_Query_An_Empty_String_For_A_Text_That_Is_Not_Nullable_Is_Refused()
    {
        // The reason a string with a default of "" gets no default in the generated record: the
        // client would send "Title=", which model binding reads as no value for a required text.
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        var refused = await http.GetAsync("/defaults/draft?Title=");

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("The Title field is required", await refused.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/defaults/draft")).StatusCode);
    }

    // ── A constant a client sends for a value type is what the server would have had ──

    [Fact]
    public async Task The_Constant_Of_A_Value_Type_Gives_The_Server_What_No_Key_Gives_It()
    {
        await using var app = await StartAsync();
        var http = app.GetTestClient();

        Assert.Equal(
            await Post(http, "/defaults/filter", """{"name":"n"}"""),
            await Post(http, "/defaults/filter", """{"name":"n","page":1,"mood":1}"""));
        Assert.Equal(await Get(http, "/defaults/filter?Name=n"), await Get(http, "/defaults/filter?Name=n&Page=1&Mood=Loud"));
        Assert.Equal(await Post(http, "/defaults/draft", "{}"), await Post(http, "/defaults/draft", """{"size":20}"""));
    }

    internal static async Task<string> Post(HttpClient http, string url, string json)
    {
        using var response = await PostRaw(http, url, json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"POST {url} {json} was answered with {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<string[]>(body)!.Single();
    }

    private static Task<HttpResponseMessage> PostRaw(HttpClient http, string url, string json)
        => http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    internal static async Task<string> Get(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url} was answered with {(int)response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<string[]>(body)!.Single();
    }

    /// <summary>Hosts the backend, with the serializer's ignore condition a test asks for.</summary>
    internal static async Task<WebApplication> StartAsync(JsonIgnoreCondition condition = JsonIgnoreCondition.Never)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        DefaultsEcho.Startup.Configure(builder.Services)
            .AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = condition)
            .ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(DefaultsEcho.DefaultsController).Assembly));
            });

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }
}
