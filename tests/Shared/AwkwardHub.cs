using SignWeave.Core.IR;

namespace SignWeave.Tests.Shared;

/// <summary>
/// #173: a model with a hub whose method and event have parameters named like words TypeScript
/// reserves and like the names the generated hub client declares, for the wrappers' type checks.
/// The round trip of the plain clients is in <c>HubParameterNameRoundTripTests</c>.
/// </summary>
internal static class AwkwardHub
{
    public static Model Model()
    {
        HubParameter Text(string name) => new() { Name = name, Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true };

        return new Model
        {
            Header = new ModelHeader { IrVersion = "0.1.0", GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
            Types = [],
            Rest = [],
            Hubs =
            [
                new HubContract
                {
                    Name = "Odd",
                    RoutePath = "/hubs/odd",
                    ServerMethods =
                    [
                        new HubMethod
                        {
                            Name = "Remove",
                            Parameters = [Text("delete"), Text("function"), Text("connection"), Text("connection_"), Text("client")],
                            ReturnType = new PrimitiveRef(PrimitiveKind.String),
                            Filter = FilterMetadata.Empty,
                        },
                    ],
                    ReceiverMethods =
                    [
                        new HubMethod
                        {
                            Name = "Removed",
                            Parameters = [Text("class"), Text("handler"), Text("wrapped"), Text("state")],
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
    }
}
