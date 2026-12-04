using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #171: bytes the generated .NET client sends arrive at a real ASP.NET Core action as the bytes
/// that were passed, in a JSON body, a path, a query, a query object and a form, and bytes the
/// server writes are the client's <c>byte[]</c>. The backend is <c>BytesEcho.PacketsController</c>,
/// hosted in memory; the client is generated from its source file and compiled in-process.
/// <c>BytesRoundTripTests</c> of the TypeScript generator's tests makes the same calls.
/// </summary>
public sealed class BytesRoundTripTests : IClassFixture<BytesRoundTripTests.Backend>
{
    private static readonly byte[] Awkward = [0xFB, 0xFF, 0xFE, 0x00];

    private readonly Backend _backend;

    public BytesRoundTripTests(Backend backend) => _backend = backend;

    [Fact]
    public void A_Byte_Array_And_A_Memory_Type_Are_A_Byte_Array_In_The_Record()
    {
        var packet = _backend.Type("Packet");

        Assert.Equal(typeof(byte[]), packet.GetProperty("Data")!.PropertyType);
        Assert.Equal(typeof(byte[]), packet.GetProperty("Maybe")!.PropertyType);
        Assert.Equal(typeof(byte[]), packet.GetProperty("Frozen")!.PropertyType);
        Assert.Equal(typeof(byte[]), packet.GetProperty("Buffer")!.PropertyType);
        Assert.Equal(typeof(IList<byte[]>), packet.GetProperty("Chunks")!.PropertyType);
        Assert.Equal(typeof(IList<byte>), packet.GetProperty("Listed")!.PropertyType);
        Assert.Equal(typeof(byte?[]), packet.GetProperty("Sparse")!.PropertyType);
    }

    [Fact]
    public async Task A_Packet_Is_Read_And_Sent_Back_As_The_Server_Wrote_It()
    {
        dynamic client = _backend.NewClient();

        var packet = (await client.SampleAsync(CancellationToken.None)).EnsureSuccess();

        Assert.Equal(Awkward, (byte[])packet.Data);
        Assert.Null((byte[]?)packet.Maybe);
        Assert.Equal([1, 2, 3], (byte[])packet.Frozen);
        Assert.Equal([4, 5], (byte[])packet.Buffer);
        Assert.Equal([[1], [2, 3]], (IList<byte[]>)packet.Chunks);
        Assert.Equal([6, 7], (IList<byte>)packet.Listed);
        Assert.Equal([8, null], (byte?[])packet.Sparse);

        string[] described = (await client.DescribeAsync(packet, CancellationToken.None)).EnsureSuccess();
        Assert.Equal(["FBFFFE00", "none", "010203", "0405", "01|0203", "0607", "8,null"], described);
    }

    [Fact]
    public async Task Bytes_As_The_Whole_Body_Go_There_And_Back()
    {
        dynamic client = _backend.NewClient();

        byte[] reversed = (await client.RawAsync(Awkward, CancellationToken.None)).EnsureSuccess();

        Assert.Equal([0x00, 0xFE, 0xFF, 0xFB], reversed);
    }

