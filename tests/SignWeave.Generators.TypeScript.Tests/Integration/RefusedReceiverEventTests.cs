using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #258: an event of a receiver interface that no client can subscribe to as declared (generic, or
/// with a parameter passed by reference) is not in the TypeScript hub client, which compiles
/// without it; a generic one gave a type parameter TypeScript did not know. What SignalR does is
/// pinned by <c>RefusedReceiverEventPremiseTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RefusedReceiverEventTests
{
    private const string Source = """
        using Microsoft.AspNetCore.SignalR;

        namespace Backend;

        public interface IOddEvents
        {
            Task Plain(string text);
            Task Notify<T>(T value);
            Task Bump(ref int n);
        }

        public class OddHub : Hub<IOddEvents>
        {
            public string Ping() => "pong";
        }
        """;

    [TypeScriptFact]
    public void The_Hub_Client_Has_No_Such_Event_And_Type_Checks()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Source));
        var hub = files.Single(f => f.RelativePath == "hub-client.ts").Contents;

        Assert.Contains("onPlain(", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("onNotify", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("onBump", hub, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)));
    }
}
