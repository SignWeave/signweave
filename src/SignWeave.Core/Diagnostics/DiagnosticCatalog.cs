namespace SignWeave.Core.Diagnostics;

/// <summary>
/// Every diagnostic SignWeave reports, with its stable code (ADR 0021). Codes are grouped by area:
/// SW1xxx serialization detection, SW2xxx REST operations, SW3xxx hubs, SW4xxx types,
/// SW5xxx configuration, SW9xxx project loading. A code is never reused for a different meaning;
/// each one is documented in <c>docs/diagnostics.md</c>.
/// </summary>
public static class DiagnosticCatalog
{
    public static readonly DiagnosticDescriptor NoJsonRegistration =
        new("SW1001", "No JSON registration detected; property and enum naming fall back to AsWritten");

    public static readonly DiagnosticDescriptor HttpJsonOptionsDiffer =
        new("SW1002", "IResult actions are serialized with HTTP JSON options that differ from AddJsonOptions");

    public static readonly DiagnosticDescriptor ProblemHttpResultStatus =
        new("SW2001", "ProblemHttpResult has a runtime status and is not part of the result type");

    public static readonly DiagnosticDescriptor FileResponseOmitted =
        new("SW2002", "Operation returns a file and is left out of the client");

    public static readonly DiagnosticDescriptor FormBoundOmitted =
        new("SW2003", "Operation binds form data and is left out of the client");

    public static readonly DiagnosticDescriptor ResponseBodiesMerged =
        new("SW2004", "A status declares different bodies");

    public static readonly DiagnosticDescriptor HubCancellationToken =
        new("SW3001", "CancellationToken on a non-streaming hub method");

    public static readonly DiagnosticDescriptor ExtensionDataConflict =
        new("SW4001", "Conflicting [JsonExtensionData] members");

    public static readonly DiagnosticDescriptor DanglingTypeReference =
        new("SW4002", "A referenced type is not generated; the reference falls back to the any-type");

    public static readonly DiagnosticDescriptor EnumConverterNamingUnknown =
        new("SW4003", "The naming policy of a custom enum converter could not be read; names are taken as written");

    public static readonly DiagnosticDescriptor UnknownConfigKey =
        new("SW5001", "Unknown key in signweave.yaml");

    public static readonly DiagnosticDescriptor IneffectiveConfigKey =
        new("SW5002", "A signweave.yaml key has no effect");

    public static readonly DiagnosticDescriptor UnknownTargetName =
        new("SW5003", "A Targets string names no configured consumer and no adapter");

    public static readonly DiagnosticDescriptor ProjectLoadFailure =
        new("SW9001", "The project could not be loaded completely");

    public static readonly DiagnosticDescriptor ProjectLoadWarning =
        new("SW9002", "Project load warning");

    public static IReadOnlyList<DiagnosticDescriptor> All { get; } =
    [
        NoJsonRegistration,
        HttpJsonOptionsDiffer,
        ProblemHttpResultStatus,
        FileResponseOmitted,
        FormBoundOmitted,
        ResponseBodiesMerged,
        HubCancellationToken,
        ExtensionDataConflict,
        DanglingTypeReference,
        EnumConverterNamingUnknown,
        UnknownConfigKey,
        IneffectiveConfigKey,
        UnknownTargetName,
        ProjectLoadFailure,
        ProjectLoadWarning,
    ];
}
