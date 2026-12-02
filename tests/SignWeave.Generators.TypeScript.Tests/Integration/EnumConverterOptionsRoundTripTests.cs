using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #233 for the TypeScript client, against a hosted backend whose options have a
/// <c>JsonStringEnumConverter&lt;T&gt;</c> (<see cref="InlineBackends.EnumConverters"/>): the
/// enum's type is the names that converter writes, and the backend, which refuses a number and
/// a name of another policy, reads what the client sends. What the backend writes is pinned by
/// the test of the same name in the .NET generator's tests.
/// </summary>
public sealed class EnumConverterOptionsRoundTripTests
{
    // The literals are checked against the generated types by the compiler: __COLOUR__ is the
    // name where the general converter is there, and the member's number where it is not.
    private const string Script = """
        import { createJobsClient } from "./rest-client";
        import type { Job, Priority } from "./schema";
        import { adapter } from "./recorder";
        import { ok } from "./runtime/http-adapter";

        const jobs = createJobsClient(adapter);
        const low: Priority = "very_low";
        const job: Job = { priority: "very_high", colour: __COLOUR__, asWritten: "VeryLow" };

        async function main() {
            const calls = [() => ok(jobs.get()), () => ok(jobs.echo(job))];
            for (const call of calls) console.log("RESULT " + JSON.stringify(await call()));
            if (low !== "very_low") throw new Error();
        }
        main();
        """;

    [TypeScriptTheory]
    [InlineData(InlineBackends.OneEnumConverter, "0", "1")]
    [InlineData(InlineBackends.OneEnumConverterBeforeTheGeneralOne, "\"darkRed\"", "\"paleGreen\"")]
    public async Task The_Client_Is_Typed_With_And_Sends_The_Names_Of_That_Converter(string converters, string darkRed, string paleGreen)
    {
        var source = InlineBackends.EnumConverters(converters);
        await using var backend = await InlineBackend.HostAsync(source);
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));

        var schema = files.First(f => f.RelativePath == "schema.ts").Contents;
        Assert.Contains("export type Priority = \"very_low\" | \"very_high\";", schema);

        var results = await ReplayedResponses.RoundTripAsync(files, Script.Replace("__COLOUR__", darkRed, StringComparison.Ordinal), backend.Http);

        Assert.Equal(2, results.Count);
        Assert.Equal($$"""{"priority":"very_low","colour":{{paleGreen}},"asWritten":"VeryHigh"}""", results[0].GetRawText());
        Assert.Equal($$"""{"priority":"very_high","colour":{{darkRed}},"asWritten":"VeryLow"}""", results[1].GetRawText());
    }
}
