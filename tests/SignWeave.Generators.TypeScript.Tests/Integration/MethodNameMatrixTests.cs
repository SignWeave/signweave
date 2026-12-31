using SignWeave.Core.IR;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #270: whatever an action, a hub method, an event, a controller or a hub is called, the plain
/// TypeScript client compiles, and a caller calls it by that name (<see cref="MethodNameMatrix"/>).
/// </summary>
public sealed class MethodNameMatrixTests
{
    private static IEnumerable<(string, string)> Plain(Model model)
        => TypeScriptGenerator.Generate(model, new GeneratorOptions { GeneratorVersion = "0.1.0-test", EmitBanner = false }).Select(f => (f.RelativePath, f.Contents));

    [TypeScriptFact]
    public void Every_Name_Compiles()
    {
        var failures = MethodNameMatrix.Failures(MethodNameMatrix.Cases(MethodNameMatrix.Words), Plain);

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [TypeScriptFact]
    public void A_Method_Called_New_Is_Called_By_Its_Name()
    {
        // The interface quotes the name, so that it is a method and no construct signature; a
        // caller writes client.new() all the same.
        var files = Plain(MethodNameMatrix.Action("New")).ToList();
        var interfaceLine = files.Single(f => f.Item1 == "rest-client.ts").Item2.Split('\n').Single(l => l.TrimStart().StartsWith("\"new\"(", StringComparison.Ordinal));
        Assert.StartsWith("    \"new\"(id: number", interfaceLine, StringComparison.Ordinal);

        TypeScriptCheck.AssertTypeChecks([.. files, ("use.ts", """
            import { createBackendClient } from "./client";
            const client = createBackendClient({ baseUrl: "http://localhost" });
            export const call = (): Promise<unknown> => client.rest.m.new(1, { q: null });
            """)]);
    }

    [TypeScriptFact]
    public void A_Controller_Called_Proto_Is_A_Member_Of_Rest_And_Not_Its_Prototype()
    {
        // An object literal's "__proto__: value" sets the object's prototype instead of a member.
        var output = TypeScriptCheck.Run([.. Plain(MethodNameMatrix.Controller("__proto__")), ("main.ts", """
            import { createBackendClient } from "./client";
            const rest = createBackendClient({ baseUrl: "http://localhost" }).rest;
            console.log(Object.getPrototypeOf(rest) === Object.prototype, Object.keys(rest).join(","), typeof rest.__proto__.a);
            """)], "main.ts");

        Assert.Equal("true __proto__ function", output.Trim());
    }

    [TypeScriptFact]
    public void Url_Works_Whatever_The_Names_Of_The_Action_And_Its_Parameters()
    {
        // #272: an action called url has a url of its own; a parameter called url, adapter or
        // queryString hides nothing url uses; and the names a function object has itself (name,
        // length, call, apply, bind) are members of the client object, not of the function.
        string Run(Model model, string call) => TypeScriptCheck.Run([.. Plain(model), ("main.ts", $$"""
            import { createBackendClient } from "./client";
            const m = createBackendClient({ baseUrl: "http://h.test" }).rest.m;
            console.log({{call}});
            """)], "main.ts").Trim();

        Assert.Equal("http://h.test/api/m/a/1?q=x", Run(MethodNameMatrix.Action("url"), "m.url.url(1, { q: \"x\" })"));
        Assert.Equal("http://h.test/api/m/a/1?url=x", Run(MethodNameMatrix.QueryParameter("url"), "m.a.url(1, { url: \"x\" })"));
        Assert.Equal("http://h.test/api/m/a/1?adapter=x", Run(MethodNameMatrix.QueryParameter("adapter"), "m.a.url(1, { adapter: \"x\" })"));
        Assert.Equal("http://h.test/api/m/a/1?queryString=x", Run(MethodNameMatrix.QueryParameter("queryString"), "m.a.url(1, { queryString: \"x\" })"));
        foreach (var word in new[] { "name", "length", "call", "apply", "bind" })
            Assert.Equal($"function http://h.test/api/m/a/2?q=y", Run(MethodNameMatrix.Action(word), $"typeof m.{word}, m.{word}.url(2, {{ q: \"y\" }})"));
        Assert.Equal("undefined http://h.test/api/m/a/3?q=z", Run(MethodNameMatrix.Stream("name"), "typeof (m.name as unknown as { call?: unknown }).call, m.name.url(3, { q: \"z\" })"));
    }

    [TypeScriptFact]
    public void A_Method_Called_Then_Does_Not_Make_A_Client_Thenable()
    {
        // #287: an object with a then method is a thenable: await calls it, and an async function
        // that returns such a client never resolves. The method is then_, and the hub method too.
        var model = MethodNameMatrix.HubMethod("Then");
        model = model with { Rest = MethodNameMatrix.Action("Then").Rest };
        var output = TypeScriptCheck.Run([.. Plain(model), ("main.ts", """
            import { createBackendClient } from "./client";
            import { createMHubClient } from "./hub-client";
            import type { HubConnection } from "@microsoft/signalr";
            async function main(): Promise<void> {
                const client = createBackendClient({ baseUrl: "http://localhost" });
                const rest = await (async () => client.rest.m)();
                const hub = await (async () => createMHubClient({} as HubConnection))();
                console.log(typeof rest.then_, "then" in rest, typeof hub.then_, "then" in hub);
            }
            void main();
            """)], "main.ts");

        Assert.Equal("function false function false", output.Trim());

        // The doc of each says why, so a search for then finds then_.
        var files = Plain(model).ToDictionary(f => f.Item1, f => f.Item2);
        Assert.Contains("/** Action Then of the backend. Named then_ here because a method then would make the client a thenable, which await calls. */", files["rest-client.ts"], StringComparison.Ordinal);
        Assert.Contains("/** Hub method Then of the backend. Named then_ here because a method then would make the client a thenable, which await calls. */", files["hub-client.ts"], StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void A_Hub_Method_Named_Like_The_Subscription_Of_An_Event_Gets_A_Trailing_Underscore()
    {
        // The subscriptions keep on<Event>; the method is a member of its own, and SignalR still
        // calls it by its name.
        var hub = Plain(MethodNameMatrix.HubMethod("OnGot")).Single(f => f.Item1 == "hub-client.ts").Item2;

        Assert.Contains("    onGot_(item: Item): Promise<Item>;", hub, StringComparison.Ordinal);
        Assert.Contains("    onGot(handler: (item: Item) => void): Unsubscribe;", hub, StringComparison.Ordinal);
        Assert.Contains("return connection.invoke<Item>(\"OnGot\", item);", hub, StringComparison.Ordinal);
    }
}
