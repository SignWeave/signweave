using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #276: model binding never binds a struct member of a query object (it sets the members of a
/// copy), so such a member is not part of the request type, with warning <c>SW2007</c>; a member
/// whose type is a class is sent by its members in dot notation. What the framework does is
/// pinned by <c>StructMemberBindingTests</c> in the .NET generator's tests.
/// </summary>
public sealed class StructMemberRoundTripTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public struct Point { public int X { get; set; } public int Y { get; set; } }
        public class Box { public int X { get; set; } public int Y { get; set; } }
        public class ShapeFilter { public Point P { get; init; } public Point? Q { get; init; } public Box B { get; init; } = new(); public int Z { get; init; } }

        [ApiController, Route("api/shapes")]
        public class ShapesController : ControllerBase
        {
            [HttpGet] public string[] Find([FromQuery] ShapeFilter filter) => [$"{filter.B.X},{filter.B.Y} {filter.Z}"];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    [Fact]
    public void A_Struct_Member_Is_Not_Part_Of_The_Request_Type()
    {
        var schema = Files.Value.First(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface ShapeFilter {\n    B?: Box | undefined;\n    Z?: number | undefined;\n}", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("interface Point", schema, StringComparison.Ordinal);
    }

    private const string Script = """
        import { createShapesClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const shapes = createShapesClient(adapter);
            console.log("RESULT " + JSON.stringify(await ok(shapes.find({ B: { X: 1, Y: 2 }, Z: 3 }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task A_Class_Member_Is_Sent_By_Its_Members()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        Assert.Equal(["""["1,2 3"]"""], results.Select(r => r.GetRawText()));
    }
}
