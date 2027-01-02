using System.Reflection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// Query and form objects that override a member of their base or hide it, against
/// <see cref="InlineBackends.OverriddenMembers"/>: the client compiles, sends the member once and
/// under the name the server reads, and asks for what the server demands. A record inherits the
/// property of its base where that one can hold the member, and else has one of its own.
/// </summary>
public sealed class OverriddenMemberRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.OverriddenMembers));

    /// <summary>What the server demands, and that it reads neither a hidden member nor a <c>[BindNever]</c> one.</summary>
    [Theory]
    [InlineData("GET", "tenancy", null, "400")]
    [InlineData("GET", "user", null, "400")]
    [InlineData("GET", "team", null, "400")]
    [InlineData("GET", "user?tenant=1&secret=2", null, """200 {"tenant":1,"secret":null,"id":null,"note":null}""")]
    [InlineData("GET", "period", null, "400")]
    [InlineData("GET", "period?from=2027-01-02", null, """200 {"from":"2027-01-02","to":null}""")]
    [InlineData("GET", "sized", null, """200 {"size":null}""")]
    [InlineData("GET", "measured", null, "400")]
    [InlineData("GET", "keyed", null, "400")]
    [InlineData("GET", "loose", null, """200 {"key":null,"text":null}""")]
    [InlineData("GET", "looser", null, """200 {"more":null,"key":null,"text":null}""")]
    [InlineData("GET", "worded?key=a", null, """200 {"key":"a","text":null}""")]
    [InlineData("GET", "renamed?q=a&search=b", null, """200 {"search":"a"}""")]
    [InlineData("POST", "user-form", "id=1", "400")]
    [InlineData("POST", "period-form", "to=2027-01-02", "400")]
    [InlineData("POST", "measured-form", "x=1", "400")]
    [InlineData("POST", "loose-form", "text=a", """200 {"key":null,"text":"a"}""")]
    [InlineData("POST", "report-form", "user.id=1", "400")]
    [InlineData("GET", "order-search?filter.text=a&filter.customer=3", null, """200 {"filter":{"customer":3,"text":"a"},"size":null}""")]
    [InlineData("GET", "price-search?filter=1.5", null, """200 {"filter":1.5,"size":null}""")]
    [InlineData("GET", "paging", null, "400")]
    [InlineData("GET", "fixed-paging?size=3&page=2", null, """200 {"size":50,"page":2}""")]
    [InlineData("GET", "owned?tenant=1&room=2", null, """200 {"tenant":null,"room":2}""")]
    [InlineData("GET", "deal", null, "400")]
    [InlineData("GET", "negotiable", null, """200 {"price":null}""")]
    [InlineData("GET", "queried?trace=a", null, """200 {"trace":"a"}""")]
    [InlineData("GET", "line", null, """200 {"key":null}""")]
    [InlineData("POST", "line-form", "x=1", """200 {"key":null}""")]
    [InlineData("GET", "lax", null, """200 {"level":null}""")]
    [InlineData("GET", "strict?id=1", null, "400")]
    public async Task Premise_The_Server_Binds_The_Member_Of_The_Class(string method, string path, string? form, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);

        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        using var request = new HttpRequestMessage(new HttpMethod(method), "api/members/" + path);
        if (form is not null)
            request.Content = new StringContent(form, System.Text.Encoding.UTF8, "application/x-www-form-urlencoded");

        using var response = await http.SendAsync(request);

        Assert.StartsWith(expected, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}", StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TenancyAsync", "Tenancy", "Tenant=1 Note=n", """{"tenant":1,"secret":null,"note":"n"}""")]
    [InlineData("UserTenancyAsync", "UserTenancy", "Tenant=1 Note=n Id=2", """{"tenant":1,"secret":null,"id":2,"note":"n"}""")]
    [InlineData("TeamTenancyAsync", "TeamTenancy", "Tenant=1 Team=3", """{"tenant":1,"team":3,"secret":null,"id":null,"note":null}""")]
    [InlineData("PeriodAsync", "OrderPeriod", "From=2027-01-02", """{"from":"2027-01-02","to":null}""")]
    [InlineData("SizedAsync", "Sized", "", """{"size":null}""")]
    [InlineData("MeasuredAsync", "Measured", "Size=4", """{"size":4}""")]
    [InlineData("KeyedAsync", "Keyed", "Key=5", """{"key":5,"text":null}""")]
    [InlineData("LooseAsync", "Loose", "Key=5 Text=t", """{"key":5,"text":"t"}""")]
    [InlineData("LooserAsync", "Looser", "Key=5 More=6", """{"more":6,"key":5,"text":null}""")]
    [InlineData("WordedAsync", "Worded", "Key=5", """{"key":"5","text":null}""")]
    [InlineData("RenamedAsync", "Renamed", "Search=s", """{"search":"s"}""")]
    [InlineData("UserFormAsync", "MembersUserFormForm", "Tenant=1 Id=2", """{"tenant":1,"secret":null,"id":2,"note":null}""")]
    [InlineData("PeriodFormAsync", "MembersPeriodFormForm", "From=2027-01-02 To=2027-02-03", """{"from":"2027-01-02","to":"2027-02-03"}""")]
    [InlineData("MeasuredFormAsync", "MembersMeasuredFormForm", "Size=4", """{"size":4}""")]
    [InlineData("LooseFormAsync", "MembersLooseFormForm", "Text=t", """{"key":null,"text":"t"}""")]
    [InlineData("WordedFormAsync", "MembersWordedFormForm", "Key=k", """{"key":"k","text":null}""")]
    // With a null the base's property has not, and with another type.
    [InlineData("LooseAsync", "Loose", "Text=t", """{"key":null,"text":"t"}""")]
    [InlineData("LooserAsync", "Looser", "More=6", """{"more":6,"key":null,"text":null}""")]
    [InlineData("WordedAsync", "Worded", "Key=k", """{"key":"k","text":null}""")]
    [InlineData("PriceSearchAsync", "PriceSearch", "Filter=1.5 Size=2", """{"filter":1.5,"size":2}""")]
    // Nothing asks for a member the class does not bind.
    [InlineData("FixedPagingAsync", "FixedPaging", "Page=2", """{"size":50,"page":2}""")]
    [InlineData("OwnedAsync", "Owned", "Room=2", """{"tenant":null,"room":2}""")]
    // One property of a text, whether the base or the class demands it.
    [InlineData("DealAsync", "Deal", "Price=7_EUR", """{"price":{"amount":7,"currency":"EUR"}}""")]
    [InlineData("NegotiableAsync", "Negotiable", "Price=7_EUR", """{"price":{"amount":7,"currency":"EUR"}}""")]
    [InlineData("NegotiableAsync", "Negotiable", "", """{"price":null}""")]
    [InlineData("PricedAsync", "Priced", "Price=7_EUR Note=n", """{"price":{"amount":7,"currency":"EUR"},"note":"n"}""")]
    [InlineData("QueriedAsync", "Queried", "Trace=a", """{"trace":"a"}""")]
    [InlineData("LineAsync", "Line", "", """{"key":null}""")]
    [InlineData("LineFormAsync", "MembersLineFormForm", "", """{"key":null}""")]
    // One record stands for both uses, so the stricter statement holds.
    [InlineData("LaxAsync", "Lax", "Level=1", """{"level":1}""")]
    [InlineData("StrictAsync", "Strict", "Level=1 Id=2", """{"id":2,"level":1}""")]
    // The property has the name the base gives it.
    [InlineData("SubletAsync", "Sublet", "Renter=1 Floor=2", """{"tenant":1,"floor":2}""")]
    public async Task What_Is_Sent_Arrives(string method, string type, string members, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);

        Assert.Equal(expected, (await Client.Value.ValueAsync(backend, "MembersClient", method, Create(type, members)))!.ToString());
    }

    [Fact]
    public async Task So_Are_The_Objects_In_A_Form()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        var form = Client.Value.Type("MembersReportFormForm").GetConstructors().Single()
            .Invoke([Create("UserTenancy", "Tenant=1 Id=2"), Create("Loose", "Key=5")]);

        Assert.Equal(
            """{"user":{"tenant":1,"secret":null,"id":2,"note":null},"loose":{"key":5,"text":null}}""",
            (await Client.Value.ValueAsync(backend, "MembersClient", "ReportFormAsync", form))!.ToString());
    }

    [Fact]
    public async Task So_Is_An_Object_Of_A_Derived_Type()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        var filter = Create("OrderWords", "Text=a Customer=3");
        var search = Client.Value.Type("OrderSearch").GetConstructors().Single().Invoke([filter, 5]);

        Assert.Equal(
            """{"filter":{"customer":3,"text":"a"},"size":5}""",
            (await Client.Value.ValueAsync(backend, "MembersClient", "OrderSearchAsync", search))!.ToString());
        // Code that has the base finds the object there as well.
        Assert.Same(filter, Client.Value.Type("Search").GetProperty("Filter")!.GetValue(search));
    }

    /// <summary>The serializer of the client writes and reads the property of the class, as the server's does.</summary>
    [Fact]
    public async Task So_Is_A_Member_In_Json()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        var line = Client.Value.Type("Line");
        var envelope = Client.Value.Type("Envelope`1").MakeGenericType(line);
        var sent = envelope.GetConstructors().Single().Invoke([Create("Line", "Key=3"), 1]);

        var answer = (await Client.Value.ValueAsync(backend, "MembersClient", "EnvelopeAsync", sent))!;

        Assert.IsType(envelope, answer);
        var data = envelope.GetProperty("Data", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetValue(answer)!;
        Assert.Equal((line, 3, 2), (data.GetType(), line.GetProperty("Key", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetValue(data), envelope.GetProperty("Code")!.GetValue(answer)));
        Assert.Same(data, Client.Value.Type("Envelope").GetProperty("Data")!.GetValue(answer));
    }

    /// <summary>A member the class writes otherwise than its base: a number as a string, an enum by its name.</summary>
    [Theory]
    [InlineData("ReadingAsync", "Reading", """{"count":5,"tint":1}""")]
    [InlineData("WrittenAsync", "Written", """{"tint":"Green","count":"5"}""")]
    public async Task A_Member_Is_Written_As_Its_Class_Says(string method, string type, string wire)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        var record = Client.Value.Type(type);
        var sent = record.GetConstructors().Single().Invoke([5, Enum.ToObject(Client.Value.Type("Tint"), 1)]);

        Assert.StartsWith("200 " + wire, await backend.SendAsync("POST", "/api/members/" + type.ToLowerInvariant(), wire), StringComparison.Ordinal);
        Assert.Equal(sent, await Client.Value.ValueAsync(backend, "MembersClient", method, sent));
    }

    /// <summary>
    /// A member with another name in JSON than the base's of the same C# name. The JSON has both,
    /// and the client's serializer as well: it must not take both for one parameter.
    /// </summary>
    [Fact]
    public async Task A_Member_Under_Another_Name_In_Json_Is_Next_To_The_Base_s()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        string Names(object record) => string.Join(" ", new[] { "Retitled", "Titled" }.Select(t => Client.Value.Type(t).GetProperty("Name", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetValue(record)));

        Assert.StartsWith("""200 {"full_name":"mine","name":"base","rank":3}""", await backend.SendAsync("GET", "/api/members/retitled"), StringComparison.Ordinal);
        var received = (await Client.Value.ValueAsync(backend, "MembersClient", "RetitledAsync"))!;
        Assert.Equal(("mine base", 3), (Names(received), received.GetType().GetProperty("Rank")!.GetValue(received)));

        // Without a value neither is sent, and the server keeps its own.
        Assert.Equal("mine base", Names((await Client.Value.ValueAsync(backend, "MembersClient", "ReissuedAsync", Create("Reissued", "Rank=2")))!));
        // A record that does not declare the member again has both as well.
        var sent = Create("Reissued", "Name=a Rank=2 Extra=x");
        var answered = (await Client.Value.ValueAsync(backend, "MembersClient", "ReissuedAsync", sent))!;
        Assert.Equal((sent, "a a"), (answered, Names(answered)));

        var raw = Client.Value.Type("Raw`1").MakeGenericType(typeof(object));
        var answer = (await Client.Value.ValueAsync(backend, "MembersClient", "RawAsync", raw.GetConstructors().Single().Invoke([5])))!;
        Assert.Equal("5 5", $"{raw.GetProperty("Data", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetValue(answer)} {Client.Value.Type("Raw").GetProperty("Data")!.GetValue(answer)}");
    }

    /// <summary>What a caller may leave out of a body, and what it then is, is what the class says.</summary>
    [Fact]
    public async Task A_Body_Has_The_Defaults_And_The_Demands_Of_The_Class()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);

        Assert.StartsWith("""200 {"size":100,"open":true,"order":null}""", await backend.SendAsync("POST", "/api/members/long-listing", "{}"), StringComparison.Ordinal);
        Assert.StartsWith("400", await backend.SendAsync("POST", "/api/members/ordered-listing", "{}"), StringComparison.Ordinal);
        Assert.Equal("Size=20 Order=null Open=false", Parameters("Listing"));
        Assert.Equal("Size=100 Order=null Open=true", Parameters("LongListing"));
        Assert.Equal("Size Order Open=false", Parameters("OrderedListing"));
        // A null that would be sent for the server's default, and a 0 under the name of the base's: the caller says it.
        Assert.Equal("Limit Count=3", Parameters("OrderQuota"));
        Assert.Equal("Key", Parameters("Renumbered"));

        static string Parameters(string type) => string.Join(" ", Client.Value.Type(type).GetConstructors().Single().GetParameters()
            .Select(p => p.Name + (!p.HasDefaultValue ? "" : "=" + (p.DefaultValue switch { null => "null", bool open => open ? "true" : "false", var value => value }))));
    }

    /// <summary>Of a member that two generic classes of a chain declare, the client has that of the derived one.</summary>
    [Fact]
    public async Task So_Has_A_Class_Of_Two_Generic_Levels()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.OverriddenMembers);
        var ids = Client.Value.Type("Ids").GetConstructors().Single().Invoke([new[] { 5, 6 }, 2]);

        Assert.Equal("""{"value":[5,6],"page":2}""", (await Client.Value.ValueAsync(backend, "MembersClient", "IdsAsync", ids))!.ToString());
        var answer = (await Client.Value.ValueAsync(backend, "MembersClient", "IdsBodyAsync", ids))!;
        Assert.Equal([5, 6], (IEnumerable<int>)answer.GetType().GetProperty("Value")!.GetValue(answer)!);
    }

    /// <summary>
    /// The record made by its constructor and its init properties: a member without a value here
    /// is null, and every one with a value has a place. A "_" in a value is a space.
    /// </summary>
    private static object Create(string type, string members)
    {
        var given = members.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(m => m.Split('=')).ToDictionary(m => m[0], m => m[1]);
        var constructor = Client.Value.Type(type).GetConstructors().Single();
        var values = constructor.GetParameters().Select(p => given.Remove(p.Name!, out var text) ? Parse(text, p.ParameterType) : null).ToArray();
        var record = constructor.Invoke(values);
        // What is left are init properties: that of the class before the one it hides.
        foreach (var (name, text) in given)
        {
            var property = record.GetType().GetProperties().Where(p => p.Name == name).OrderByDescending(p => p.DeclaringType == record.GetType()).First();
            property.SetValue(record, Parse(text, property.PropertyType));
        }
        return record;

        static object Parse(string text, Type type)
            => (Nullable.GetUnderlyingType(type) ?? type) is var plain && plain == typeof(DateOnly)
                ? DateOnly.Parse(text, System.Globalization.CultureInfo.InvariantCulture)
                : Convert.ChangeType(text.Replace('_', ' '), plain, System.Globalization.CultureInfo.InvariantCulture);
    }
}
