using SignWeave.Generators.TypeScript.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.EndToEnd;

/// <summary>
/// #59, #65: the TypeScript client of a backend with streams. An
/// <c>IAsyncEnumerable&lt;T&gt;</c> from a REST action is an array. A hub method that returns a
/// stream is left out with a warning, and one that takes a stream has that parameter untyped.
/// Before, a stream type was a reference without a definition everywhere: <c>unknown</c> with
/// SW4002, also for a result the server refuses to return to an ordinary call.
/// </summary>
public sealed class StreamBackendTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(Generate);

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(StreamBackend.Source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Streams",
            Target = "typescript",
        }).Model;
        return TypeScriptGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
    }

    private static string File(string path) => Files.Value.Single(f => f.RelativePath == path).Contents;

    [TypeScriptFact]
    public void The_Client_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks(Files.Value.Select(file => (file.RelativePath, file.Contents)));

    [Fact]
    public void An_IAsyncEnumerable_From_A_Rest_Action_Is_An_Array()
    {
        var rest = File("rest-client.ts");

        Assert.Contains("stream(options?: RequestOptions): Promise<ApiResponse<200, Item[]> | UnexpectedResponse>;", rest);
        Assert.Contains("taskStream(options?: RequestOptions): Promise<ApiResponse<200, Item[]> | UnexpectedResponse>;", rest);
        Assert.Contains("valueTaskStream(options?: RequestOptions): Promise<ApiResponse<200, Item[]> | UnexpectedResponse>;", rest);
        Assert.Contains("actionStream(options?: RequestOptions): Promise<ApiResponse<200, Item[]> | UnexpectedResponse>;", rest);
        Assert.Matches(@"typedStream\(options\?: RequestOptions\): Promise<ApiResponse<200, Item\[\]> \| ApiResponse\w*<404\b", rest);
        // No JSON registration in this backend, so names are as written.
        Assert.Contains("Items: Item[];", File("schema.ts"));
        Assert.DoesNotContain("IAsyncEnumerable", rest);
    }

    [Fact]
    public void The_Hub_Client_Has_No_Method_That_Returns_A_Stream_And_Takes_A_Stream_Untyped()
    {
        var hub = File("hub-client.ts");

        Assert.Contains("count(): Promise<number>;", hub);
        foreach (var returnsStream in new[] { "counter(", "messages(", "messagesLater(" })
            Assert.DoesNotContain(returnsStream, hub);
        // The caller passes a signalR.Subject; SignalR streams it.
        Assert.Contains("upload(lines: unknown): Promise<number>;", hub);
        Assert.Contains("uploadChannel(lines: unknown): Promise<void>;", hub);
        Assert.DoesNotContain("IAsyncEnumerable", hub);
        Assert.DoesNotContain("ChannelReader", hub);
    }
}
