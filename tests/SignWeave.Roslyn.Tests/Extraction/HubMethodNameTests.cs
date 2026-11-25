using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #174: <c>[HubMethodName]</c> is the name SignalR calls a hub method and sends an event by,
/// <c>HubMethod.InvocationName</c>; the client method keeps its own name. What SignalR does is
/// pinned by <c>HubMethodNameRoundTripTests</c> in the .NET generator's tests.
/// </summary>
public sealed class HubMethodNameTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        """;

    [Fact]
    public void A_HubMethodName_Is_The_Invocation_Name_Of_A_Method_And_Of_An_Event()
    {
        var hub = Assert.Single(Extract("""
            public interface IFeedClient
            {
                [HubMethodName("tock")] Task Ticked(int n);
                Task Plain(string text);
            }

            public class FeedHub : Hub<IFeedClient>
            {
                [HubMethodName("ticks")] public Task<int> Counter() => Task.FromResult(7);
                public Task<string> LoadAsync() => Task.FromResult("load");
                [ClientRename("Fetch"), HubMethodName("wire")] public Task<string> Original() => Task.FromResult("o");
                [ClientRename("Other")] public Task Kept() => Task.CompletedTask;
            }
            """).Model.Hubs);

        Assert.Equal(
            ["Counter → ticks", "Fetch → wire", "LoadAsync", "Other → Kept"],
            hub.ServerMethods.Select(Describe));
        Assert.Equal(["Plain", "Ticked → tock"], hub.ReceiverMethods.Select(Describe));
    }

    [Fact]
    public void An_Override_Has_The_HubMethodName_Of_The_Nearest_Method_It_Overrides_That_Has_One()
    {
        var hub = Assert.Single(Extract("""
            public abstract class BaseHub : Hub
            {
                [HubMethodName("post")] public virtual Task Send(string t) => Task.CompletedTask;
                [HubMethodName("first")] public virtual Task Renamed() => Task.CompletedTask;
            }
            public abstract class MiddleHub : BaseHub { }
            public class MidHub : MiddleHub
            {
                public override Task Send(string t) => Task.CompletedTask;
                [HubMethodName("second")] public override Task Renamed() => Task.CompletedTask;
            }
            """).Model.Hubs);

        Assert.Equal(["Renamed → second", "Send → post"], hub.ServerMethods.Select(Describe));
    }

    [Theory]
    // An overload.
    [InlineData("public Task Add(int a) => Task.CompletedTask; public Task Add(int a, int b) => Task.CompletedTask;", "SameHub.Add")]
    // A name another method has, also in another case.
    [InlineData("[HubMethodName(\"echo\")] public Task Shout(string t) => Task.CompletedTask; public Task Echo(string t) => Task.CompletedTask;", "SameHub.echo")]
    [InlineData("[HubMethodName(\"Same\")] public Task A() => Task.CompletedTask; [HubMethodName(\"Same\")] public Task B() => Task.CompletedTask;", "SameHub.Same")]
    public void Methods_Of_One_Name_Are_Left_Out_With_SW3004(string methods, string subject)
    {
        var result = Extract($$"""
            public class SameHub : Hub
            {
                public Task Ping() => Task.CompletedTask;
                {{methods}}
            }
            """);

        Assert.Equal(["Ping"], Assert.Single(result.Model.Hubs).ServerMethods.Select(m => m.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3004");
        Assert.Equal(subject, warning.Subject);
        Assert.Contains("SignalR refuses to start such a hub", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Stream_Warning_Names_The_Method_By_Its_Invocation_Name()
    {
        var result = Extract("""
            public class FeedHub : Hub
            {
                public Task Ping() => Task.CompletedTask;
                [HubMethodName("numbers")] public System.Collections.Generic.IAsyncEnumerable<int> Counter() => throw null!;
            }
            """);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3002");
        Assert.Equal("FeedHub.Counter", warning.Subject);
        Assert.Contains("connection.stream(\"numbers\", ...)", warning.Message, StringComparison.Ordinal);
    }

    private static string Describe(HubMethod method)
        => method.InvocationName is null ? method.Name : $"{method.Name} → {method.InvocationName}";

    private static ExtractionResult Extract(string source)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }
}
