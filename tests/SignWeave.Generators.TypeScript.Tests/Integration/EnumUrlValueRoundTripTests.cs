using Microsoft.AspNetCore.TestHost;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #163, ADR 0029: a TypeScript client holds an enum value by its JSON wire name, and writes it
/// into a path, a query or a form by its C# member name, which is what model binding reads. The
/// backend writes enums in snake_case, and one member has a <c>[JsonStringEnumMemberName]</c>.
/// </summary>
public sealed class EnumUrlValueRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate("EnumValueEcho.cs"));

    private const string Script = """
        import { createDeliveriesClient } from "./rest-client";
        import { adapter } from "./recorder";

        const deliveries = createDeliveriesClient(adapter);

        async function main(): Promise<void> {
            await deliveries.byPath("next_day");
            await deliveries.byConstrainedPath("pick-up");
            await deliveries.byQuery({ kind: "next_day", other: "pick-up", list: ["standard", "next_day"] });
            await deliveries.byQuery({ kind: "standard" });
            await deliveries.byQuery({ kind: "pick-up", other: null, list: [] });
            await deliveries.byForm({ kind: "pick-up", list: ["next_day", "standard"] });
            await deliveries.byNumber("next_day");
            await deliveries.byRange("pick-up");
            await deliveries.byRange();
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Enum_Value_Arrives_As_The_Member_That_Was_Passed()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var app = await RecordedRequests.HostAsync(EnumValueEcho.Startup.Configure);
        var http = app.GetTestClient();

        var echoed = new List<string[]>();
        foreach (var request in requests)
            echoed.Add(await request.SendAsync(http));

        Assert.Equal(
            [
                "GET /deliveries/by/NextDay",
                "GET /deliveries/letters/PickUp",
                "GET /deliveries?kind=NextDay&other=PickUp&list=Standard&list=NextDay",
                "GET /deliveries?kind=Standard",
                "GET /deliveries?kind=PickUp",
                "POST /deliveries/form",
                // A constraint only a number satisfies: the member's number.
                "GET /deliveries/number/1",
                "GET /deliveries/ranged/2",
                "GET /deliveries/ranged",
            ],
            requests.Select(r => r.Method + " " + r.Url));
        Assert.Equal(
            [
                ["NextDay"],
                ["PickUp"],
                ["NextDay", "PickUp", "Standard", "NextDay"],
                ["Standard", "none"],
                ["PickUp", "none"],
                ["PickUp", "NextDay", "Standard"],
                ["NextDay"],
                ["PickUp"],
                ["none"],
            ],
            echoed);
    }

    [Fact]
    public void The_Client_Looks_Up_The_Member_Name_Wherever_It_Writes_An_Enum_Into_A_Url_Or_A_Form()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains(
            "const __DeliveryMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[\"standard\", \"Standard\"], [\"next_day\", \"NextDay\"], [\"pick-up\", \"PickUp\"]]);",
            client);

        Assert.Contains("path: `/deliveries/by/${pathSegment(\"kind\", __DeliveryMemberNames.get(kind) ?? kind)}`,", client);
        Assert.Contains("kind: params?.kind == null ? undefined : __DeliveryMemberNames.get(params.kind) ?? String(params.kind),", client);
        Assert.Contains("list: params?.list == null ? undefined : params.list.map((v) => __DeliveryMemberNames.get(v) ?? String(v)),", client);
        Assert.Contains("__form.append(\"kind\", __DeliveryMemberNames.get(form.kind) ?? String(form.kind));", client);
        Assert.Contains("for (const __value of form.list ?? []) __form.append(\"list\", __DeliveryMemberNames.get(__value) ?? String(__value));", client);
    }
}
