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
        => TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false }).Select(f => (f.RelativePath, f.Contents));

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
            export const call = (): Promise<unknown> => client.rest.m.new(1, null);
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
