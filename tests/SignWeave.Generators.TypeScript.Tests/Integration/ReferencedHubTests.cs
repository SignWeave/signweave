using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Integration;

/// <summary>
/// #254: a hub of a project the backend references, mapped by the backend, is in the TypeScript
/// hub client with its events and the payload types of that project, and the output type-checks.
/// <c>ReferencedHubRoundTripTests</c> of the .NET generator's tests calls it on a hosted backend.
/// </summary>
public sealed class ReferencedHubTests
{
    private const string Library = """
        using Microsoft.AspNetCore.SignalR;

        namespace Lib;

        public sealed record Line(string Author, string Text);

        public interface IChatEvents
        {
            Task Said(Line line);
        }

        public class ChatHub : Hub<IChatEvents>
        {
            public Task<Line> Echo(Line line) => Task.FromResult(line);
        }

        public class UnmappedHub : Hub
        {
            public string Ping() => "pong";
        }
        """;

    private const string Backend = """
        using Microsoft.AspNetCore.Builder;

        namespace Backend;

        public static class Startup
        {
            public static void Map(WebApplication app) => app.MapHub<Lib.ChatHub>("/hubs/chat");
        }
        """;

    [TypeScriptFact]
    public void The_Hub_Client_Has_The_Mapped_Hub_And_Type_Checks()
    {
        var files = RecordedRequests.Generate(InlineBackend.Compile(Backend, InlineBackend.CompileLibrary(Library)));
        var hub = files.Single(f => f.RelativePath == "hub-client.ts").Contents;
        var schema = files.Single(f => f.RelativePath == "schema.ts").Contents;

        Assert.Contains("export interface ChatHubClient", hub, StringComparison.Ordinal);
        Assert.Contains("onSaid(handler:", hub, StringComparison.Ordinal);
        Assert.DoesNotContain("Unmapped", hub, StringComparison.Ordinal);
        Assert.Contains("export interface Line", schema, StringComparison.Ordinal);
        TypeScriptCheck.AssertTypeChecks(files.Select(f => (f.RelativePath, f.Contents)));
    }
}