    [Fact]
    public async Task Bytes_In_A_Path_And_A_Query_Arrive()
    {
        dynamic client = _backend.NewClient();

        // The Base64 text of a path value has no "/" here: ASP.NET Core does not decode %2F (ADR 0028).
        Assert.Equal(["010203"], (string[])(await client.ByPathAsync(new byte[] { 1, 2, 3 }, CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["FBFFFE00", "none"], (string[])(await client.ByQueryAsync(Awkward, null, CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["010203", "FBFFFE00"], (string[])(await client.ByQueryAsync(new byte[] { 1, 2, 3 }, Awkward, CancellationToken.None)).EnsureSuccess());
    }

    [Fact]
    public async Task Bytes_In_A_Query_Object_Arrive()
    {
        dynamic client = _backend.NewClient();
        dynamic search = _backend.New("Search", ("Hash", Awkward), ("Name", "a"));

        Assert.Equal(["FBFFFE00", "a"], (string[])(await client.BySearchAsync(search, CancellationToken.None)).EnsureSuccess());
    }

    [Fact]
    public async Task Bytes_In_A_Form_Arrive()
    {
        dynamic client = _backend.NewClient();
        dynamic form = _backend.New("PacketsByFormForm", ("Hash", Awkward), ("Name", "a"));
        dynamic upload = _backend.New("PacketsByUploadForm", ("Hash", new byte[] { 1, 2, 3 }), ("Name", null));

        Assert.Equal(["FBFFFE00", "a"], (string[])(await client.ByFormAsync(form, CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["010203", "none"], (string[])(await client.ByUploadAsync(upload, CancellationToken.None)).EnsureSuccess());
    }

    [Fact]
    public async Task No_Bytes_Are_No_Value_In_A_Query_And_A_Form_And_A_Value_In_A_Body()
    {
        // #237: what the server reads of an empty array is a limit of the wire format, pinned in
        // BytesPremiseTests; the client sends the empty Base64 text, as for any other array.
        dynamic client = _backend.NewClient();

        foreach (var (q, n) in new[] { (Array.Empty<byte>(), (byte[]?)null), ([1], []) })
        {
            // The ApiException of EnsureSuccess() (#297), an HttpRequestException.
            var refused = await Assert.ThrowsAnyAsync<HttpRequestException>(async () => { (await client.ByQueryAsync(q, n, CancellationToken.None)).EnsureSuccess(); });
            Assert.Equal(400, refused.GetType().GetProperty("Status")!.GetValue(refused));
        }
        dynamic search = _backend.New("Search", ("Hash", Array.Empty<byte>()), ("Name", "a"));
        dynamic upload = _backend.New("PacketsByUploadForm", ("Hash", Array.Empty<byte>()), ("Name", "a"));
        Assert.Equal(["none", "a"], (string[])(await client.BySearchAsync(search, CancellationToken.None)).EnsureSuccess());
        Assert.Equal(["none", "a"], (string[])(await client.ByUploadAsync(upload, CancellationToken.None)).EnsureSuccess());

        byte[] none = (await client.RawAsync(Array.Empty<byte>(), CancellationToken.None)).EnsureSuccess();
        Assert.Empty(none);
    }

    /// <summary>The backend in memory, and the client generated for it.</summary>
    public sealed class Backend : IAsyncLifetime
    {
        private WebApplication? _app;

        private HttpClient _http = null!;

        private readonly Assembly _client = GenerateClient();

        public async Task InitializeAsync()
        {
            _app = await BytesPremiseTests.StartAsync();
            _http = _app.GetTestClient();
        }

        public async Task DisposeAsync()
        {
            _http.Dispose();
            if (_app is not null)
                await _app.DisposeAsync();
        }

        public Type Type(string name) => _client.GetTypes().Single(t => t.Name == name);

        public object NewClient() => Activator.CreateInstance(Type("PacketsClient"), _http, null)!;

        /// <summary>A generated record, its constructor's arguments given by parameter name.</summary>
        public object New(string name, params (string Name, object? Value)[] arguments)
        {
            var constructor = Type(name).GetConstructors().Single();
            return constructor.Invoke([.. constructor.GetParameters().Select(p => arguments.Single(a => a.Name == p.Name).Value)]);
        }

        private static Assembly GenerateClient()
        {
            // The usings an SDK project adds implicitly; the controller's file relies on them.
            const string ImplicitUsings = """
                global using System;
                global using System.Collections.Generic;
                global using System.Linq;
                global using System.Threading.Tasks;
                """;
            using var stream = typeof(Backend).Assembly.GetManifestResourceStream("BytesEcho.cs")
                ?? throw new InvalidOperationException("The embedded resource BytesEcho.cs is missing.");
            using var reader = new StreamReader(stream);

            var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
            var compilation = CSharpCompilation.Create(
                "BytesEcho",
                [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
                SampleBackendCompilation.BuildSharedReferences(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

            var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                SourceProjectName = "BytesEcho",
                Target = "dotnet",
                // Not what these tests are about: the operations keep the result their action declares.
                Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
            }).Model;
            var files = DotNetGenerator.Generate(model, new GeneratorOptions
            {
                IrVersion = "0.1.0",
                GeneratorVersion = "0.1.0-test",
                RootNamespace = "BytesEcho.Client",
                EmitBanner = false,
            });
            return GeneratedCodeCompiler.Compile(files.Where(f => f.RelativePath is "Contracts.cs" or "Rest/RestClients.cs" or "ApiResult.cs" or "Internal/GlobalUsings.cs" or "Forms.cs"));
        }
    }
}
