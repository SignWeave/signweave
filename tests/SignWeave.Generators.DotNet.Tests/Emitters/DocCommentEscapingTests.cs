using System.Xml.Linq;
using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #144: summaries are plain text in the IR; written into <c>/// &lt;summary&gt;</c> they must be
/// XML-escaped, or every <c>&amp;</c> and <c>&lt;</c> is a CS1570 and cuts the summary short.
/// </summary>
public sealed class DocCommentEscapingTests
{
    private const string Doc = "Billing & Shipping: the TS Results<T> union, a > b.";
    private const string Escaped = "Billing &amp; Shipping: the TS Results&lt;T&gt; union, a &gt; b.";

    private static IReadOnlyList<EmittedFile> Generate()
    {
        var model = new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Docs" },
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Docs.Item"),
                    Name = "Item",
                    XmlDoc = Doc,
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Record,
                    Fields = [new FieldShape { Name = "Id", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty }],
                },
                new EnumType
                {
                    Id = new TypeId("Docs.Kind"),
                    Name = "Kind",
                    XmlDoc = Doc,
                    Filter = FilterMetadata.Empty,
                    WireFormat = new IntegerEnumWireFormat(),
                    Members = [new EnumMember { Name = "A", IntegerValue = 0, WireName = "A", XmlDoc = Doc }],
                },
            ],
            Hubs =
            [
                new HubContract
                {
                    Name = "Docs",
                    RoutePath = "/hubs/docs",
                    ServerMethods = [new HubMethod { Name = "Ping", Parameters = [], XmlDoc = Doc, Filter = FilterMetadata.Empty }],
                    ReceiverMethods = [new HubMethod { Name = "Pong", Parameters = [], XmlDoc = Doc, Filter = FilterMetadata.Empty }],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Rest =
            [
                new RestResource
                {
                    Name = "Docs",
                    RoutePrefix = "docs",
                    Operations =
                    [
                        new RestOperation
                        {
                            Name = "Get",
                            Method = RestMethod.Get,
                            Path = "",
                            Parameters = [],
                            XmlDoc = Doc,
                            Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Docs.Item") } }],
                            Filter = FilterMetadata.Empty,
                        },
                    ],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.AsWritten },
            },
        };

        return DotNetGenerator.Generate(model, new GeneratorOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            RootNamespace = "Docs.Client",
            EmitBanner = false,
        });
    }

    private static List<string> Summaries(IEnumerable<EmittedFile> files)
        => files.SelectMany(f => f.Contents.Split('\n'))
            .Select(l => l.Trim())
            .Where(l => l.StartsWith("/// <summary>", StringComparison.Ordinal) && l.Contains("Billing", StringComparison.Ordinal))
            .ToList();

    [Fact]
    public void Every_Summary_Is_Escaped()
    {
        var summaries = Summaries(Generate());

        // Record, enum, enum member, REST operation, hub server method, hub receiver method.
        Assert.Equal(6, summaries.Count);
        Assert.All(summaries, s => Assert.Equal($"/// <summary>{Escaped}</summary>", s));
    }

    [Fact]
    public void Every_Summary_Is_Well_Formed_Xml()
    {
        Assert.All(Summaries(Generate()), s => Assert.Equal(Doc, XElement.Parse(s["/// ".Length..]).Value));
    }
}
