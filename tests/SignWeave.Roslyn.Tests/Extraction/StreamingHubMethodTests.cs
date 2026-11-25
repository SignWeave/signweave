using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #65: what the extractor makes of a streaming hub method until the clients type streams (#80).
/// A method that returns a stream is left out of the model, with warning SW3002. A method that
/// takes one stays, with that parameter as the any-type and warning SW3003. Which types are
/// streams follows SignalR's own rule (<c>HubMethodDescriptor</c>).
/// </summary>
public sealed class StreamingHubMethodTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Threading;
        using System.Threading.Channels;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        public sealed record Item(int Id);

        public sealed class Numbers : IAsyncEnumerable<int>
        {
            public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default) => throw null!;
        }

        public sealed class Lines : ChannelReader<string>
        {
            public override bool TryRead(out string item) => throw null!;
            public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) => throw null!;
        }

        """;

    [Theory]
    [InlineData("IAsyncEnumerable<int> Run(int count, CancellationToken ct)")]
    [InlineData("Task<IAsyncEnumerable<int>> Run(int count)")]
    [InlineData("ValueTask<IAsyncEnumerable<Item>> Run()")]
    [InlineData("ChannelReader<Item> Run(int count)")]
    [InlineData("Task<ChannelReader<Item>> Run(CancellationToken ct)")]
    // SignalR also streams a type that implements IAsyncEnumerable<T>, and one derived from ChannelReader<T>.
    [InlineData("Numbers Run()")]
    [InlineData("Lines Run()")]
    // The result decides: a stream parameter next to it changes nothing.
    [InlineData("IAsyncEnumerable<int> Run(IAsyncEnumerable<string> lines)")]
    public void A_Method_That_Returns_A_Stream_Is_Left_Out_With_A_Warning(string signature)
    {
        var result = Extract($"public {signature} => throw null!;");

        var warning = Assert.Single(HubWarnings(result));
        Assert.Equal("SW3002", warning.Code);
        Assert.Equal("FeedHub.Run", warning.Subject);
        Assert.Contains("returns a stream", warning.Message, StringComparison.Ordinal);
        Assert.Contains("connection.stream(\"Run\", ...)", warning.Message, StringComparison.Ordinal);
        Assert.Contains("StreamAsync<T>(\"Run\", ...)", warning.Message, StringComparison.Ordinal);
        Assert.Equal(["Count"], ServerMethods(result).Select(m => m.Name));
    }

    [Theory]
    [InlineData("Task<int> Run(IAsyncEnumerable<string> lines)")]
    [InlineData("Task Run(string room, ChannelReader<string> lines)")]
    public void A_Method_That_Takes_A_Stream_Stays_With_The_Stream_Untyped_And_A_Warning(string signature)
    {
        var result = Extract($"public {signature} => throw null!;");

        var warning = Assert.Single(HubWarnings(result));
        Assert.Equal("SW3003", warning.Code);
        Assert.Equal("FeedHub.Run", warning.Subject);
        Assert.Contains("Parameter 'lines'", warning.Message, StringComparison.Ordinal);
        Assert.Contains("signalR.Subject", warning.Message, StringComparison.Ordinal);

        // Not a list: SignalR counts a stream as no argument, and refuses a list in its place.
        var run = ServerMethods(result).Single(m => m.Name == "Run");
        Assert.Equal(new PrimitiveRef(PrimitiveKind.Object), run.Parameters.Single(p => p.Name == "lines").Type);
        Assert.All(run.Parameters.Where(p => p.Name != "lines"), p => Assert.Equal(new PrimitiveRef(PrimitiveKind.String), p.Type));
    }

    [Fact]
    public void A_CancellationToken_Next_To_A_Stream_Parameter_Is_Reported()
    {
        // SignalR injects a CancellationToken only where the result is a stream. Here the server
        // waits for it as an argument, so the method cannot be called (#22).
        var result = Extract("public Task<int> Run(IAsyncEnumerable<string> lines, CancellationToken ct) => throw null!;");

        Assert.Equal(["SW3001", "SW3003"], HubWarnings(result).Select(d => d.Code).Order(StringComparer.Ordinal));
        Assert.All(HubWarnings(result), d => Assert.Equal("FeedHub.Run", d.Subject));
        Assert.Equal(["lines"], ServerMethods(result).Single(m => m.Name == "Run").Parameters.Select(p => p.Name));
    }

    [Fact]
    public void A_CancellationToken_Next_To_A_Stream_Result_Is_Not_Reported()
    {
        var result = Extract("public IAsyncEnumerable<int> Run(int count, CancellationToken ct) => throw null!;");

        Assert.Equal("SW3002", Assert.Single(HubWarnings(result)).Code);
    }

    [Fact]
    public void A_Parameter_Derived_From_ChannelReader_Is_An_Ordinary_Argument()
    {
        // For a parameter SignalR takes ChannelReader<T> itself only; a derived type is a value
        // the client would have to send.
        var result = Extract("public Task Run(Lines lines) => throw null!;");

        Assert.Empty(HubWarnings(result));
        Assert.IsType<NamedTypeRef>(ServerMethods(result).Single(m => m.Name == "Run").Parameters.Single().Type);
    }

    [Fact]
    public void An_Excluded_Streaming_Method_Gives_No_Warning()
    {
        var result = Extract("""
            [ClientExclude] public IAsyncEnumerable<int> Run() => throw null!;
            [ClientExclude] public Task Upload(IAsyncEnumerable<string> lines) => throw null!;
            """);

        Assert.Empty(HubWarnings(result));
        Assert.Equal(["Count"], ServerMethods(result).Select(m => m.Name));
    }

    [Fact]
    public void A_Receiver_Method_Is_Never_A_Streaming_Method()
    {
        // A client-side handler, which SignalR never calls with a stream. It cannot send an
        // IAsyncEnumerable as a value either: the hub closes the connection (#175), so the event
        // is left out with SW3021, not reported as a streaming method.
        var result = Extract("", receiver: "Task Tick(IAsyncEnumerable<int> items);");

        Assert.Equal(["SW3021 FeedHub.Tick"], HubWarnings(result).Select(d => $"{d.Code} {d.Subject}"));
        Assert.DoesNotContain(result.Model.Hubs.SelectMany(h => h.ReceiverMethods), m => m.Name == "Tick");
    }

    [Fact]
    public void Neither_A_Stream_Type_Nor_The_Type_Of_Its_Items_Is_A_Contract()
    {
        // Numbers implements IAsyncEnumerable<int>, Lines derives from ChannelReader<string>.
        var result = Extract("""
            public Numbers Run() => throw null!;
            public Lines RunLines() => throw null!;
            public IAsyncEnumerable<Item> Items() => throw null!;
            public Task Upload(ChannelReader<Item> items) => throw null!;
            """);

        Assert.Equal(
            ["SW3002 FeedHub.Items", "SW3002 FeedHub.Run", "SW3002 FeedHub.RunLines", "SW3003 FeedHub.Upload"],
            HubWarnings(result).Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
        // No generated signature names the item type: it goes with the left-out method and with
        // the untyped parameter (#176). [ClientInclude] on it keeps it for the raw call.
        Assert.Empty(result.Model.Types);
        // No stream type is left as a reference without a definition.
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == "SW4002");
    }

    [Fact]
    public void A_Hub_With_Nothing_But_Methods_That_Return_A_Stream_Gets_No_Client()
    {
        var compilation = CompilationFixture.Build(Usings + """
            public sealed class TickerHub : Hub
            {
                public IAsyncEnumerable<int> Ticks() => throw null!;
            }
            """);

        var result = SymbolExtractor.ExtractFromCompilation(compilation, Options);

        Assert.Empty(result.Model.Hubs);
        Assert.Equal("TickerHub.Ticks", Assert.Single(HubWarnings(result)).Subject);
    }

    private static readonly ExtractionOptions Options = new()
    {
        IrVersion = "0.1.0",
        GeneratorVersion = "0.1.0-test",
        SourceProjectName = "Test",
        Target = "typescript",
    };

    /// <summary>The warnings about hubs; a test backend without registrations has others (SW1001).</summary>
    private static List<SignWeave.Core.Diagnostics.SignWeaveDiagnostic> HubWarnings(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008").ToList();

    private static IReadOnlyList<HubMethod> ServerMethods(ExtractionResult result)
        => Assert.Single(result.Model.Hubs).ServerMethods;

    private static ExtractionResult Extract(string methods, string receiver = "Task Tick(int count);")
    {
        var compilation = CompilationFixture.Build(Usings + $$"""
            public interface IFeedClient { {{receiver}} }

            public sealed class FeedHub : Hub<IFeedClient>
            {
                public Task<int> Count() => Task.FromResult(0);
                {{methods}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, Options);
    }
}
