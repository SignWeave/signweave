using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using ShapeEcho;
using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Tests.Fixtures;
using SignWeave.Roslyn.Extraction;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// ADR 0033: what the extracted model says about a type, compared with what the framework does
/// with that same type. <c>JsonMemberPremiseTests</c> pins the framework and
/// <c>FieldAccessTests</c> the extractor; this test holds the two against each other, so that a
/// rule one of them has and the other lacks shows up.
/// <para>
/// The types are those of <c>ShapeEcho.cs</c>, compiled into this assembly and extracted from the
/// same source. For each of them and each ignore condition:
/// </para>
/// <list type="bullet">
///   <item><b>Written:</b> instances are serialized with the real serializer. Every key is a
///   field the model says the server writes, and a field whose key is missing is one the model
///   says the server may leave out.</item>
///   <item><b>Read:</b> a payload with a changed value for every member is posted to the real
///   controller. A field the model says the server reads comes back changed, one it does not
///   read comes back as the server computed it.</item>
///   <item><b>Required:</b> a payload with nothing but the keys the request shape requires is
///   accepted, and without a key the backend requires explicitly it is refused.</item>
/// </list>
/// </summary>
public sealed class ShapeConsistencyTests
{
    private const string Discriminator = "kind";

    private static readonly Guid SomeId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The ignore conditions the backend is hosted and extracted with.</summary>
    public static TheoryData<JsonIgnoreCondition> Conditions
        => [JsonIgnoreCondition.Never, JsonIgnoreCondition.WhenWritingNull, JsonIgnoreCondition.WhenWritingDefault];

    /// <summary>
    /// One action of the controller: its route, the type it takes and answers, an instance with a
    /// value in every member that is neither null nor a default, and one with as little as the
    /// nullable annotations allow.
    /// </summary>
    private sealed record Sample(string Route, Type Declared, object Full, object Bare);

    private static readonly Sample[] Samples =
    [
        new("product", typeof(Product), new Product(SomeId, "n"), new Product(Guid.Empty, "")),
        new("tag", typeof(Tag), new Tag("t"), new Tag("")),
        new("fixed-tag", typeof(FixedTag), new FixedTag { Weight = 3 }, new FixedTag()),
        new("memo", typeof(Memo), new Memo("n", "t"), new Memo("", null)),
        new(
            "tally",
            typeof(Tally),
            new Tally { Count = 2, Flag = true, Limit = 5, Token = SomeId, Note = "x", Size = 7 },
            new Tally { Size = 0 }),
        new("number", typeof(Envelope<int>), new Envelope<int> { Payload = 4, Extra = 5 }, new Envelope<int> { Payload = 0 }),
        new("text", typeof(Envelope<string>), new Envelope<string> { Payload = "p", Extra = "e" }, new Envelope<string> { Payload = "" }),
        new(
            "wrapped",
            typeof(Envelope<Memo>),
            new Envelope<Memo> { Payload = new Memo("n", "t"), Extra = new Memo("m", "u") },
            new Envelope<Memo> { Payload = new Memo("", null) }),
        new("legacy", typeof(Legacy), new Legacy { Name = "n", Next = new Legacy { Name = "x", Number = 1 }, Number = 3 }, new Legacy()),
        new(
            "strict",
            typeof(Strict),
            new Strict { Key = "k", Code = "c", Mark = "m", Free = "f" },
            new Strict { Key = null }),
        new(
            "conditional",
            typeof(Conditional),
            new Conditional { WhenNull = "a", WhenDefault = 1, Never = "n", NotRead = "r", Plain = "p" },
            new Conditional { NotRead = null }),
        new("figure", typeof(Figure), new Circle("c", 2, "h"), new Circle("", 0, null)),
        new("figure", typeof(Figure), new Square("s", 3), new Square("", 0)),
    ];

    [Theory]
    [MemberData(nameof(Conditions))]
    public void Every_Key_The_Server_Writes_Is_A_Field_And_Every_Missing_Key_May_Be_Left_Out(JsonIgnoreCondition condition)
    {
        var model = Extract(condition);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = condition };

