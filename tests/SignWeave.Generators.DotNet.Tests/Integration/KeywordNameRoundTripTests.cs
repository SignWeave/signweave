using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #235: a name of the backend that is a C# keyword (<c>@default</c>, <c>@class</c>,
/// <c>@event</c>) is written with its <c>@</c> wherever the .NET client declares or uses it,
/// and stays what it is on the wire. The backend is <see cref="InlineBackends.Keywords"/>.
/// </summary>
public sealed class KeywordNameRoundTripTests
{
    private static readonly Lazy<IReadOnlyList<EmittedFile>> Files = new(() =>
    {
        var extraction = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(InlineBackends.Keywords), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        });
        return DotNetGenerator.Generate(extraction.Model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Backend.Client",
            EmitBanner = false,
        });
    });

    private static readonly Lazy<Assembly> Whole = new(() => GeneratedCodeCompiler.CompileWholeClient(Files.Value));

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.Keywords));

    private static string Contracts => Files.Value.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void The_Whole_Client_Compiles()
        => Assert.NotNull(Whole.Value.GetTypes().Single(t => t.Name == "enum"));

    [Fact]
    public void An_Enum_Member_Is_Escaped_Where_It_Is_A_Keyword_And_Only_There()
    {
        // await is a keyword in an async method, which every client method is, so it has its @ everywhere.
        Assert.Contains("public enum @enum\n{\n    @default = 0,\n    @class = 1,\n    @event = 2,\n    @await = 3,\n    var = 4,\n    record = 5,\n}\n", Contracts, StringComparison.Ordinal);
        Assert.Equal(["default", "class", "event", "await", "var", "record"], Enum.GetNames(Whole.Value.GetTypes().Single(t => t.Name == "enum")));
    }

    [Fact]
    public void Types_Members_And_Type_Parameters_Have_The_Names_Of_The_Backend()
    {
        var types = Whole.Value.GetTypes().Where(t => t.Namespace == "Backend.Client.Contracts").ToDictionary(t => t.Name);

        Assert.Equal(["namespace", "int", "enum", "await", "long", "readonly"], types["struct"].GetConstructors().Single().GetParameters().Select(p => p.Name));
        Assert.Equal(["public", "new", "default"], types["class"].GetProperties().Select(p => p.Name));
        Assert.Equal(["in"], types["params`1"].GetGenericArguments().Select(t => t.Name));
        Assert.Equal(["out", "ref"], types["params`1"].GetConstructors().Single().GetParameters().Select(p => p.Name));
        Assert.Contains("object", types["base"].GetProperties().Select(p => p.Name));
        Assert.Equal(types["abstract"], types["fixed"].BaseType);
        Assert.Equal(["virtual", "lock"], types["fixed"].GetConstructors().Single().GetParameters().Select(p => p.Name));
    }

    [Fact]
    public async Task What_Is_Sent_And_Read_Has_The_Names_Without_The_At_Sign()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Keywords);
        var @enum = client.Type("enum");
        var @struct = client.Create("struct", "n", 1, Enum.Parse(@enum, "class"), "a", Enum.Parse(client.Type("long"), "ulong"), Enum.Parse(@enum, "default"));

        // The server reads and writes its own names: the echo is the record that was sent.
        Assert.Equal(@struct, await client.ValueAsync(backend, "eventClient", "returnAsync", @struct));
        Assert.Equal(
            "struct { namespace = n, int = 1, enum = class, await = a, long = ulong, readonly = default }",
            @struct.ToString());

        Assert.Equal(
            "GET /api/kw/7/a%20b?default=event&null=x&foreach=1&foreach=2 → while 7 a b event x 1+2",
            await client.CallAsync(backend, "eventClient", "whileAsync", 7, "a b", Enum.Parse(@enum, "event"), "x", new[] { 1, 2 }));

        var @switch = client.Create("switch", 2, "b", client.Create("sizeof", 3));
        Assert.Equal(
            "GET /api/kw/q?case=2&break=b&sizeof.typeof=3 → for 2 b 3",
            await client.CallAsync(backend, "eventClient", "forAsync", @switch));
    }

    [Fact]
    public async Task Every_Contextual_Keyword_Is_A_Parameter_Name()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Keywords);
        var names = client.Parameters("eventClient", "ContextualAsync");

        Assert.Equal(31, names.Length);
        var answer = await client.CallAsync(backend, "eventClient", "ContextualAsync", [.. names.Select(object (_) => "x")]);
        Assert.EndsWith(" → " + new string('x', 31), answer, StringComparison.Ordinal);
        Assert.Contains("?var=x&dynamic=x&value=x&from=x&where=x&select=x&async=x&nameof=x&when=x&and=x&or=x&not=x&global=x&file=x&record=x&yield=x", answer, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Type_Named_Like_A_Contextual_Keyword_That_Is_No_Type_Name_Is_Escaped()
    {
        // file, required and scoped are errors as type names (CS9056, CS9029, CS9062), record a warning (CS8860).
        Assert.Contains("public sealed record @file(string Name);", Contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record @required(int Count);", Contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record @scoped(@file file, @required required, @record record);", Contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record @record(int Id);", Contracts, StringComparison.Ordinal);

        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Keywords);
        var value = client.Create("scoped", client.Create("file", "n"), client.Create("required", 2), client.Create("record", 3));
        Assert.Equal(value, await client.ValueAsync(backend, "eventClient", "ContextualTypesAsync", value));
    }

    [Fact]
    public void Hub_Methods_And_Receiver_Events_Compile_With_Their_Parameters()
    {
        var hub = Whole.Value.GetTypes().Single(t => t.IsClass && t.Name.Contains("operator", StringComparison.Ordinal) && t.GetMethod("eventAsync") is not null);

        Assert.Equal(["struct", "params", "await"], hub.GetMethod("eventAsync")!.GetParameters().SkipLast(1).Select(p => p.Name));
        Assert.Equal(["int"], hub.GetMethod("voidAsync")!.GetParameters().SkipLast(1).Select(p => p.Name));
    }
}
