using System.Text.RegularExpressions;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Generators.DotNet.Tests.Integration;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #223, ADR 0033 addendum: the members at the end of a generated record that a request may leave
/// out have a default, so a caller can leave them out. No parameter moves for that. What the
/// client then sends, and what the server makes of it, is held by
/// <see cref="RecordDefaultsRoundTripTests"/> against a hosted backend.
/// </summary>
public sealed partial class RecordDefaultsTests
{
    private const string IgnoreNull = "[property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ";

    private static readonly Lazy<string> Default = new(() => RecordDefaultsRoundTripTests.Contracts(RecordDefaultsRoundTripTests.Generate(whenWritingNull: false)));

    private static readonly Lazy<string> WhenWritingNull = new(() => RecordDefaultsRoundTripTests.Contracts(RecordDefaultsRoundTripTests.Generate(whenWritingNull: true)));

    [Fact]
    public void A_Nullable_Member_At_The_End_Defaults_To_Null_And_A_Null_Is_Not_Written()
        => Assert.Contains(
            $"public sealed record Filter(string Name, {IgnoreNull}string? Text = null, int Page = 1, {IgnoreNull}int? MaybeZero = null, "
            + $"{IgnoreNull}bool? MaybeFalse = null, {IgnoreNull}string? Hint = null, Mood Mood = Mood.Loud, {IgnoreNull}Mood? MaybeMood = null);",
            Default.Value);

    [Fact]
    public void A_Value_That_Is_Not_Nullable_Has_The_Constant_Of_The_Source()
    {
        Assert.Contains("int Page = 1, ", Default.Value);
        Assert.Contains("Mood Mood = Mood.Loud, ", Default.Value);
        Assert.Contains("int Size = 20, ", Default.Value);
    }

    [Fact]
    public void A_Reference_That_Is_Not_Nullable_Stays_An_Argument_And_Ends_The_Run_Before_It()
    {
        // Title's "" and Tags' [] are not carried: an empty text is refused in a query, and a
        // client cannot say an empty list as a parameter's default.
        Assert.Contains(
            $"public sealed record Draft(string Title, bool Pinned, global::System.Collections.Generic.IList<string> Tags, {IgnoreNull}string? Note = null, "
            + $"int Size = 20, {IgnoreNull}int? Limit = null, {IgnoreNull}global::System.DateTime? At = null, {IgnoreNull}string? Made = null);",
            Default.Value);
        // First stands before a member that must be given: it stays as it was, and its null is sent.
        Assert.Contains($"public sealed record Pair(string? First, string Second, {IgnoreNull}string? Third = null);", Default.Value);
    }

    [Fact]
    public void A_Member_Before_One_That_Must_Be_Given_Gets_No_Default()
    {
        Assert.Contains("public sealed record Plain(string Name, string? Remark, int Count);", Default.Value);
        Assert.Contains("public sealed record Plain(string Name, string? Remark, int Count);", WhenWritingNull.Value);
    }

    [Fact]
    public void A_Member_The_Server_May_Leave_Out_Can_Be_Left_Out_By_The_Client_When_It_Is_Last()
    {
        // A positional parameter without a default is required in a request, unless the server
        // may leave the key out itself (ADR 0033, section 5).
        Assert.Contains("public sealed record Tail(string Name, int Count, string? Remark);", Default.Value);
        Assert.Contains($"public sealed record Tail(string Name, int Count, {IgnoreNull}string? Remark = null);", WhenWritingNull.Value);
    }

