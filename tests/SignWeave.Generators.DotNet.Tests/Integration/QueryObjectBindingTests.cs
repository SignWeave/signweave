using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #29, the premise of ADR 0031: how ASP.NET Core's model binding reads an object bound with
/// <c>[FromQuery]</c>. No generated client is involved: the queries are written by hand, against
/// a real model binder (<c>QueryObjectEcho.QueryController</c>). What a client sends follows from
/// what these tests show.
/// </summary>
public sealed class QueryObjectBindingTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        QueryObjectEcho.Startup.Configure(builder.Services).ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(QueryObjectEcho.QueryController).Assembly));
        });
        _app = builder.Build();
        _app.MapControllers();
        await _app.StartAsync();
        _http = _app.GetTestClient();
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    // What an empty filter echoes: the values that are never null.
    private static readonly string[] EmptyFilter = ["filter.Page=1", "filter.Order=Ascending"];

    [Fact]
    public async Task A_Member_Is_Read_From_A_Key_With_Its_Property_Name_Without_A_Prefix()
        => Assert.Equal(
            ["filter.Text=a b", "filter.Page=2", "filter.Size=10", "filter.Order=Descending", "filter.Archived=True", "filter.Computed=computed from a b"],
            await Get("/query/items?Text=a%20b&Page=2&Size=10&Order=Descending&Archived=true"));

    [Fact]
    public async Task A_Key_Is_Matched_Without_Regard_To_Case()
        => Assert.Equal(["filter.Page=2", "filter.Size=10", "filter.Order=Ascending"], await Get("/query/items?page=2&SIZE=10"));

    [Fact]
    public async Task The_Json_Wire_Name_Of_A_Property_Is_Not_A_Key()
    {
        Assert.Equal(EmptyFilter, await Get("/query/items?created=2026-01-02T03:04:05Z"));
        Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.CreatedAfter=2026-01-02T03:04:05.0000000+00:00"],
            await Get("/query/items?CreatedAfter=2026-01-02T03:04:05Z"));
    }

    [Fact]
    public async Task An_Explicit_Name_On_A_Property_Is_Its_Key_And_The_Property_Name_Is_Not()
    {
        Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.Search=s", "filter.MaxPrice=9.5", "filter.Reference=r"],
            await Get("/query/items?q=s&max-price=9.5&ref=r"));
        Assert.Equal(EmptyFilter, await Get("/query/items?Search=s&MaxPrice=9.5&Reference=r"));
    }

    [Fact]
    public async Task An_Enum_Member_Is_Read_By_Its_Member_Name_Not_By_Its_Wire_Name()
    {
        Assert.Equal(["filter.Page=1", "filter.Order=Unsorted"], await Get("/query/items?Order=Unsorted"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/query/items?Order=as-is")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/query/items?Orders=descending&Orders=as-is")).StatusCode);
    }

    [Fact]
    public async Task Dates_And_Other_Scalars_Are_Read_In_The_Forms_Of_Adr_0029()
        => Assert.Equal(
            [
                "filter.Page=1", "filter.Order=Ascending", "filter.Owner=3f2504e0-4f89-11d3-9a0c-0305e82c3301", "filter.MinPrice=1234.5",
                "filter.Since=2026-10-10T12:30:15.1234567Z Utc", "filter.Day=2026-10-10",
            ],
            await Get("/query/items?Owner=3f2504e0-4f89-11d3-9a0c-0305e82c3301&MinPrice=1234.5&Since=2026-10-10T12%3A30%3A15.1234567Z&Day=2026-10-10"));

    [Fact]
    public async Task A_Collection_Of_Scalars_Is_Read_From_A_Repeated_Key()
        => Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.Tags[0]=x", "filter.Tags[1]=y z", "filter.Orders[0]=Descending", "filter.Orders[1]=Unsorted"],
            await Get("/query/items?Tags=x&Tags=y%20z&Orders=Descending&Orders=Unsorted"));

    [Fact]
    public async Task A_Nested_Object_Is_Read_With_Dot_Notation()
        => Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.Sort.Field=name", "filter.Sort.Order=Descending"],
            await Get("/query/items?Sort.Field=name&Sort.Order=Descending"));

    [Fact]
    public async Task A_Value_In_A_Property_Without_A_Public_Setter_Is_Never_Read()
        => Assert.Equal(EmptyFilter, await Get("/query/items?Computed=x&Internal=y&Secret=z"));

    [Fact]
    public async Task A_Collection_Or_An_Object_In_A_Property_Without_A_Setter_Is_Filled_In_Place()
        => Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.Marks[0]=a", "filter.Marks[1]=b", "filter.Fixed.Field=name"],
            await Get("/query/items?Marks=a&Marks=b&Fixed.Field=name"));

    [Fact]
    public async Task A_Collection_Of_Objects_And_A_Dictionary_Need_Indexed_Keys()
        => Assert.Equal(
            ["filter.Page=1", "filter.Order=Ascending", "filter.Sorts[0].Field=a", "filter.Labels[k]=v"],
            await Get("/query/items?Sorts%5B0%5D.Field=a&Labels%5Bk%5D=v"));

    // ── The prefix ──

    [Fact]
    public async Task The_Parameter_Name_Is_Accepted_As_A_Prefix_And_Then_Needed_For_Every_Member()
    {
        Assert.Equal(["filter.Page=2", "filter.Order=Ascending"], await Get("/query/items?filter.Page=2"));
        // One key with the prefix, and a key without it is no longer read.
        Assert.Equal(["filter.Page=2", "filter.Order=Ascending"], await Get("/query/items?filter.Page=2&Size=10"));
    }

    [Fact]
    public async Task An_Explicit_Name_On_The_Parameter_Is_The_Prefix_And_Nothing_Is_Read_Without_It()
    {
        Assert.Equal(["paging.Page=2", "paging.Size=10"], await Get("/query/named?f.Page=2&f.Size=10"));
        Assert.Empty(await Get("/query/named?Page=2&Size=10"));
        Assert.Empty(await Get("/query/named?paging.Page=2"));
    }

    [Fact]
    public async Task Two_Objects_With_The_Same_Keys_Both_Read_A_Key_Without_A_Prefix()
    {
        Assert.Equal(["first.Page=2", "second.Page=2"], await Get("/query/two?Page=2"));
        Assert.Equal(["first.Page=1", "second.Page=2", "second.Size=5"], await Get("/query/two?first.Page=1&second.Page=2&second.Size=5"));
        // With a prefix for one of them only, the other one still reads the keys without one.
        Assert.Equal(["first.Page=1", "second.Page=2"], await Get("/query/two?first.Page=1&Page=2"));
        // An object with nothing to send has no key with its prefix, so it falls back to none.
        Assert.Equal(["second.Page=2"], await Get("/query/two?second.Page=2"));
        Assert.Equal(["first.Page=2", "second.Page=2"], await Get("/query/two?Page=2"));
    }

    [Fact]
    public async Task An_Object_And_A_Plain_Parameter_With_The_Same_Key_Both_Read_It()
    {
        Assert.Equal(["paging.Page=2", "page=2"], await Get("/query/mixed?page=2"));
        Assert.Equal(["paging.Page=1", "page=2"], await Get("/query/mixed?paging.Page=1&page=2"));
        // Only the size is sent for the object: its prefix keeps it from reading the plain key.
        Assert.Equal(["paging.Size=5", "page=2"], await Get("/query/mixed?paging.Size=5&page=2"));
    }

    [Fact]
    public async Task A_Member_With_The_Parameters_Name_Makes_Its_Key_The_Prefix()
    {
        // "Term=x" is taken for the prefix "term", and nothing is under it.
        Assert.Empty(await Get("/query/self?Term=x&Limit=3"));
        Assert.Equal(["term.Limit=3"], await Get("/query/self?Limit=3"));
        Assert.Equal(["term.Term=x", "term.Limit=3"], await Get("/query/self?term.Term=x&term.Limit=3"));
    }

    [Fact]
    public async Task A_Key_Of_Another_Object_That_Starts_With_The_Parameters_Name_Makes_It_The_Prefix()
    {
        // "Sort.Field" belongs to the filter; the parameter "sort" takes "Sort" for its prefix.
        Assert.Equal(["filter.Page=1", "filter.Order=Ascending", "filter.Sort.Field=name"], await Get("/query/crossed?Term=x&Sort.Field=name"));
        Assert.Equal(
            ["sort.Term=x", "filter.Page=1", "filter.Order=Ascending", "filter.Sort.Field=name"],
            await Get("/query/crossed?sort.Term=x&filter.Sort.Field=name"));
    }

    // ── Shapes of the object ──

    [Fact]
    public async Task A_Positional_Record_Is_Read_By_Its_Parameters_And_Their_Explicit_Names()
    {
        Assert.Equal(["range.Start=2026-01-01", "range.End=2026-01-31", "range.Order=Descending"], await Get("/query/range?from=2026-01-01&End=2026-01-31&Order=Descending"));
        Assert.Equal(["range.Order=Ascending"], await Get("/query/range?Start=2026-01-01"));
    }

    [Fact]
    public async Task A_Positional_Records_Parameter_Is_Asked_For_The_Name_Not_Its_Property()
    {
        // Search has its name on the property only: the binder does not see it.
        Assert.Equal(["named.Search=a"], await Get("/query/property-named?Search=a"));
        Assert.Empty(await Get("/query/property-named?q=a"));
        // Page has one on the parameter and another on the property: the parameter's counts.
        Assert.Equal(["named.Page=2"], await Get("/query/property-named?p=2"));
        Assert.Empty(await Get("/query/property-named?page=2"));
        Assert.Empty(await Get("/query/property-named?Page=2"));
        // Tag is no parameter of the constructor: it is set through its setter, under its own name.
        Assert.Equal(["named.Tag=x"], await Get("/query/property-named?t=x"));
    }

    [Fact]
    public async Task A_Record_With_A_Constructor_Without_Parameters_Is_Read_By_Its_Properties()
    {
        Assert.Equal(["named.Search=a"], await Get("/query/setter-named?q=a"));
        Assert.Empty(await Get("/query/setter-named?Search=a"));
        // The name on the parameter is not seen here.
        Assert.Equal(["named.Page=2"], await Get("/query/setter-named?Page=2"));
        Assert.Empty(await Get("/query/setter-named?p=2"));
    }

    [Fact]
    public async Task A_Struct_Member_Is_Never_Bound()
        => Assert.Equal(
            ["region=north", "place.Name=n", "place.At.X=0", "place.At.Y=0", "place.Region=north"],
            await Get("/query/places/north?Name=n&At.X=1&At.Y=2&Maybe.X=3"));

    [Fact]
    public async Task A_Struct_As_The_Object_Itself_Fails_The_Request()
    {
        // The test server hands the exception of the action's binding through.
        var failure = await Record.ExceptionAsync(() => _http.GetAsync("/query/point?X=1&Y=2"));

        Assert.NotNull(failure);
    }

    [Fact]
    public async Task A_Byte_Array_Is_Read_From_One_Base64_Value()
    {
        Assert.Equal(["region=north", "place.At.X=0", "place.At.Y=0", "place.Data[0]=1", "place.Data[1]=2", "place.Data[2]=3", "place.Region=north"], await Get("/query/places/north?Data=AQID"));
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/query/places/north?Data=1&Data=2&Data=3")).StatusCode);
    }

    [Fact]
    public async Task A_Member_With_A_Source_Of_Its_Own_Is_Not_Read_From_The_Query()
    {
        Assert.Equal(["region=north", "place.At.X=0", "place.At.Y=0", "place.Region=north"], await Get("/query/places/north?Tenant=t&X-Tenant=t&Region=south"));

        using var request = new HttpRequestMessage(HttpMethod.Get, "/query/places/north");
        request.Headers.Add("X-Tenant", "t");
        using var response = await _http.SendAsync(request);
        Assert.Equal(["region=north", "place.At.X=0", "place.At.Y=0", "place.Tenant=t", "place.Region=north"], (await response.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task A_Member_The_Clients_Cannot_Send_Still_Reads_Its_Key()
    {
        // The plain parameter's key is the member's too.
        Assert.Equal(["item.Version=1.2", "version=1.2"], await Get("/query/versioned?version=1.2"));
        Assert.Equal(["item.Name=n", "version=1.2"], await Get("/query/versioned?item.Name=n&version=1.2"));
    }

    // ── Plain parameters with an explicit name (#209) ──

    [Fact]
    public async Task A_Plain_Parameter_Is_Read_Under_Its_Explicit_Name_Only()
    {
        Assert.Equal(["orderId=5", "term=a", "count=2", "tags[0]=x", "tags[1]=y"], await Get("/query/orders/5/lines?q=a&n=2&tag=x&tag=y"));
        // Under the parameter's own name nothing is read; the required one is then missing.
        Assert.Equal(HttpStatusCode.BadRequest, (await _http.GetAsync("/query/orders/5/lines?term=a")).StatusCode);
        Assert.Equal(["orderId=5", "term=a"], await Get("/query/orders/5/lines?q=a&count=2&tags=x"));
    }

    [Fact]
    public async Task A_Header_Parameter_Is_Read_Under_Its_Explicit_Name()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/query/orders/5/lines?q=a");
        request.Headers.Add("X-Trace", "t");
        request.Headers.Add("trace", "wrong");
        using var response = await _http.SendAsync(request);

        Assert.Equal(["orderId=5", "term=a", "trace=t"], (await response.Content.ReadFromJsonAsync<string[]>())!);
    }

    [Fact]
    public async Task A_Plain_Parameters_Own_Name_Is_Free_For_An_Objects_Member()
    {
        // "Text" is the object's member; the plain parameter "text" reads "q".
        Assert.Equal(["search.Text=a", "text=b"], await Get("/query/plain-named?Text=a&q=b"));
        Assert.Equal(["search.Text=b"], await Get("/query/plain-named?text=b"));
    }

    [Fact]
    public async Task Inherited_Properties_Are_Read_Like_The_Objects_Own()
        => Assert.Equal(["search.Text=a", "search.Page=2"], await Get("/query/derived?Text=a&Page=2"));

    [Fact]
    public async Task An_Object_Is_Created_Even_When_No_Key_Is_Sent()
        => Assert.Empty(await Get("/query/optional"));

    private async Task<string[]> Get(string url)
    {
        using var response = await _http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"GET {url} was answered with {(int)response.StatusCode}: {body}");
        return (await response.Content.ReadFromJsonAsync<string[]>())!;
    }

    // ── Where a parameter with an explicit name is read from (#209) ──

    [Theory]
    // [ApiController] decides the source by the parameter's own name: a route placeholder of
    // that name makes it a route value, anything else a query value. The explicit name is then
    // the key in that source.
    [InlineData("/sources/a/9", "orderId=0")]
    [InlineData("/sources/a/9?id=7", "orderId=7")]
    [InlineData("/sources/b/9", "id=0")]
    [InlineData("/sources/b/9?x=7", "id=0")]
    [InlineData("/sources/c/9?id=7", "orderId=9")]
    [InlineData("/sources/d/9?id=7", "orderId=7")]
    // A plain controller has no source: the explicit name is looked up in the route, then in the query.
    [InlineData("/plain/a/9", "orderId=9")]
    [InlineData("/plain/a/9?id=7", "orderId=9")]
    [InlineData("/plain/b/9", "id=0")]
    [InlineData("/plain/b/9?x=7", "id=7")]
    [InlineData("/plain/c/9?id=7", "orderId=9")]
    [InlineData("/plain/d/9?id=7", "orderId=7")]
    [InlineData("/plain/e/9?size=3&id=7", "id=9|size=3")]
    public async Task The_Source_Of_A_Parameter_With_An_Explicit_Name(string url, string expected)
        => Assert.Equal(expected, string.Join("|", await Get(url)));

    [Theory]
    // Two parameters that read one key both get its first value.
    [InlineData("/sources/f?page=3", "p=3|page=3")]
    [InlineData("/sources/f?page=3&page=4", "p=3|page=3")]
    [InlineData("/sources/g/9", "orderId=9|id=9")]
    [InlineData("/sources/h?a%22b%5Cc%20d=v", "value=v")]
    public async Task Two_Parameters_That_Read_One_Key_And_A_Key_That_Is_No_Identifier(string url, string expected)
        => Assert.Equal(expected, string.Join("|", await Get(url)));

    // ── Objects the binder cannot create ──

    [Theory]
    // A record with two constructors that have parameters, and a class with none without.
    [InlineData("two?Search=a")]
    [InlineData("two")]
    [InlineData("only?Search=a")]
    [InlineData("only")]
    public async Task An_Object_Without_A_Constructor_The_Binder_Can_Use_Fails_The_Request(string url)
        => Assert.NotNull(await Record.ExceptionAsync(() => _http.GetAsync("/creation/" + url)));

    [Fact]
    public async Task A_Class_With_A_Constructor_Without_Parameters_Among_Others_Is_Created_Through_It()
        => Assert.Equal(["value.Search=a"], await Get("/creation/several?Search=a"));

    [Fact]
    public async Task A_Member_The_Binder_Cannot_Create_Fails_The_Request_Once_A_Key_Is_Under_It()
    {
        Assert.Equal(["value.Name=n"], await Get("/creation/holder?Name=n"));
        Assert.NotNull(await Record.ExceptionAsync(() => _http.GetAsync("/creation/holder?Name=n&Inner.Search=a")));
    }
}

