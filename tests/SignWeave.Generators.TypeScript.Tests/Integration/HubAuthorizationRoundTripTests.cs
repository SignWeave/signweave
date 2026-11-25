using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #46: what the TypeScript client observes of a hub's authorization, against
/// <see cref="HubBackends.Authorized"/>, and what its doc comments say. The same is pinned for the
/// .NET client of SignalR by <c>HubAuthorizationPremiseTests</c>: a hub with <c>[Authorize]</c>
/// refuses to connect without a token (the negotiation is answered 401), a method with a
/// requirement the caller fails is refused per invocation, and the connection stays open.
/// </summary>
public sealed class HubAuthorizationRoundTripTests
{
    private static string HubClient()
        => RecordedRequests.Generate(InlineBackend.Compile(HubBackends.Authorized)).Single(f => f.RelativePath == "hub-client.ts").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void The_Doc_Comments_Say_What_Connecting_And_Invoking_Require()
    {
        var hub = HubClient();

        Assert.Contains(
            "/** Connecting requires an authenticated user. Without a valid token (accessTokenFactory) the server refuses the connection: start() fails, and refusedStatus(error) is 401, or 403 for a user that fails a requirement. */\nexport interface SecureHubClient {",
            hub, StringComparison.Ordinal);
        Assert.Contains("    /** Requires an authenticated user with the role \"admin\": the server refuses a call of a user that fails it, and the promise rejects; the connection stays open. */\n    admin(): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("    /** Requires an authenticated user with the policy \"Editors\":", hub, StringComparison.Ordinal);
        // What connecting requires already is not said again; nor is anything of a method that allows anonymous callers.
        Assert.Contains("    edit(): Promise<string>;\n    open(): Promise<string>;\n    who(): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.Contains("}\n\nexport interface OpenHubClient {", hub, StringComparison.Ordinal);
        Assert.Contains("    /** Requires an authenticated user: the server refuses", hub, StringComparison.Ordinal);
        Assert.Contains("/** Connecting requires an authenticated user with the role \"admin\".", hub, StringComparison.Ordinal);
    }

    [TypeScriptFact]
    public async Task A_Fallback_Policy_Refuses_A_Start_Without_A_Token_With_401()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.FallbackAuthorized,
            """
            import { HubConnectionBuilder as Builder } from "@microsoft/signalr";
            import { createPlainHubClient, refusedStatus } from "./hub-client";
            """,
            """
            const anonymous = connect("/hubs/plain");
            try {
                await anonymous.start();
                print("started");
            } catch (e) {
                print("refused", refusedStatus(e));
            }

            const connection = new Builder().withUrl(url + "/hubs/plain", { accessTokenFactory: () => "ann" }).configureLogging(LogLevel.None).build();
            connections.push(connection);
            await connection.start();
            print(await createPlainHubClient(connection).ping());
            """);

        Assert.Equal(["refused 401", "pong"], lines);
    }

    [TypeScriptFact]
    public async Task A_Missing_Token_Fails_The_Start_With_Its_Status_And_A_Refused_Invocation_Throws()
    {
        var lines = await HubRoundTrip.RunAsync(
            HubBackends.Authorized,
            """
            import { HubConnectionBuilder as Builder } from "@microsoft/signalr";
            import { createSecureHubClient, refusedStatus } from "./hub-client";
            """,
            """
            async function start(address: string, token?: string): Promise<string> {
                const connection = new Builder().withUrl(address, token ? { accessTokenFactory: () => token } : {}).configureLogging(LogLevel.None).build();
                connections.push(connection);
                try {
                    await connection.start();
                    return "started";
                } catch (e) {
                    return `refused ${refusedStatus(e)}`;
                }
            }

            print(await start(url + "/hubs/secure"));
            print(await start(url + "/hubs/admin", "ann"));
            print(await start(url + "/hubs/secure", "ann"));
            // Nothing listens there: a network error is no refusal.
            print(await start("http://127.0.0.1:9/hubs/secure"));
            void connect;

            const connection = new Builder().withUrl(url + "/hubs/secure", { accessTokenFactory: () => "ann" }).configureLogging(LogLevel.None).build();
            connections.push(connection);
            const hub = createSecureHubClient(connection);
            await connection.start();
            print(await hub.who());
            try {
                await hub.admin();
                print("admin called");
            } catch (e) {
                print((e as Error).message, connection.state);
            }
            print(await hub.open());
            """);

        Assert.Equal(
            [
                "refused 401",
                "refused 403",
                "started",
                "refused undefined",
                "ann",
                "Failed to invoke 'Admin' because user is unauthorized Connected",
                "open",
            ],
            lines);
    }
}
