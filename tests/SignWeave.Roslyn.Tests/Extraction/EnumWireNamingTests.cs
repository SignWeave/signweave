using System.Text.Json;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #126: the wire name of an enum member is the one System.Text.Json's naming policy gives it,
/// also for a member that starts with an acronym. The real policies are the reference.
/// </summary>
public sealed class EnumWireNamingTests
{
    private const string Source = """
        using System.Text.Json;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Mvc;
        namespace Test;

        public sealed class CamelConverter : JsonStringEnumConverter { public CamelConverter() : base(JsonNamingPolicy.CamelCase) { } }
        public sealed class SnakeConverter : JsonStringEnumConverter { public SnakeConverter() : base(JsonNamingPolicy.SnakeCaseLower) { } }
        public sealed class KebabConverter : JsonStringEnumConverter { public KebabConverter() : base(JsonNamingPolicy.KebabCaseLower) { } }
        public sealed class UpperConverter : JsonStringEnumConverter { public UpperConverter() : base(JsonNamingPolicy.SnakeCaseUpper) { } }

        [JsonConverter(typeof(CamelConverter))] public enum Camel { IPAddress, HTTPResponse, SHA512Hash, Id, UI, OrderLine }
        [JsonConverter(typeof(SnakeConverter))] public enum Snake { IPAddress, HTTPResponse, SHA512Hash, Id, UI, OrderLine }
        [JsonConverter(typeof(KebabConverter))] public enum Kebab { IPAddress, HTTPResponse, SHA512Hash, Id, UI, OrderLine }
        [JsonConverter(typeof(UpperConverter))] public enum Upper { IPAddress, HTTPResponse, SHA512Hash, Id, UI, OrderLine }

        public sealed record Dto(Camel Camel, Snake Snake, Kebab Kebab, Upper Upper);

        [ApiController, Route("d")]
        public sealed class DtoController : ControllerBase
        {
            [HttpGet] public ActionResult<Dto> Get() => default!;
        }
        """;

    // The enum, its policy, and what the policy makes of IPAddress: the simplified algorithms
    // gave iPAddress, i_p_address, i-p-address and I_P_ADDRESS.
    public static TheoryData<string, string, string> Policies => new()
    {
        { "Camel", nameof(JsonNamingPolicy.CamelCase), "ipAddress" },
        { "Snake", nameof(JsonNamingPolicy.SnakeCaseLower), "ip_address" },
        { "Kebab", nameof(JsonNamingPolicy.KebabCaseLower), "ip-address" },
        { "Upper", nameof(JsonNamingPolicy.SnakeCaseUpper), "IP_ADDRESS" },
    };

    [Theory]
    [MemberData(nameof(Policies))]
    public void An_Enum_Members_Wire_Name_Is_What_System_Text_Json_Writes(string enumName, string policyName, string ipAddress)
    {
        var policy = policyName switch
        {
            nameof(JsonNamingPolicy.CamelCase) => JsonNamingPolicy.CamelCase,
            nameof(JsonNamingPolicy.SnakeCaseLower) => JsonNamingPolicy.SnakeCaseLower,
            nameof(JsonNamingPolicy.KebabCaseLower) => JsonNamingPolicy.KebabCaseLower,
            _ => JsonNamingPolicy.SnakeCaseUpper,
        };
        var compilation = CompilationFixture.Build(Source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        var model = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        }).Model;

        var members = model.Types.OfType<EnumType>().Single(e => e.Name == enumName).Members;

        Assert.Equal(
            members.Select(m => policy.ConvertName(m.Name)),
            members.Select(m => m.WireName));
        Assert.Equal(ipAddress, members.Single(m => m.Name == "IPAddress").WireName);
    }
}