        foreach (var sample in Samples)
        {
            var fields = FieldsOf(model, sample.Full.GetType());
            foreach (var instance in new[] { sample.Full, sample.Bare })
            {
                var written = JsonSerializer.SerializeToNode(instance, sample.Declared, options)!.AsObject();
                var what = $"{sample.Full.GetType().Name} under {condition}: {written.ToJsonString()}";

                foreach (var (key, _) in written.Where(pair => pair.Key != Discriminator))
                {
                    Assert.True(
                        fields.Any(f => Key(f) == key && f.IsWrittenByServer),
                        $"{what}\nThe server writes '{key}', which the model has no written field for.");
                }

                foreach (var field in fields.Where(f => f.IsWrittenByServer && !written.ContainsKey(Key(f))))
                {
                    Assert.True(
                        field.MayBeOmittedByServer,
                        $"{what}\nThe server left out '{Key(field)}', which the model says it always writes.");
                }

                foreach (var field in fields.Where(f => !f.IsWrittenByServer))
                    Assert.False(written.ContainsKey(Key(field)), $"{what}\nThe server wrote '{Key(field)}', which the model says it never writes.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Conditions))]
    public async Task The_Server_Reads_Exactly_The_Fields_Of_The_Request_Shape(JsonIgnoreCondition condition)
    {
        var model = Extract(condition);
        await using var host = await ShapeEchoHost.StartAsync(condition);

        foreach (var sample in Samples)
        {
            var fields = FieldsOf(model, sample.Full.GetType());
            var payload = Changed(Everything(sample));
            var what = $"{sample.Full.GetType().Name} under {condition}: {payload.ToJsonString()}";

            var (status, answer) = await Post(host, sample.Route, payload);
            Assert.True(status == HttpStatusCode.OK, $"{what}\n{(int)status} {answer}");
            var read = JsonNode.Parse(answer)!.AsObject();

            foreach (var field in fields.Where(f => f.IsWrittenByServer && payload[Key(f)] is JsonValue))
            {
                var sent = payload[Key(field)]!.ToJsonString();
                // The answer is written with the ignore condition: a changed value that happens
                // to be a default (a flag turned off) is left out there, and was read all the same.
                var back = read[Key(field)]?.ToJsonString() ?? (field.MayBeOmittedByServer && sent is "false" or "0" ? sent : null);
                if (field.IsReadByServer)
                    Assert.True(sent == back, $"{what}\nThe model says the server reads '{Key(field)}', but {sent} came back as {back}.");
                else
                    Assert.True(sent != back, $"{what}\nThe model says the server does not read '{Key(field)}', but {sent} came back.");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Conditions))]
    public async Task A_Request_With_Nothing_But_The_Required_Keys_Is_Accepted(JsonIgnoreCondition condition)
    {
        var model = Extract(condition);
        await using var host = await ShapeEchoHost.StartAsync(condition);

        foreach (var sample in Samples)
        {
            var payload = Minimal(model, sample);

            var (status, answer) = await Post(host, sample.Route, payload);

            Assert.True(
                status == HttpStatusCode.OK,
                $"{sample.Full.GetType().Name} under {condition}: {payload.ToJsonString()}\n{(int)status} {answer}");
        }
    }

    [Theory]
    [MemberData(nameof(Conditions))]
    public async Task A_Request_Without_A_Key_The_Backend_Requires_Explicitly_Is_Refused(JsonIgnoreCondition condition)
    {
        var model = Extract(condition);
        await using var host = await ShapeEchoHost.StartAsync(condition);
        var refused = 0;

        foreach (var sample in Samples)
        {
            foreach (var field in FieldsOf(model, sample.Full.GetType()).Where(f => f.IsExplicitlyRequired))
            {
                var payload = Minimal(model, sample);
                Assert.True(payload.Remove(Key(field)), $"The minimal payload of {sample.Route} has no '{Key(field)}'.");

                var (status, _) = await Post(host, sample.Route, payload);

                Assert.True(
                    status == HttpStatusCode.BadRequest,
                    $"{sample.Full.GetType().Name} under {condition}: without '{Key(field)}' the answer is {(int)status}.");
                refused++;
            }
        }

        // The required modifier, [JsonRequired] and [Required] of Strict, and the required payload of the three envelopes.
        Assert.Equal(6, refused);
    }

    // ── What the model says ──

    /// <summary>Whether the request shape may leave the field's key out.</summary>
    private static bool IsOptionalInRequest(FieldShape field) => TypeShapes.IsOptionalIn(field, TypeDirections.Sent);

    private static string Key(FieldShape field) => field.WireName ?? JsonNamingPolicy.CamelCase.ConvertName(field.Name);

    /// <summary>The fields of the record for a runtime type, those of its bases included.</summary>
    private static IReadOnlyList<FieldShape> FieldsOf(Model model, Type type)
    {
        var id = "ShapeEcho." + (type.IsGenericType ? type.Name[..type.Name.IndexOf('`')] + "<T>" : type.Name);
        var records = model.Types.OfType<RecordType>().ToDictionary(r => r.Id.Value);
        Assert.True(records.ContainsKey(id), $"The model has no record {id}.");

        var chain = new List<RecordType>();
        for (var current = records[id]; current is not null;)
        {
            chain.Insert(0, current);
            current = current.BaseType is { } baseId ? records.GetValueOrDefault(baseId.Value) : null;
        }

        return TypeShapes.Merge(chain.SelectMany(r => r.Fields));
    }

    // ── Payloads ──

    /// <summary>The full instance with every key, whatever the ignore condition.</summary>
    private static JsonObject Everything(Sample sample)
        => JsonSerializer.SerializeToNode(sample.Full, sample.Declared, new JsonSerializerOptions(JsonSerializerDefaults.Web))!.AsObject();

    /// <summary>The payload with another value for every member that is a single value.</summary>
    private static JsonObject Changed(JsonObject payload)
    {
        var changed = new JsonObject();
        foreach (var (key, value) in payload)
        {
            changed[key] = key == Discriminator ? value!.DeepClone() : value switch
            {
                JsonValue single when single.TryGetValue<bool>(out var flag) => JsonValue.Create(!flag),
                JsonValue single when single.TryGetValue<double>(out var number) => JsonValue.Create(number + 1000),
                JsonValue single when Guid.TryParse(single.GetValue<string>(), out _) => JsonValue.Create("99999999-9999-9999-9999-999999999999"),
                JsonValue single => JsonValue.Create(single.GetValue<string>() + "~"),
                _ => value?.DeepClone(),
            };
        }

        return changed;
    }

    /// <summary>Nothing but the keys the request shape requires, and the discriminator.</summary>
    private static JsonObject Minimal(Model model, Sample sample)
    {
        var required = FieldsOf(model, sample.Full.GetType())
            .Where(f => f.IsReadByServer && !IsOptionalInRequest(f))
            .Select(Key)
            .ToHashSet(StringComparer.Ordinal);

        var minimal = new JsonObject();
        foreach (var (key, value) in Everything(sample).Where(pair => pair.Key == Discriminator || required.Contains(pair.Key)))
            minimal[key] = value?.DeepClone();
        return minimal;
    }

    private static async Task<(HttpStatusCode Status, string Body)> Post(ShapeEchoHost host, string route, JsonObject payload)
    {
        var response = await host.Client.PostAsync("/shapes/" + route, new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json"));
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    // ── The model ──

    /// <summary>The model of <c>ShapeEcho.cs</c>, which is embedded in this assembly.</summary>
    private static Model Extract(JsonIgnoreCondition condition)
    {
        // The usings an SDK project adds implicitly; the controller's file relies on them.
        const string ImplicitUsings = """
            global using System;
            global using System.Collections.Generic;
            global using System.Linq;
            global using System.Threading.Tasks;
            """;
        using var stream = typeof(ShapeConsistencyTests).Assembly.GetManifestResourceStream("ShapeEcho.cs")
            ?? throw new InvalidOperationException("The embedded resource ShapeEcho.cs is missing.");
        using var reader = new StreamReader(stream);

        var parse = new CSharpParseOptions(LanguageVersion.CSharp12);
        var compilation = CSharpCompilation.Create(
            "ShapeEcho",
            [CSharpSyntaxTree.ParseText(reader.ReadToEnd(), parse), CSharpSyntaxTree.ParseText(ImplicitUsings, parse)],
            SampleBackendCompilation.BuildSharedReferences(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "The backend does not compile for extraction:\n" + string.Join("\n", errors));

        // The backend takes its condition as an argument, which detection cannot read; the
        // config says it, as a backend with options built elsewhere would.
        var config = SignWeave.Config.ConfigLoader.Parse($"serialization:\n  rest:\n    defaultIgnoreCondition: {condition}\n");
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "ShapeEcho",
            Target = "typescript",
            Config = config,
        }).Model;
    }
}
