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

    private static async Task<string[]> Echo(HttpClient http, string url) => (await http.GetFromJsonAsync<string[]>(url))!;

    private static MultipartFormDataContent Form(params (string Key, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields)
            form.Add(new StringContent(value), key);
        return form;
    }

    private static async Task<WebApplication> StartAsync(string policy)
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
        await app.StartAsync();
        return app;
    }
}
