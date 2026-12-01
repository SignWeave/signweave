using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #266: one client for an application that signs in, against <see cref="SessionBackend"/>
/// hosted on a local port, with JWT bearer tokens. The generated TypeScript client runs in Node
/// with the shipped adapter: a wrong password on the anonymous sign-in is its 401 arm and does not
/// call onUnauthorized, a 401 of a protected operation does, with the request as it was sent, and
/// a renewal through the same client does not call it from inside itself.
/// </summary>
public sealed class OperationContextRoundTripTests
{
    private const string Script = """
        import { createBackendClient } from "./client";
        import { createNotesClient, createSessionClient } from "./rest-client";
        import type { HttpAdapter, HttpRequest } from "./runtime/http-adapter";
        import { createHttpAdapter } from "./runtime/http-client";

        function print(...values: unknown[]): void {
            console.log(values.map(v => typeof v === "string" ? v : JSON.stringify(v)).join(" "));
        }

        async function main(): Promise<void> {
            let token = "garbage";
            let renew = false;
            let renewals = 0;
            const calls: unknown[] = [];

            // One adapter for every client: the sign-in and the renewal go through it as well.
            const adapter = createHttpAdapter({
                baseUrl: url,
                headers: () => ({ Authorization: `Bearer ${token}` }),
                onUnauthorized: async ({ request, response, operation }) => {
                    calls.push({ operation, sent: request.headers?.["Authorization"] === `Bearer ${token}` ? "the current token" : "another token", body: await response.clone().text() });
                    if (!renew) return false;
                    const renewed = await session.refresh({ refreshToken: "refresh-ann" });
                    if (renewed.unexpected || renewed.status !== 200) return false;
                    renewals++;
                    token = renewed.body.accessToken;
                    return true;
                },
            });
            const session = createSessionClient(adapter);
            const notes = createNotesClient(adapter);

            // A wrong password: the 401 arm of the sign-in, onUnauthorized is not called. The token goes along and is ignored.
            print("wrong password", await session.open({ user: "ann", password: "wrong" }), calls.length);
            const signedIn = await session.open({ user: "ann", password: "secret" });
            print("signed in", signedIn.unexpected ? "unexpected" : signedIn.status, calls.length);

            // A protected operation: onUnauthorized is called; false hands the 401 arm over with its body.
            print("handed over", await notes.mine(), calls);

            // true: renewed through the same client, and sent once more.
            calls.length = 0;
            renew = true;
            print("renewed", await notes.mine(), renewals, calls.length);

            // Three at once with a token that is no longer valid: one call, one renewal.
            calls.length = 0;
            renewals = 0;
            token = "garbage";
            const three = await Promise.all([notes.mine(), notes.mine(), notes.mine()]);
            print("three at once", three, renewals, calls.length);

            // The entry point: the token of accessTokenFactory is in the request the callback gets.
            let entryToken = "garbage";
            const contexts: unknown[] = [];
            const client = createBackendClient({
                baseUrl: url,
                accessTokenFactory: () => entryToken,
                onUnauthorized: ({ request, operation }) => {
                    contexts.push({ operation, sent: request.headers?.["Authorization"] });
                    return false;
                },
            });
            print("entry wrong password", await client.rest.session.open({ user: "ann", password: "wrong" }), contexts.length);
            print("entry protected", (await client.rest.notes.mine()).status, contexts);

            // An adapter of one's own sees the operation, and the token the entry point adds.
            const seen: unknown[] = [];
            const inner = createHttpAdapter({ baseUrl: url });
            const own: HttpAdapter = {
                request(input: HttpRequest) {
                    seen.push({ operation: input.operation, authorization: input.headers?.["Authorization"] === `Bearer ${entryToken}` });
                    return inner.request(input);
                },
            };
            const signedInAgain = await createBackendClient({ baseUrl: "", adapter: own, accessTokenFactory: () => entryToken }).rest.session.open({ user: "ann", password: "secret" });
            if (!signedInAgain.unexpected && signedInAgain.status === 200) entryToken = signedInAgain.body.accessToken;
            print("own adapter", await createBackendClient({ baseUrl: "", adapter: own, accessTokenFactory: () => entryToken }).rest.notes.mine(), seen);
        }

        main().catch((e: unknown) => print("failed:", e instanceof Error ? e.message : e));
        """;

    private static async Task<string[]> RunAsync(string source)
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(source));
        await using var backend = await InlineBackend.HostAsync(source, listen: true);
        var script = $"const url = \"{backend.BaseUrl}\";\n" + Script;
        // The backend answers on thread-pool threads while Node runs.
        var output = await Task.Run(() => TypeScriptCheck.Run([.. files.Select(f => (f.RelativePath, f.Contents)), ("main.ts", script)], "main.ts"));
        return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    /// <param name="backend">
    /// [Authorize] on the controller, a global AuthorizeFilter of MVC's options, or a fallback
    /// policy built in a local variable, which the generator cannot read (SW2009): it is taken as
    /// authorization of unknown content, so the notes are not anonymous (#266).
    /// </param>
    [TypeScriptTheory(Timeout = 60_000)]
    [InlineData("attribute")]
    [InlineData("global filter")]
    [InlineData("unreadable fallback policy")]
    public async Task One_Client_Tells_A_Wrong_Password_From_An_Ended_Session(string backend)
    {
        var lines = await RunAsync(backend switch
        {
            "attribute" => SessionBackend.Source,
            "global filter" => SessionBackend.WithGlobalAuthorizeFilter,
            _ => SessionBackend.WithUnreadableFallbackPolicy,
        });

        Assert.Equal(
            [
                """wrong password {"status":401} 0""",
                "signed in 200 0",
                """handed over {"status":401,"body":{"reason":"invalid token"}} [{"operation":{"controller":"notes","action":"mine","anonymous":false},"sent":"the current token","body":"{\"reason\":\"invalid token\"}"}]""",
                """renewed {"status":200,"body":"ann"} 1 1""",
                """three at once [{"status":200,"body":"ann"},{"status":200,"body":"ann"},{"status":200,"body":"ann"}] 1 1""",
                """entry wrong password {"status":401} 0""",
                """entry protected 401 [{"operation":{"controller":"notes","action":"mine","anonymous":false},"sent":"Bearer garbage"}]""",
                """own adapter {"status":200,"body":"ann"} [{"operation":{"controller":"session","action":"open","anonymous":true},"authorization":true},{"operation":{"controller":"notes","action":"mine","anonymous":false},"authorization":true}]""",
            ],
            lines);
    }
}
