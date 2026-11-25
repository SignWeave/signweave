using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #253: a hub method SignalR refuses (generic, or with a parameter passed by reference) is not in
/// the TypeScript hub client, which compiles without it; a generic one gave a type parameter
/// TypeScript did not know. What SignalR does is pinned by <c>RefusedHubMethodPremiseTests</c> in
/// the .NET generator's tests.
/// </summary>
public sealed class RefusedHubMethodTests
{
    private const string Source = """
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public interface IOddEvents { }

        public class OddHub : Hub<IOddEvents>
        {
            public string Ping() => "pong";
            public Task<T> Echo<T>(T value) => Task.FromResult(value);
            public bool TryGet(string key, out string value) { value = key; return true; }
        }
        """;

    [TypeScriptFact]
    public void The_Hub_Client_Has_No_Such_Method_And_Type_Checks()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Source));
        var hub = files.Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("    ping(): Promise<string>;", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("echo", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("tryGet", hub, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)));
    }
}
