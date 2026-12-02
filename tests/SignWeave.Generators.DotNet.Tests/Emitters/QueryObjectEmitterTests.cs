using SignWeave.Generators.DotNet.Tests.Integration;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #29, ADR 0031: the code the .NET client has for a query object. The client is generated from
/// <c>QueryObjectEcho.cs</c>; <see cref="QueryObjectRoundTripTests"/> takes it to a model binder.
/// </summary>
public sealed class QueryObjectEmitterTests
{
    private const string Escape = "global::System.Uri.EscapeDataString";
    private const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";

    private static readonly Lazy<string> Client = new(() =>
        QueryObjectRoundTripTests.Backend.Generate().Single(f => f.RelativePath == "Rest/RestClients.cs").Contents.Replace("\r\n", "\n"));

    [Fact]
    public void The_Object_Is_One_Parameter_Of_The_Method()
    {
        Assert.Contains("Task<string[]> ItemsAsync(ItemFilter filter, global::System.Threading.CancellationToken ct = default);", Client.Value);
        Assert.Contains("Task<string[]> OptionalAsync(Paging? paging = null, global::System.Threading.CancellationToken ct = default);", Client.Value);
        Assert.Contains("Task<string[]> MixedAsync(Paging paging, int? page = null, string? text = null, global::System.Threading.CancellationToken ct = default);", Client.Value);
    }

    [Fact]
    public void Each_Member_That_Is_Not_Null_Adds_A_Pair_Under_Its_Key()
        => Assert.Contains(
            $$"""
                    var query = new global::System.Collections.Generic.List<string>();
                    if (paging is not null)
                    {
                        if (paging.Page is not null)
                            query.Add("f.Page=" + {{Escape}}(paging.Page.Value.ToString({{Invariant}})));
                        if (paging.Size is not null)
                            query.Add("f.Size=" + {{Escape}}(paging.Size.Value.ToString({{Invariant}})));
                    }
            """.Replace("\r\n", "\n"),
            Client.Value);

    [Fact]
    public void A_Value_Is_Written_As_A_Plain_Query_Value_Is()
    {
        // A value that is never null needs no check; an enum is written by its member name.
        Assert.Contains($"            query.Add(\"Page=\" + {Escape}(filter.Page.ToString({Invariant})));", Client.Value);
        Assert.Contains($"            query.Add(\"Order=\" + {Escape}(filter.Order.ToString()));", Client.Value);
        Assert.Contains($"                query.Add(\"Since=\" + {Escape}(filter.Since.Value.ToString(\"O\", {Invariant})));", Client.Value);
        Assert.Contains($"                query.Add(\"Day=\" + {Escape}(filter.Day.Value.ToString(\"yyyy-MM-dd\", {Invariant})));", Client.Value);
        // The key is the explicit name, not the member's.
        Assert.Contains($"                query.Add(\"q=\" + {Escape}(filter.Search));", Client.Value);
        Assert.Contains($"                query.Add(\"max-price=\" + {Escape}(filter.MaxPrice.Value.ToString({Invariant})));", Client.Value);
    }

    [Fact]
    public void A_Collection_Adds_A_Pair_Per_Element_And_A_Nested_Object_Its_Members()
    {
        Assert.Contains(
            $$"""
                        if (filter.Orders is not null)
                            foreach (var __item in filter.Orders)
                                query.Add("Orders=" + {{Escape}}(__item.ToString()));
                        if (filter.Sort is not null)
                        {
                            if (filter.Sort.Field is not null)
                                query.Add("Sort.Field=" + {{Escape}}(filter.Sort.Field));
                            if (filter.Sort.Order is not null)
                                query.Add("Sort.Order=" + {{Escape}}(filter.Sort.Order.Value.ToString()));
                        }
            """.Replace("\r\n", "\n"),
            Client.Value);
    }

    [Fact]
    public void A_Member_That_Is_Not_Sent_Is_Not_Read()
    {
        Assert.DoesNotContain("filter.Computed", Client.Value);
        Assert.DoesNotContain("filter.Internal", Client.Value);
        Assert.DoesNotContain("filter.Secret", Client.Value);
        Assert.DoesNotContain("filter.Sorts", Client.Value);
        // A dictionary of values is sent, as numbered pairs (#290).
        Assert.Contains("foreach (var __entry in filter.Labels)", Client.Value);
    }
}