/// <summary>A record with two public constructors that have parameters: the binder cannot choose.</summary>
public sealed record TwoConstructors(string? Search, int Page)
{
    public TwoConstructors(string? search)
        : this(search, 3)
    {
    }
}

/// <summary>A class, not a record, whose only constructor has parameters.</summary>
public sealed class OnlyWithArguments(string? search)
{
    public string? Search { get; set; } = search;
}

public sealed class SeveralConstructors
{
    public SeveralConstructors()
    {
    }

    public SeveralConstructors(string? search) => Search = search;

    public string? Search { get; set; }
}

public sealed class CreationHolder
{
    public string? Name { get; set; }

    public TwoConstructors? Inner { get; set; }
}

[Microsoft.AspNetCore.Mvc.ApiController]
[Microsoft.AspNetCore.Mvc.Route("creation")]
public sealed class CreationController : Microsoft.AspNetCore.Mvc.ControllerBase
{
    [Microsoft.AspNetCore.Mvc.HttpGet("two")]
    public string[] Two([Microsoft.AspNetCore.Mvc.FromQuery] TwoConstructors value) => QueryObjectEcho.Echo.Of(("value", value));

    [Microsoft.AspNetCore.Mvc.HttpGet("only")]
    public string[] Only([Microsoft.AspNetCore.Mvc.FromQuery] OnlyWithArguments value) => QueryObjectEcho.Echo.Of(("value", value));

    [Microsoft.AspNetCore.Mvc.HttpGet("several")]
    public string[] Several([Microsoft.AspNetCore.Mvc.FromQuery] SeveralConstructors value) => QueryObjectEcho.Echo.Of(("value", value));

    [Microsoft.AspNetCore.Mvc.HttpGet("holder")]
    public string[] Holder([Microsoft.AspNetCore.Mvc.FromQuery] CreationHolder value) => QueryObjectEcho.Echo.Of(("value", value));
}
