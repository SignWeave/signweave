using SignWeave.Core.IR;
using SignWeave.Tests.Shared;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #301: a type parameter that no member of an interface uses gets a <c>_</c> in front, so
/// <c>noUnusedParameters</c> does not report it (TS6133). Extension data of a type parameter
/// (<c>[key: string]: T</c>) is a use. The extractor writes extension data as <c>unknown</c>
/// today, so this model is built by hand; <c>GenericMemberRoundTripTests</c> covers the rest
/// from a backend's source.
/// </summary>
public sealed class TypeParameterNameTests
{
    private static readonly IReadOnlyList<EmittedFile> Files = TypeScriptGenerator.Generate(
        new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Backend" },
            Types =
            [
                new RecordType
                {
                    Id = new TypeId("Backend.Open"),
                    Name = "Open",
                    Filter = FilterMetadata.Empty,
                    SourceKind = RecordSourceKind.Class,
                    Directions = TypeDirections.Received,
                    TypeParameters = [new TypeParameter("T")],
                    Fields = [],
                    AdditionalProperties = new AdditionalProperties { ValueType = new TypeParameterRef("T"), MemberName = "Rest" },
                },
            ],
            Rest = [],
            Hubs = [],
            Serialization = new SerializationContext
            {
                Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
                SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            },
        },
        new GeneratorOptions { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", EmitBanner = false });

    private static string Schema => Files.Single(f => f.RelativePath == "schema.ts").Contents;

    [Fact]
    public void Extension_Data_Of_A_Type_Parameter_Uses_It()
        => Assert.Contains("export interface Open<T> {\n    [key: string]: T;\n}\n", Schema, StringComparison.Ordinal);

    [TypeScriptFact]
    public void The_Schema_Type_Checks()
        => TypeScriptCheck.AssertTypeChecks([("schema.ts", Schema)]);
}
