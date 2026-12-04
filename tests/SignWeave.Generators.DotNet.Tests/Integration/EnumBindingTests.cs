using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #311: which enum texts model binding reads, asked of a hosted backend
/// (<see cref="InlineBackends.EnumBinding"/>), and what the .NET client sends at every place.
/// MVC's default conversion reads the C# member name, in any case, and the number. It reads no
/// text of the JSON model: not an <c>[EnumMember]</c> value, not a <c>[JsonStringEnumMemberName]</c>,
/// not a name of the naming policy. System.Text.Json does not read <c>[EnumMember]</c> either, so
/// the JSON model has the policy's name for such a member, and no client ever holds its text.
/// An enum with a type converter of its own is read only through the converter.
/// </summary>
public sealed class EnumBindingTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.EnumBinding));

    private static async Task<string> Answer(InlineBackend backend, string method, string url, params (string Key, string Value)[] form)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (form.Length > 0)
            request.Content = new FormUrlEncodedContent(form.Select(p => new KeyValuePair<string, string>(p.Key, p.Value)));
        using var response = await backend.Http.SendAsync(request);
        return response.IsSuccessStatusCode ? (await response.Content.ReadAsStringAsync()).Trim('[', ']', '"') : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task Model_Binding_Reads_The_Member_Name_And_The_Number_And_No_Text_Of_The_Json_Model()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.EnumBinding);

        Assert.Equal(
            [
                // The JSON model: [EnumMember] is not read, the policy names the member.
                """{"l":"low","s":"x-fast","k":"next-day","a":"read, write"}""",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write",
                "400",
                "400",
                "400",
                "Low Fast NextDay Read, Write",
                "400",
                // A converter of the enum's own reads its own texts, and neither the name nor the number.
                "400",
                "400",
                "Dark",
                "400",
                "400",
                "Dark",
            ],
            [
                await backend.Http.GetStringAsync("/api/e/all"),
                await Answer(backend, "GET", "/api/e/q?l=Low&s=Fast&k=NextDay&a=Read,%20Write"),
                await Answer(backend, "GET", "/api/e/q?l=low&s=fast&k=nextday&a=read,write"),
                await Answer(backend, "GET", "/api/e/q?l=1&s=0&k=0&a=3"),
                await Answer(backend, "GET", "/api/e/q?l=lo&s=0&k=0&a=3"),
                await Answer(backend, "GET", "/api/e/q?l=1&s=x-fast&k=0&a=3"),
                await Answer(backend, "GET", "/api/e/q?l=1&s=0&k=next-day&a=3"),
                await Answer(backend, "POST", "/api/e/fo", ("L", "Low"), ("S", "0"), ("K", "NextDay"), ("A", "3")),
                await Answer(backend, "POST", "/api/e/fo", ("L", "lo")),
                await Answer(backend, "GET", "/api/e/shade?h=Dark"),
                await Answer(backend, "GET", "/api/e/shade?h=1"),
                await Answer(backend, "GET", "/api/e/shade?h=D"),
                await Answer(backend, "POST", "/api/e/shade", ("H", "Dark")),
                await Answer(backend, "POST", "/api/e/shade", ("H", "1")),
                await Answer(backend, "POST", "/api/e/shade", ("H", "D")),
            ]);
    }

    [Fact]
    public async Task The_Client_Sends_A_Text_Model_Binding_Reads_At_Every_Place()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.EnumBinding);
        var (l, s, k, a) = (client.Value("Level", "Low"), client.Value("Speed", "Fast"), client.Value("Kind", "NextDay"), client.Value("Access", "Read, Write"));
        var all = client.Create("All", l, s, k, a);
        var speeds = Typed(client.Type("Speed"), client.Value("Speed", "Fast"), client.Value("Speed", "Slow"));
        var kinds = Typed(client.Type("Kind"), client.Value("Kind", "NextDay"), client.Value("Kind", "PickUp"));
        var map = Map(client, ("Fast", "NextDay"), ("Slow", "PickUp"));

        string Got(string answer) => answer.Split(" → ")[1];
        Assert.Equal(
            [
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write 2",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write",
                "Fast,Slow NextDay,PickUp",
                "Fast=NextDay,Slow=PickUp",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write",
                "Low Fast NextDay Read, Write 1",
                "Fast=NextDay,Slow=PickUp",
            ],
            [
                Got(await client.CallAsync(backend, "EClient", "QAsync", l, s, k, a)),
                Got(await client.CallAsync(backend, "EClient", "OAsync", all)),
                Got(await client.CallAsync(backend, "EClient", "QNAsync", client.Create("Box", all, 2))),
                Got(await client.CallAsync(backend, "EClient", "RAsync", l, s, k, a)),
                Got(await client.CallAsync(backend, "EClient", "HAsync", l, s, k, a)),
                Got(await client.CallAsync(backend, "EClient", "LAsync", speeds, kinds)),
                Got(await client.CallAsync(backend, "EClient", "DAsync", map)),
                Got(await client.CallAsync(backend, "EClient", "FAsync", client.Create("EFForm", l, s, k, a))),
                Got(await client.CallAsync(backend, "EClient", "FOAsync", client.Create("EFOForm", l, s, k, a))),
                Got(await client.CallAsync(backend, "EClient", "FNAsync", client.Create("EFNForm", all, 1))),
                Got(await client.CallAsync(backend, "EClient", "FDAsync", client.Create("EFDForm", map))),
            ]);
    }

    [Fact]
    public async Task An_Enum_With_A_Type_Converter_Of_Its_Own_Is_Sent_As_Before_With_A_Warning()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.EnumBinding);
        var dark = client.Value("Shade", "Dark");

        // The client sends the member name in a query and the number in a form, as for any enum;
        // this converter reads neither. Only the converter knows its texts.
        Assert.Equal("400", await Refused(() => client.CallAsync(backend, "EClient", "QShadeAsync", dark)));
        Assert.Equal("400", await Refused(() => client.CallAsync(backend, "EClient", "FShadeAsync", client.Create("EFShadeForm", dark, null))));
        Assert.Contains("query.Add(\"h=\" + global::System.Uri.EscapeDataString(h.ToString()));", client.RestClients, StringComparison.Ordinal);

        Assert.Equal(
            [
                "SW2026 E.FShade 'h'",
                "SW2026 E.FShade 'hs'",
                "SW2026 E.QShade 'h'",
            ],
            client.Diagnostics.Where(d => d.Code == "SW2026").Select(d => $"{d.Code} {d.Subject} '{d.Message.Split('\'')[1]}'").Order(StringComparer.Ordinal));
        Assert.All(client.Diagnostics.Where(d => d.Code == "SW2026"), d => Assert.Contains("own type converter 'Backend.ShadeConverter'", d.Message, StringComparison.Ordinal));
    }

    private static async Task<string> Refused(Func<Task<string>> call)
    {
        try
        {
            return await call();
        }
        catch (Exception error) when (error.GetBaseException().Message.Contains("400", StringComparison.Ordinal))
        {
            return "400";
        }
    }

    private static object Typed(Type element, params object[] values)
    {
        var list = (System.Collections.IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(element))!;
        foreach (var value in values)
            list.Add(value);
        return list;
    }

    private static object Map(InlineDotNetClient client, params (string Key, string Value)[] entries)
    {
        var map = (System.Collections.IDictionary)Activator.CreateInstance(typeof(Dictionary<,>).MakeGenericType(client.Type("Speed"), client.Type("Kind")))!;
        foreach (var (key, value) in entries)
            map.Add(client.Value("Speed", key), client.Value("Kind", value));
        return map;
    }
}
