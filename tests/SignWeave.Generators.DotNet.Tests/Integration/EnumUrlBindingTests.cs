using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #163, the premise of ADR 0029: ASP.NET Core's model binding reads an enum in a path, a query
/// or a form by its C# member name or its number. It does not read the JSON wire name, which a
/// naming policy or <c>[JsonStringEnumMemberName]</c> gives the member. No generated client is
/// involved: the requests are written by hand, against a real model binder.
/// </summary>
public sealed class EnumUrlBindingTests
{
    public static TheoryData<string, string, string> WireNames => new()
    {
        { "snake_case", "NextDay", "next_day" },
        { "kebab-case", "NextDay", "next-day" },
        { "snake_case", "PickUp", "pick-up" },
        { "kebab-case", "PickUp", "pick-up" },
    };

    [Theory]
    [MemberData(nameof(WireNames))]
    public async Task The_Wire_Name_Is_Not_Bound_And_The_Member_Name_Is(string policy, string member, string wireName)
    {
        await using var app = await StartAsync(policy);
        var http = app.GetTestClient();

        // What the server writes for the member, so what a TypeScript caller holds.
        Assert.Equal(wireName, await http.GetFromJsonAsync<string>($"/deliveries/wire/{member}"));

        // Path.
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"/deliveries/by/{wireName}")).StatusCode);
        Assert.Equal([member], await Echo(http, $"/deliveries/by/{member}"));

        // Query, alone and as an element of a collection.
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"/deliveries?kind={wireName}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync($"/deliveries?kind=Standard&list={wireName}")).StatusCode);
        Assert.Equal([member, member, member], await Echo(http, $"/deliveries?kind={member}&other={member}&list={member}"));

        // Form.
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsync("/deliveries/form", Form(("kind", wireName)))).StatusCode);
        var bound = await http.PostAsync("/deliveries/form", Form(("kind", member), ("list", member)));
        Assert.Equal([member, member], (await bound.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task A_Wire_Name_Does_Not_Match_A_Route_With_A_Constraint()
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/deliveries/letters/next_day")).StatusCode);
        Assert.Equal(["NextDay"], await Echo(http, "/deliveries/letters/NextDay"));
    }

    [Fact]
    public async Task The_Member_Name_Is_Read_Without_Regard_To_Case_And_So_Is_The_Number()
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        Assert.Equal(["NextDay"], await Echo(http, "/deliveries/by/nextday"));
        Assert.Equal(["NextDay", "PickUp", "Standard"], await Echo(http, "/deliveries?kind=1&other=2&list=0"));
    }

    [Theory]
    [InlineData("number")]
    [InlineData("ranged")]
    public async Task A_Member_Name_Does_Not_Match_A_Route_Whose_Constraint_Only_A_Number_Satisfies(string route)
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"/deliveries/{route}/NextDay")).StatusCode);
        Assert.Equal(["NextDay"], await Echo(http, $"/deliveries/{route}/1"));
    }

    [Theory]
    // Every built-in constraint a number satisfies and a member name does not.
    [InlineData("int")]
    [InlineData("long")]
    [InlineData("decimal")]
    [InlineData("double")]
    [InlineData("float")]
    [InlineData("min(0)")]
    [InlineData("max(9)")]
    [InlineData("range(0,9)")]
    public async Task The_Constraints_Only_A_Number_Satisfies(string constraint)
    {
        await using var app = await StartAsync("snake_case", routes => routes.MapGet("/probe/{value:" + constraint + "}", (string value) => value));
        var http = app.GetTestClient();

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/probe/NextDay")).StatusCode);
        Assert.Equal("1", await http.GetStringAsync("/probe/1"));
    }

    [Theory]
    // The other built-in constraints a member name can satisfy.
    [InlineData("alpha")]
    [InlineData("minlength(1)")]
    [InlineData("maxlength(20)")]
    [InlineData("length(1,20)")]
    [InlineData("required")]
    [InlineData("nonfile")]
    public async Task The_Constraints_A_Member_Name_Satisfies(string constraint)
    {
        await using var app = await StartAsync("snake_case", routes => routes.MapGet("/probe/{value:" + constraint + "}", (string value) => value));
        var http = app.GetTestClient();

        Assert.Equal("NextDay", await http.GetStringAsync("/probe/NextDay"));
    }

    [Theory]
    // Route of IntegerEnumEcho, whether "1" matches it, whether "Green" does.
    [InlineData("plain", true, true)]
    [InlineData("number", true, false)]
    [InlineData("alpha", false, true)]
    [InlineData("long", false, true)]
    [InlineData("short", true, false)]
    [InlineData("caps", false, true)]
    [InlineData("digits", true, false)]
    public async Task A_Constraint_Lets_The_Number_Through_The_Name_Or_Both(string route, bool number, bool name)
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        Assert.Equal(number ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await http.GetAsync($"/colours/{route}/1")).StatusCode);
        Assert.Equal(name ? HttpStatusCode.OK : HttpStatusCode.NotFound, (await http.GetAsync($"/colours/{route}/Green")).StatusCode);
    }

    [Fact]
    public async Task A_Regex_Constraint_Matches_Without_Regard_To_Case()
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        // The pattern is ^[A-Z].
        Assert.Equal(["Green"], await Echo(http, "/colours/caps/green"));
    }

    [Fact]
    public async Task Of_Two_Members_That_Differ_Only_By_Case_A_Name_Is_Read_As_The_First_And_A_Number_As_Its_Own()
    {
        await using var app = await StartAsync("snake_case");
        var http = app.GetTestClient();

        Assert.Equal(["Ab", "AB"], await Echo(http, "/casing?first=1&second=2"));
        // "AB" is read as the first member that matches without regard to case.
        Assert.Equal(["Ab", "Ab"], await Echo(http, "/casing?first=Ab&second=AB"));
    }

    private static async Task<string[]> Echo(HttpClient http, string url) => (await http.GetFromJsonAsync<string[]>(url))!;

    private static MultipartFormDataContent Form(params (string Key, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
            form.Add(new StringContent(value), key);
        return form;
    }

    private static async Task<WebApplication> StartAsync(string policy, Action<WebApplication>? map = null)
    {
        var naming = policy == "snake_case" ? JsonNamingPolicy.SnakeCaseLower : JsonNamingPolicy.KebabCaseLower;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(naming)))
            .ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(EnumValueEcho.DeliveriesController).Assembly));
            });

        var app = builder.Build();
        app.MapControllers();
        map?.Invoke(app);
        await app.StartAsync();
        return app;
    }
}

/// <summary>Two members whose names differ only by case, for the test of that name.</summary>
public enum Casing
{
    Ab = 1,
    AB = 2,
}

[Microsoft.AspNetCore.Mvc.ApiController]
[Microsoft.AspNetCore.Mvc.Route("casing")]
public sealed class CasingController : Microsoft.AspNetCore.Mvc.ControllerBase
{
    [Microsoft.AspNetCore.Mvc.HttpGet]
    public string[] Get([Microsoft.AspNetCore.Mvc.FromQuery] Casing first, [Microsoft.AspNetCore.Mvc.FromQuery] Casing second)
        => [first.ToString(), second.ToString()];
}
