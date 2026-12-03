using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #302: a type the client has no definition for (a framework enum, <c>char</c>,
/// <c>IPAddress</c>, <c>Version</c>, <c>CultureInfo</c>) as a member of a query object or a form,
/// and in a form collection, follows the rule of a single query parameter: <c>unknown</c> where
/// the client's type holds it so (<c>SW4002</c>), <c>string</c> where the backend reads it from
/// its own text, sent as text either way. The client named such a type before, which it never
/// generates (TS2305). What the framework does is pinned by <c>FrameworkValueBindingTests</c> in
/// the .NET generator's tests.
/// </summary>
public sealed class FrameworkValueRoundTripTests
{
    private const string Backend = """
        using System.Collections;
        using System.Globalization;
        using System.Net;
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        public static class Show
        {
            public static string Of(object? value) => value switch
            {
                null => "null",
                string text => text,
                IDictionary map => "{" + string.Join(",", map.Keys.Cast<object>().Select(k => $"{Of(k)}={Of(map[k])}")) + "}",
                IEnumerable values => "[" + string.Join(" ", values.Cast<object>().Select(Of)) + "]",
                _ => value.ToString()!,
            };
        }

        public class Filter
        {
            public DayOfWeek? Day { get; set; }
            public List<DayOfWeek>? Days { get; set; }
            public char? Letter { get; set; }
            public IPAddress? Address { get; set; }
            public Version? Release { get; set; }
            public CultureInfo? Culture { get; set; }
            public Dictionary<string, IPAddress>? Hosts { get; set; }
            public override string ToString() => string.Join(" ", new object?[] { Day, Days, Letter, Address, Release, Culture, Hosts }.Select(Show.Of));
        }

        [ApiController, Route("api/values")]
        public class ValuesController : ControllerBase
        {
            [HttpGet("find")] public string[] Find([FromQuery] Filter filter) => [filter.ToString()];
            [HttpPost("upload")] public string[] Upload([FromForm] Filter filter) => [filter.ToString()];
            [HttpPost("days")] public string[] Days([FromForm] List<DayOfWeek>? days, [FromForm] DayOfWeek[]? more) => [Show.Of(days) + " " + Show.Of(more)];
            [HttpPost("address")] public string[] Address([FromForm] IPAddress address, [FromForm] CultureInfo? culture) => [Show.Of(address) + " " + Show.Of(culture)];
            // A form none of whose fields can be sent: the form parameter is never read.
            [HttpPost("nothing")] public string[] Nothing([FromForm] object? anything) => [];
        }
        """;

    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() => RecordedRequests.Generate(InlineBackend.Compile(Backend)));

    private static string File(string path) => Files.Value.First(f => f.RelativePath == path).Contents;

    private const string Script = """
        import { createValuesClient } from "./rest-client";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        async function main(): Promise<void> {
            const values = createValuesClient(adapter);
            const filter = { Day: "Tuesday", Days: ["Monday", 5], Letter: "x", Address: "10.0.0.1", Release: "1.2.3", Culture: "de-DE", Hosts: { a: "::1" } };
            console.log("RESULT " + JSON.stringify([values.find.url(filter), await ok(values.find(filter))]));
            console.log("RESULT " + JSON.stringify(await ok(values.upload({ day: "Sunday", days: ["Friday"], letter: "y", address: "::1", release: "4.5", culture: "fr-FR", hosts: { b: "10.0.0.2" } }))));
            console.log("RESULT " + JSON.stringify(await ok(values.days({ days: ["Monday", "Friday"], more: [6] }))));
            console.log("RESULT " + JSON.stringify(await ok(values.address({ address: "10.0.0.3", culture: "it-IT" }))));
        }

        void main();
        """;

    [TypeScriptFact]
    public async Task Each_Value_Is_Sent_As_Its_Text_And_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);

        var results = await ReplayedResponses.RoundTripAsync(Files.Value, Script, backend.Http);

        var actual = string.Join("\n", results.Select(r => r.GetRawText()));
        Assert.True(actual == """
            ["/api/values/find?Day=Tuesday&Days=Monday&Days=5&Letter=x&Address=10.0.0.1&Release=1.2.3&Culture=de-DE&Hosts%5B0%5D.Key=a&Hosts%5B0%5D.Value=%3A%3A1",["Tuesday [Monday Friday] x 10.0.0.1 1.2.3 de-DE {a=::1}"]]
            ["Sunday [Friday] y ::1 4.5 fr-FR {b=10.0.0.2}"]
            ["[Monday Friday] [Saturday]"]
            ["10.0.0.3 it-IT"]
            """, actual);
    }

    [Fact]
    public void No_Position_Names_A_Type_The_Client_Does_Not_Generate()
    {
        var rest = File("rest-client.ts");

        // A framework enum is unknown, as a single parameter of it is; a type the backend reads
        // from its own text is a string, in a form as in the query. Neither is a form of its members.
        Assert.Contains("async days(form: { days?: unknown[] | null | undefined; more?: unknown[] | null | undefined }", rest, StringComparison.Ordinal);
        Assert.Contains("async address(form: { address: string; culture?: string | null | undefined }", rest, StringComparison.Ordinal);
        Assert.Contains("async upload(form: { day?: unknown | null | undefined; days?: unknown[] | null | undefined; letter?: string | null | undefined; "
            + "address?: string | null | undefined; release?: string | null | undefined; culture?: string | null | undefined; hosts?: { [key: string]: string } | null | undefined }",
            rest, StringComparison.Ordinal);
        Assert.DoesNotContain("DayOfWeek", rest, StringComparison.Ordinal);
        Assert.Contains("export interface Filter {\n    Day?: unknown | null | undefined;", File("schema.ts"), StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public void The_Client_Type_Checks()
    {
        TypeScriptCheck.AssertTypeChecks(Files.Value.Select(f => (f.RelativePath, f.Contents)));
    }
}
