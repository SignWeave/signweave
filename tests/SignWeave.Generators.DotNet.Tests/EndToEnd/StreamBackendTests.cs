using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #59, #65: the .NET client of a backend with streams. An <c>IAsyncEnumerable&lt;T&gt;</c> from a
/// REST action is a list. A hub method that returns a stream is left out with a warning, and
/// one that takes a stream has that parameter untyped. Before, a stream type was a reference
/// without a definition everywhere: <c>object</c> with SW4002, also for a result the server
/// refuses to return to an ordinary call.
/// </summary>
public sealed class StreamBackendTests
{
    private static readonly Lazy<(IReadOnlyList<EmittedFile> Files, ExtractionResult Extraction)> Generated = new(Generate);

    private static (IReadOnlyList<EmittedFile>, ExtractionResult) Generate()
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(StreamBackend.Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Streams",
            Target = "dotnet",
        });
        var files = DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Streams.Client",
            EmitBanner = false,
        });
        return (files, extraction);
    }

    private static string File(string path) => Generated.Value.Files.Single(f => f.RelativePath == path).Contents;

    [Fact]
    public void The_Whole_Client_Compiles()
        => GeneratedCodeCompiler.CompileWholeClient(Generated.Value.Files);

    [Fact]
    public void An_IAsyncEnumerable_From_A_Rest_Action_Is_A_List()
    {
        // Inside a result, a type of the backend is written with its namespace (#297).
        const string Items = "global::System.Collections.Generic.IEnumerable<global::Streams.Client.Contracts.Item>";
        var rest = File("Rest/RestClients.cs");

        Assert.Contains("global::System.Threading.Tasks.Task<ItemsStreamResult> StreamAsync(", rest);
        Assert.Contains("global::System.Threading.Tasks.Task<ItemsTaskStreamResult> TaskStreamAsync(", rest);
        Assert.Contains("global::System.Threading.Tasks.Task<ItemsValueTaskStreamResult> ValueTaskStreamAsync(", rest);
        Assert.Contains("global::System.Threading.Tasks.Task<ItemsActionStreamResult> ActionStreamAsync(", rest);
        // The four above and TypedStream (Ok or NotFound): EnsureSuccess() gives the list.
        Assert.Equal(5, System.Text.RegularExpressions.Regex.Matches(rest, $@"public {System.Text.RegularExpressions.Regex.Escape(Items)} EnsureSuccess\(\)").Count);
        Assert.Contains($"public sealed record Ok({Items} Value)", rest);
        Assert.Contains("global::System.Collections.Generic.IEnumerable<Item> Items", File("Contracts.cs"));
        Assert.DoesNotContain("IAsyncEnumerable", rest);
    }

    [Fact]
    public void The_Hub_Client_Has_No_Method_That_Returns_A_Stream_And_Takes_A_Stream_Untyped()
    {
        var hub = File("Hubs/HubClients.cs");

        Assert.Contains("CountAsync(", hub);
        foreach (var returnsStream in new[] { "Counter", "Messages", "MessagesLater" })
            Assert.DoesNotContain(returnsStream + "Async(", hub);
        // The caller passes an IAsyncEnumerable<T> or a ChannelReader<T>; SignalR streams it.
        Assert.Contains("global::System.Threading.Tasks.Task<int> UploadAsync(object lines, global::System.Threading.CancellationToken ct = default);", hub);
        Assert.Contains("global::System.Threading.Tasks.Task UploadChannelAsync(object lines, global::System.Threading.CancellationToken ct = default);", hub);
        Assert.DoesNotContain("IAsyncEnumerable", hub);
        Assert.DoesNotContain("ChannelReader", hub);

        Assert.Equal(
            ["SW3002 FeedHub.Counter", "SW3002 FeedHub.Messages", "SW3002 FeedHub.MessagesLater", "SW3003 FeedHub.Upload", "SW3003 FeedHub.UploadChannel"],
            Generated.Value.Extraction.Diagnostics.Where(d => d.Code is "SW3002" or "SW3003").Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
    }
}
