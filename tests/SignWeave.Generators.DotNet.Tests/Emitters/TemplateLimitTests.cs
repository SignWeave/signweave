using SignWeave.Core.IR;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

/// <summary>
/// #299: Scriban cuts a value longer than 1,048,576 characters, and the whole output, and appends
/// "..." without an error, unless the context says otherwise. A file of the generator may be
/// longer than that; here the doc of one type and of one operation alone is.
/// </summary>
public sealed class TemplateLimitTests
{
    private const int Length = 1_100_000;

    private static readonly string Doc = new('q', Length);

    private static Model LargeModel()
        => new()
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Large" },
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Large.Item"),
                    Name = "Item",
                    XmlDoc = Doc,
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Record,
                    Fields = [new FieldShape { Name = "id", Type = new PrimitiveRef(PrimitiveKind.Int32), IsRequired = true, Filter = FilterMetadata.Empty }],
                },
            ],
            Hubs = [],
            Rest =
            [
                new RestResource
                {
                    Name = "Items",
                    RoutePrefix = "items",
                    Operations =
                    [
                        new RestOperation
                        {
                            Name = "Get",
                            Method = RestMethod.Get,
                            Path = "",
                            Parameters = [],
                            XmlDoc = Doc,
                            Responses = [new RestResponse { StatusCode = 200, Type = new NamedTypeRef { Target = new TypeId("Large.Item") } }],
                            Filter = FilterMetadata.Empty,
                        },
                    ],
                    Filter = FilterMetadata.Empty,
                },
            ],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        };

    [Theory]
    [InlineData("Contracts.cs")]
    [InlineData("Rest/RestClients.cs")]
    public void A_File_Longer_Than_Scribans_Default_Limit_Is_Written_Whole(string path)
    {
        var files = DotNetGenerator.Generate(LargeModel(), new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });
        var file = files.Single(f => f.RelativePath == path).Contents;

        Assert.True(file.Length > 1_048_576, $"{path} has {file.Length} characters");
        // The whole doc, in one piece; a cut one would be shorter and end the file in "...".
        Assert.Contains(Doc, file, StringComparison.Ordinal);
        Assert.False(file.TrimEnd().EndsWith("...", StringComparison.Ordinal), $"{path} ends in \"...\"");
    }

    /// <summary>
    /// Scriban throws when a loop of a template runs more than 1,000 times (LoopLimit), unless the
    /// context says otherwise. The .NET readme and options templates loop over the controllers and the hubs.
    /// </summary>
    private static Model ManyControllers(int count)
        => LargeModel() with
        {
            Rest = Enumerable.Range(0, count).Select(i => new RestResource
            {
                Name = $"C{i}",
                RoutePrefix = $"c{i}",
                Operations =
                [
                    new RestOperation
                    {
                        Name = "Get",
                        Method = RestMethod.Get,
                        Path = "",
                        Parameters = [],
                        Responses = [new RestResponse { StatusCode = 204 }],
                        Filter = FilterMetadata.Empty,
                    },
                ],
                Filter = FilterMetadata.Empty,
            }).ToList(),
            Hubs = Enumerable.Range(0, count).Select(i => new HubContract
            {
                Name = $"H{i}",
                RoutePath = $"/hubs/h{i}",
                ServerMethods = [],
                ReceiverMethods = [],
                Filter = FilterMetadata.Empty,
            }).ToList(),
        };

    [Fact]
    public void More_Than_A_Thousand_Controllers_And_Hubs_Are_Generated()
    {
        var files = DotNetGenerator.Generate(ManyControllers(1_001), new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });

        Assert.Contains(files, f => f.Contents.Contains("C1000", StringComparison.Ordinal));
        Assert.Contains(files, f => f.Contents.Contains("H1000", StringComparison.Ordinal));
    }
}
