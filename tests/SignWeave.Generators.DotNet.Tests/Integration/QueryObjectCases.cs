namespace QueryObjectEcho;

/// <summary>
/// The calls the round-trip tests of #29 make against <see cref="QueryController"/>, in order:
/// the request a client has to send for each, and what the action answers. The .NET and the
/// TypeScript tests make the same calls with their generated client and compare with this one
/// table, so both clients send the same query for the same input.
/// </summary>
/// <remarks>
/// Where it is not said otherwise, a filter has <c>Page = 1</c> and <c>Order = Ascending</c>,
/// its two values that are never null.
/// </remarks>
public static class QueryObjectCases
{
    public sealed record Case(string Label, string Url, string[] Echo);

    public static IReadOnlyList<Case> All { get; } =
    [
        new("values",
            "/query/items?Text=a%20b%26c&Page=2&Size=10&Order=Descending&Owner=3f2504e0-4f89-11d3-9a0c-0305e82c3301&MinPrice=1234.5"
            + "&Since=2026-10-10T12%3A30%3A15.1234567Z&Day=2026-10-10&CreatedAfter=2026-01-02T03%3A04%3A05.0000000%2B00%3A00",
            [
                "filter.Text=a b&c", "filter.Page=2", "filter.Size=10", "filter.Order=Descending", "filter.Owner=3f2504e0-4f89-11d3-9a0c-0305e82c3301",
                "filter.MinPrice=1234.5", "filter.Since=2026-10-10T12:30:15.1234567Z Utc", "filter.Day=2026-10-10",
                "filter.CreatedAfter=2026-01-02T03:04:05.0000000+00:00", "filter.Computed=computed from a b&c",
            ]),
        new("nothing but what is never null",
            "/query/items?Page=1&Order=Ascending",
            ["filter.Page=1", "filter.Order=Ascending"]),
        new("an enum whose wire name is not its member name",
            "/query/items?Page=1&Order=Unsorted&Orders=Descending&Orders=Unsorted",
            ["filter.Page=1", "filter.Order=Unsorted", "filter.Orders[0]=Descending", "filter.Orders[1]=Unsorted"]),
        new("collections of values",
            "/query/items?Page=1&Order=Ascending&Tags=x&Tags=y%20z&Marks=m",
            ["filter.Page=1", "filter.Order=Ascending", "filter.Tags[0]=x", "filter.Tags[1]=y z", "filter.Marks[0]=m"]),
        new("nested objects",
            "/query/items?Page=1&Order=Ascending&Sort.Field=name&Sort.Order=Descending&Fixed.Field=f",
            ["filter.Page=1", "filter.Order=Ascending", "filter.Sort.Field=name", "filter.Sort.Order=Descending", "filter.Fixed.Field=f"]),
        new("explicit names",
            "/query/items?Page=1&Order=Ascending&q=s&max-price=9.5&ref=r",
            ["filter.Page=1", "filter.Order=Ascending", "filter.Search=s", "filter.MaxPrice=9.5", "filter.Reference=r"]),
        new("members that are not sent, and a dictionary, which is (#290)",
            "/query/items?Page=1&Order=Ascending&Labels%5B0%5D.Key=k&Labels%5B0%5D.Value=v",
            ["filter.Page=1", "filter.Order=Ascending", "filter.Labels[k]=v"]),
        new("an optional object that is not passed",
            "/query/optional",
            []),
        new("an optional object",
            "/query/optional?Page=3",
            ["paging.Page=3"]),
        new("a parameter with an explicit name",
            "/query/named?f.Page=2&f.Size=5",
            ["paging.Page=2", "paging.Size=5"]),
        new("two objects with the same keys",
            "/query/two?first.Page=1&second.Page=2&second.Size=5",
            ["first.Page=1", "second.Page=2", "second.Size=5"]),
        new("two objects with the same keys, the first one empty",
            "/query/two?second.Page=2",
            ["second.Page=2"]),
        new("an object and a plain parameter with the same key",
            "/query/mixed?paging.Size=5&page=2&text=t",
            ["paging.Size=5", "page=2", "text=t"]),
        new("a member with the parameter's name",
            "/query/self?term.Term=x&term.Limit=3",
            ["term.Term=x", "term.Limit=3"]),
        new("a parameter with the name of another object's member",
            "/query/crossed?sort.Term=x&filter.Page=1&filter.Order=Ascending&filter.Sort.Field=name",
            ["sort.Term=x", "filter.Page=1", "filter.Order=Ascending", "filter.Sort.Field=name"]),
        new("a positional record",
            "/query/range?from=2026-01-01&End=2026-01-31&Order=Descending",
            ["range.Start=2026-01-01", "range.End=2026-01-31", "range.Order=Descending"]),
        new("inherited members",
            "/query/derived?Page=2&Text=a",
            ["search.Text=a", "search.Page=2"]),
        new("next to a path value and a plain query value",
            "/query/7/items?Page=2&order=Descending",
            ["id=7", "paging.Page=2", "order=Descending"]),
        new("a positional record with a name on a property",
            "/query/property-named?Search=a&p=2&t=x",
            ["named.Search=a", "named.Page=2", "named.Tag=x"]),
        new("a record that is read through its setters",
            "/query/setter-named?q=a&Page=2",
            ["named.Search=a", "named.Page=2"]),
        // The structs (At, Maybe) and the members with a source of their own (Tenant, Region)
        // are passed and not sent; the bytes are one Base64 value.
        new("a byte array, structs and members with another source",
            "/query/places/north?Name=n&Data=AQID",
            ["region=north", "place.Name=n", "place.At.X=0", "place.At.Y=0", "place.Data[0]=1", "place.Data[1]=2", "place.Data[2]=3", "place.Region=north"]),
        new("a member that is not sent has the key of a plain parameter",
            "/query/versioned?item.Name=n&version=1.2",
            ["item.Name=n", "version=1.2"]),
        // #209: a plain parameter is sent under its explicit name.
        new("a plain parameter with an explicit name next to an object",
            "/query/plain-named?Text=a&q=b",
            ["search.Text=a", "text=b"]),
        new("explicit names on a path parameter and on plain parameters",
            "/query/orders/5/lines?q=a&n=2&tag=x&tag=y",
            ["orderId=5", "term=a", "count=2", "tags[0]=x", "tags[1]=y", "trace=t9"]),

        // #209: where a parameter with an explicit name is read from. Under [ApiController]
        // the parameter's own name decides the source.
        new("api: the explicit name is a placeholder, the own name is not",
            "/sources/a/7?id=7",
            ["orderId=7"]),
        // Read from the route under a name no placeholder has: the value fills the placeholder
        // of the parameter's own name and never arrives.
        new("api: the own name is a placeholder, the explicit name is not",
            "/sources/b/7",
            ["id=0"]),
        new("api: a route value under an explicit name",
            "/sources/c/7",
            ["orderId=7"]),
        new("api: a query value under the name of a placeholder",
            "/sources/d/7?id=7",
            ["orderId=7"]),
        // The second parameter is no parameter of the client method; the action gets the first one's value for both.
        new("api: two parameters read one query key",
            "/sources/f?page=3",
            ["p=3", "page=3"]),
        new("api: two parameters read one route value",
            "/sources/g/9",
            ["orderId=9", "id=9"]),
        new("api: a key that is no identifier",
            "/sources/h?a%22b%5Cc%20d=v",
            ["value=v"]),
        // A plain controller looks the explicit name up in the route, then in the query.
        new("plain: the explicit name is a placeholder, the own name is not",
            "/plain/a/7",
            ["orderId=7"]),
        new("plain: the own name is a placeholder, the explicit name is not",
            "/plain/b/7?x=7",
            ["id=7"]),
        new("plain: a route value under an explicit name",
            "/plain/c/7",
            ["orderId=7"]),
        new("plain: a query value under the name of a placeholder",
            "/plain/d/7?id=7",
            ["orderId=7"]),
        new("plain: no attribute at all",
            "/plain/e/9?size=3",
            ["id=9", "size=3"]),
    ];
}
