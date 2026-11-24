using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #163, ADR 0029: behind a route constraint the generated TypeScript client writes an enum in
/// the form that passes it, the member's number or its name. The backend
/// (<c>IntegerEnumEcho.ColoursController</c>) writes the enum as a number, so TypeScript holds the
/// number and sends it as it is where the constraint does not decide.
/// </summary>
public sealed class EnumRouteConstraintRoundTripTests
{
    // schema.ts declares an enum that is a number as a `const enum`, which the compiler refuses
    // under erasableSyntaxOnly. That is not what these tests are about, so the enum is made an
    // ambient declaration here, which that option allows.
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate("IntegerEnumEcho.cs")
        .Select(file => new EmittedFile(file.RelativePath, file.Contents.Replace("export const enum", "export declare const enum")))
        .ToList());

    private const string Script = """
        import { createColoursClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { Colour } from "./schema";

        const colours = createColoursClient(adapter);

        async function main(): Promise<void> {
            await colours.plain(Colour.Green);
            await colours.number(Colour.Green);
            await colours.short(Colour.Green);
            await colours.digits(Colour.Green);
            await colours.alpha(Colour.Green);
            await colours.long(Colour.Green);
            await colours.caps(Colour.Green);
            // A number without a member has no name: it is sent as it is, and the route refuses it.
            await colours.alpha(7 as Colour);
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task An_Enum_Is_Written_In_The_Form_That_Passes_The_Constraint()
    {
        var requests = RecordedRequests.Record(Files.Value, Script);
        await using var app = await RecordedRequests.HostAsync(services => services.AddControllers());
        var http = app.GetTestClient();

        Assert.Equal(
            [
                // No constraint: the number TypeScript holds.
                "/colours/plain/1",
                // Only the numbers pass.
                "/colours/number/1",
                "/colours/short/1",
                "/colours/digits/1",
                // Only the names pass.
                "/colours/alpha/Green",
                "/colours/long/Green",
                "/colours/caps/Green",
                "/colours/alpha/7",
            ],
            requests.Select(r => r.Url));
        foreach (var request in requests.Take(7))
            Assert.Equal(["Green"], await request.SendAsync(http));
    }

    [Fact]
    public void A_Lookup_By_Number_Names_The_Members_For_A_Route_Only_A_Name_Passes()
    {
        var client = Files.Value.First(f => f.RelativePath == "rest-client.ts").Contents;

        Assert.Contains(
            "const __ColourNumberMemberNames: ReadonlyMap<unknown, string> = new Map<unknown, string>([[0, \"Red\"], [1, \"Green\"], [2, \"Blue\"]]);", client);
        Assert.Contains("path: `/colours/alpha/${pathSegment(\"colour\", __ColourNumberMemberNames.get(colour) ?? colour)}`,", client);
        Assert.Contains("path: `/colours/plain/${pathSegment(\"colour\", colour)}`,", client);
        Assert.Contains("path: `/colours/number/${pathSegment(\"colour\", colour)}`,", client);
    }
}