    [Fact]
    public void A_Derived_Record_Keeps_Its_Bases_Parameters_First_And_Passes_Them_By_Position()
    {
        Assert.Contains($"public record Entry(int Id, {IgnoreNull}string? Remark = null);", Default.Value);
        // Remark stands before Name, which must be given: no default here, although the base has one.
        Assert.Contains("public sealed record Detail(int Id, string? Remark, string Name, int Level = 2) : Entry(Id, Remark);", Default.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_Parameter_Is_Moved_Compared_With_What_Was_Generated_Before_Records_Had_Defaults(bool whenWritingNull)
    {
        // The file is what the generator of the parent commit emitted for this backend. A caller
        // who passes arguments by position must get the same members in the same places.
        using var stream = typeof(RecordDefaultsTests).Assembly.GetManifestResourceStream("RecordParameterOrder.before-223.txt")!;
        using var reader = new StreamReader(stream);
        var before = Signatures(reader.ReadToEnd());
        var now = Signatures((whenWritingNull ? WhenWritingNull : Default).Value);

        Assert.NotEmpty(before);
        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), now.Keys.Order(StringComparer.Ordinal));
        foreach (var (record, parameters) in before)
            Assert.Equal(parameters, now[record]);
    }

    /// <summary>Each record's parameters as "type name", in order, without attributes and defaults; and its base call.</summary>
    private static Dictionary<string, string> Signatures(string contracts)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in RecordDeclaration().Matches(contracts))
        {
            var parameters = Attribute().Replace(match.Groups["parameters"].Value, "");
            parameters = DefaultValue().Replace(parameters, "");
            result[match.Groups["name"].Value] = parameters + match.Groups["base"].Value;
        }
        return result;
    }

    [GeneratedRegex(@"^public (?:sealed |abstract )?record (?<name>\w+)\((?<parameters>.*?)\)(?<base> : .*)?;$", RegexOptions.Multiline)]
    private static partial Regex RecordDeclaration();

    [GeneratedRegex(@"\[property: [^\]]*\] ")]
    private static partial Regex Attribute();

    [GeneratedRegex(@" = [^,]+")]
    private static partial Regex DefaultValue();

    // ── A constant the client would read wrongly ──

    [Fact]
    public void A_Constant_Is_Not_Carried_Where_The_Server_May_Leave_The_Key_Out_Of_What_The_Client_Reads()
    {
        // Under WhenWritingDefault the server leaves out a Page of 0. System.Text.Json fills a
        // missing key with the parameter's default, so "Page = 1" would turn that 0 into a 1 for
        // a record the client also reads. Then the run starts behind it.
        var contracts = RecordDefaultsRoundTripTests.Contracts(Generate("""
            using System.Text.Json.Serialization;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.Extensions.DependencyInjection;
            namespace MyApp;

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault);
            }

            public sealed record Paged(int Size = 0, int Page = 1, string? Cursor = null);
            public sealed record Window(int Size = 0, int Page = 1);

            [ApiController, Route("p")]
            public sealed class PagesController : ControllerBase
            {
                [HttpPost] public ActionResult<Paged> Turn(Paged paged) => default!;
                [HttpPost("w")] public ActionResult<int> Open(Window window) => default!;
            }
            """));

        Assert.Contains($"public sealed record Paged(int Size, int Page, {IgnoreNull}string? Cursor = null);", contracts);
        // A record that is only sent is never read by the client.
        Assert.Contains("public sealed record Window(int Size = 0, int Page = 1);", contracts);
    }

    [Fact]
    public void A_Record_That_Is_Only_Received_Keeps_Its_Parameters_As_They_Are()
    {
        var contracts = RecordDefaultsRoundTripTests.Contracts(Generate("""
            using Microsoft.AspNetCore.Mvc;
            namespace MyApp;

            public sealed record Summary(int Id, string? Note = null, int Count = 3);

            [ApiController, Route("s")]
            public sealed class SummariesController : ControllerBase
            {
                [HttpGet] public ActionResult<Summary> Get() => default!;
            }
            """));

        Assert.Contains("public sealed record Summary(int Id, string? Note, int Count);", contracts);
    }

    private static IReadOnlyList<EmittedFile> Generate(string source)
    {
        var model = SymbolExtractor.ExtractFromCompilation(SourceCompilation.Build(source), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "MyApp",
            Target = "dotnet",
            // Not what these tests are about: the operations keep the result their action declares.
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model;
        return DotNetGenerator.Generate(model, new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", RootNamespace = "MyApp.Client", EmitBanner = false });
    }
}
