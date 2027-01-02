namespace SignWeave.Core.Diagnostics;

/// <summary>
/// Every diagnostic SignWeave reports, with its stable code (ADR 0021). Codes are grouped by area:
/// SW1xxx serialization detection, SW2xxx REST operations, SW3xxx hubs, SW4xxx types,
/// SW5xxx configuration, SW9xxx project loading. A code is never reused for a different meaning;
/// each one is documented in <c>docs/diagnostics.md</c>. A code is a warning unless its descriptor says
/// <see cref="DiagnosticSeverity.Info"/> (ADR 0039) or <see cref="DiagnosticSeverity.Error"/> (#260). Retired: SW2002 (file responses) and SW2003 (form-bound actions), ADR 0026.
/// </summary>
public static class DiagnosticCatalog
{
    public static readonly DiagnosticDescriptor NoJsonRegistration =
        new("SW1001", "No JSON registration detected; property and enum naming fall back to AsWritten");

    public static readonly DiagnosticDescriptor HttpJsonOptionsDiffer =
        new("SW1002", "IResult actions are serialized with HTTP JSON options that differ from AddJsonOptions");

    public static readonly DiagnosticDescriptor NamingPolicyUnreadable =
        new("SW1003", "A naming policy was found but cannot be evaluated from the source; names are taken as written");

    public static readonly DiagnosticDescriptor JsonSettingUnread =
        new("SW1004", "A JSON setting was found in the options but cannot be read from the source");

    public static readonly DiagnosticDescriptor RuntimeStatusResult =
        new("SW2001", "A result with a runtime status (ProblemHttpResult, JsonHttpResult<T>) is not part of the result type");

    public static readonly DiagnosticDescriptor FormFieldOmitted =
        new("SW2005", "A form parameter or member can't be sent as a form value and is left out of the form");

    public static readonly DiagnosticDescriptor ResponseBodiesMerged =
        new("SW2004", "A status has different bodies that a client cannot tell apart");

    public static readonly DiagnosticDescriptor UnknownSuccessResponse =
        new("SW2006", "Neither the return type nor an annotation says what an action answers on success");

    public static readonly DiagnosticDescriptor QueryMemberOmitted =
        new("SW2007", "A query parameter or a member of a query object can't be sent as a query value and is left out of the request");

    public static readonly DiagnosticDescriptor ParameterUnreachable =
        new("SW2008", "A parameter's value cannot reach the action as its own");

    public static readonly DiagnosticDescriptor AppResponseSettingUnreadable =
        new("SW2009", "An app-wide response setting was found in the source but could not be read");

    public static readonly DiagnosticDescriptor IndistinguishableActions =
        new("SW2010", "Actions that answer the same HTTP method and route are left out of the client");

    public static readonly DiagnosticDescriptor RouteTokenUnresolved =
        new("SW2011", "A route token has no known value; the action is left out of the client");

    public static readonly DiagnosticDescriptor PlaceholderWithoutValue =
        new("SW2012", "Nothing fills a route placeholder the route needs; it is sent as written");

    public static readonly DiagnosticDescriptor BodyOnGet =
        new("SW2013", "An action reads a parameter from the body of a GET or HEAD request");

    public static readonly DiagnosticDescriptor FurtherRoutes =
        new("SW2014", "An action has several routes; the client method is for the first");

    public static readonly DiagnosticDescriptor ActionWithoutHttpMethod =
        new("SW2015", "An action without an HTTP method attribute is left out of the client");

    public static readonly DiagnosticDescriptor OverloadsNumbered =
        new("SW2016", "Overloads are numbered because a name their routes give them is another action's");

    public static readonly DiagnosticDescriptor ActionsNotToldApart =
        new("SW2017", "Actions of one route may be told apart by something that is not read; the client calls the first");

    public static readonly DiagnosticDescriptor OverloadNotReached =
        new("SW2018", "An action that consumes another content type than the client sends is left out");

    public static readonly DiagnosticDescriptor StreamingResponse =
        new("SW2019", "An action streams its response, which the clients cannot read: the client has its URL only");

    public static readonly DiagnosticDescriptor MemoryTypeNotBound =
        new("SW2020", "A memory type of bytes is read from the route, the query or a form, where model binding cannot read it");

    public static readonly DiagnosticDescriptor MinimalApisNotRead =
        new("SW2021", "The backend has minimal API endpoints, which are not part of the client");

    public static readonly DiagnosticDescriptor BoundControllerProperty =
        new("SW2022", "A controller property is bound from the request; the client has no parameter for it");

    public static readonly DiagnosticDescriptor OwnModelBinder =
        new("SW2023", "A query parameter is read by a model binder of its own; the client cannot know which keys and texts it reads");

    public static readonly DiagnosticDescriptor EnumTypeConverter =
        new("SW2026", "An enum in a query, form, route or header value has a type converter of its own; the client cannot know which text it reads");

    public static readonly DiagnosticDescriptor OwnResultUnread =
        new("SW2027", "A result type that is none of the framework's HttpResults types does not say its response in a form SignWeave reads; the client does not have that response");

    public static readonly DiagnosticDescriptor NavigationResult =
        new("SW2028", "An action answers with a redirect, a challenge, a sign-in or a sign-out; a client that follows redirects gets what the target answers, which it cannot type");

    public static readonly DiagnosticDescriptor ValidationErrorsNotWritten =
        new("SW2029", "An action returns TypedResults.ValidationProblem in a backend that calls AddProblemDetails(), which writes it without its errors; the client has errors as optional");

    public static readonly DiagnosticDescriptor ProblemMembersNotWritten =
        new("SW2037", "An action answers a ProblemDetails subclass or a validation problem through the problem writer in a backend that calls AddProblemDetails(), which writes it without the subclass's own members, its discriminator or errors; the client has them as optional");

    public static readonly DiagnosticDescriptor ProblemPairUntold =
        new("SW2038", "Operations answer a status with the framework's plain ProblemDetails or a validation problem, which nothing on the wire tells apart; the client hands out both untold");

    public static readonly DiagnosticDescriptor RouteOptionsUnread =
        new("SW2039", "RouteOptions are configured in a way that leaves LowercaseUrls in doubt; the paths stay as written and may differ in case from the links the backend writes");

    public static readonly DiagnosticDescriptor AsyncSuffixUnread =
        new("SW2040", "The backend sets MvcOptions.SuppressAsyncSuffixInActionNames in a way that is not read; the client leaves a trailing Async out of [action], which may be a path the backend does not serve");

    public static readonly DiagnosticDescriptor UndeclaredStatusAnswered =
        new("SW2024", "An action answers a success status it does not declare; the TypeScript client takes it as the catch-all arm");

    public static readonly DiagnosticDescriptor FormKeyIsParameterName =
        new("SW2025", "A form DTO's only key is its parameter's name; MVC's own binding reads that key behind the prefix and binds nothing from it");

    public static readonly DiagnosticDescriptor ParameterWithoutSourceOmitted =
        new("SW2030", "A parameter of a controller without [ApiController] names no source and cannot be sent as query values; it is left out");

    public static readonly DiagnosticDescriptor ConventionalRouteNotRead =
        new("SW2031", "An action that only a conventional route reaches is left out of the client");

    public static readonly DiagnosticDescriptor ControllerWithoutSource =
        new("SW2032", "A controller ASP.NET Core serves from a referenced assembly is declared where its source is not available; no client has it");

    public static readonly DiagnosticDescriptor ApplicationPartsNotRead =
        new("SW2033", "The application parts are changed in code that is not read; a controller of a referenced project is generated as served by default");

    public static readonly DiagnosticDescriptor ClassificationRepeatsMethod =
        new("SW2034", "[ClientQuery] or [ClientMutation] says what the action's HTTP method says already");

    public static readonly DiagnosticDescriptor QueryWithUnsafeMethod =
        new("SW2035", "A PUT, PATCH or DELETE action is classified as a query");

    public static readonly DiagnosticDescriptor QueryWithoutCacheEntry =
        new("SW2036", "An action classified as a query against its HTTP method answers or takes a file, or streams, and gets no TanStack Query entry");

    public static readonly DiagnosticDescriptor HeaderParameterOmitted =
        new("SW2050", "A [FromHeader] parameter can't be sent as a header by the client and is left out of the client method");

    public static readonly DiagnosticDescriptor HeaderNotSettableInBrowser =
        new("SW2051", "A [FromHeader] parameter names a header a browser does not let a page set");

    public static readonly DiagnosticDescriptor ServiceNotProven =
        new("SW2052", "A parameter may be a service the container injects, but nothing proves it; it stays a parameter of the client method");

    public static readonly DiagnosticDescriptor HubCancellationToken =
        new("SW3001", "CancellationToken on a hub method that does not return a stream");

    public static readonly DiagnosticDescriptor HubStreamResult =
        new("SW3002", "A hub method that returns a stream is left out of the client");

    public static readonly DiagnosticDescriptor HubStreamParameter =
        new("SW3003", "A stream parameter of a hub method is untyped");

    public static readonly DiagnosticDescriptor HubMethodNameTaken =
        new("SW3004", "A hub method or event SignalR refuses or no client can type: two methods of one name on the wire, a generic one, or a parameter passed by reference; the client has none of them");

    public static readonly DiagnosticDescriptor HubSendEventNotApplied =
        new("SW3005", "A [HubSendEvent] is not applied");

    public static readonly DiagnosticDescriptor HubWithoutEvents =
        new("SW3006", "A plain hub declares no events; its client has none");

    public static readonly DiagnosticDescriptor HubRouteNotRead =
        new("SW3007", "The path of a hub's MapHub call cannot be read; the generated client has no URL for the hub");

    public static readonly DiagnosticDescriptor HubNotMapped =
        new("SW3008", "No MapHub call is found for a hub; the generated client assumes /hubs/{name}");

    public static readonly DiagnosticDescriptor HubMappedTwice =
        new("SW3009", "A hub is mapped at several paths; the generated client uses the first");

    public static readonly DiagnosticDescriptor HubWithoutSource =
        new("SW3010", "A hub that a MapHub call maps is declared where its source is not available; no client has it");

    public static readonly DiagnosticDescriptor HubPolymorphicByRuntimeType =
        new("SW3020", "SignalR writes a hub method's result or an event's argument with another discriminator than its declared union has; it is left out of the client");

    public static readonly DiagnosticDescriptor HubAsyncStreamInPayload =
        new("SW3021", "A hub method's result or an event's argument contains an IAsyncEnumerable<T>, which the hub cannot send; it is left out of the client");

    public static readonly DiagnosticDescriptor HubPayloadWrittenOtherwise =
        new("SW3022", "A hub member reaches a type REST uses too, which the hubs' JSON options write otherwise; it is left out of the client");

    public static readonly DiagnosticDescriptor ExtensionDataConflict =
        new("SW4001", "Conflicting [JsonExtensionData] members");

    public static readonly DiagnosticDescriptor DanglingTypeReference =
        new("SW4002", "A referenced type is not generated; the reference falls back to the any-type");

    public static readonly DiagnosticDescriptor EnumConverterNamingUnknown =
        new("SW4003", "The naming policy of a custom enum converter could not be read; names are taken as written");

    public static readonly DiagnosticDescriptor PropertyRenameNotApplied =
        new("SW4004", "A [ClientRename] on a property is not applied");

    public static readonly DiagnosticDescriptor AttributeWithoutEffect =
        new("SW4005", "A SignWeave attribute stands where it has no effect");

    public static readonly DiagnosticDescriptor EnumMemberNotSafeInteger =
        new("SW4006", "An integer enum has a member beyond the integers JavaScript has exactly");

    public static readonly DiagnosticDescriptor EnumMembersShareJsonName =
        new("SW4009", "Members of a string enum have the same JSON name; JSON cannot tell them apart");

    public static readonly DiagnosticDescriptor VariantWithoutDiscriminator =
        new("SW4007", "A polymorphic type lists a derived type without a discriminator; the dotnet client reads such a value as the base");

    public static readonly DiagnosticDescriptor GenericPolymorphicType =
        new("SW4008", "A generic type lists derived types, or a type lists a generic derived type; the client has it as a plain record, without its derived types");

    public static readonly DiagnosticDescriptor UnknownConfigKey =
        new("SW5001", "Unknown key in signweave.yaml");

    public static readonly DiagnosticDescriptor IneffectiveConfigKey =
        new("SW5002", "A signweave.yaml key has no effect");

    public static readonly DiagnosticDescriptor UnknownTargetName =
        new("SW5003", "A Targets string names no configured consumer and no adapter");

    public static readonly DiagnosticDescriptor UnknownConfigType =
        new("SW5004", "A type named in signweave.yaml is not a type of the backend");

    public static readonly DiagnosticDescriptor OperationPatternRepeatsMethod =
        new("SW5005", "An operations pattern without a wildcard classifies its action as its HTTP method does already");

    public static readonly DiagnosticDescriptor OperationPatternPartlyRepeatsMethod =
        new("SW5006", "An operations pattern classifies some of its actions as their HTTP method does already", DiagnosticSeverity.Info);

    public static readonly DiagnosticDescriptor UnmatchedOperationPattern =
        new("SW5007", "An operations pattern matches no action of the backend");

    public static readonly DiagnosticDescriptor ConfigContradictsSource =
        new("SW5008", "A signweave.yaml key says the opposite of what the backend's source shows; the key is applied");

    public static readonly DiagnosticDescriptor ProjectLoadFailure =
        new("SW9001", "The project could not be loaded completely", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor ProjectLoadWarning =
        new("SW9002", "Project load warning");

    public static readonly DiagnosticDescriptor CompilerErrors =
        new("SW9003", "The backend or a project it references does not compile", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor UnresolvedReferencedTypes =
        new("SW9004", "A type the model reads cannot be resolved in the backend's compilation", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor NoSourceFiles =
        new("SW9005", "The backend project has no source files", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor ProjectNotOpened =
        new("SW9006", "MSBuild could not open the project", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor NothingToGenerate =
        new("SW9007", "No controller and no hub is generated; the client has no operation");

    public static readonly DiagnosticDescriptor CompilerErrorsOfUnloadedCode =
        new("SW9008", "A source generator or a referenced project could not be loaded; the compiler errors it may explain do not stop the run");

    public static readonly DiagnosticDescriptor ProjectLanguageNotRead =
        new("SW9009", "A referenced project is in a language the generator does not read; its types are unknown");

    public static readonly DiagnosticDescriptor ReferencedProjectWithoutSources =
        new("SW9010", "A referenced project has no C# source");

    /// <summary><c>SW9011</c>: the process that loads the project stopped answering (#453).</summary>
    public static readonly DiagnosticDescriptor ProjectLoadTimedOut =
        new("SW9011", "MSBuild did not answer while the project was loaded", DiagnosticSeverity.Error);

    public static IReadOnlyList<DiagnosticDescriptor> All { get; } =
    [
        NoJsonRegistration,
        HttpJsonOptionsDiffer,
        NamingPolicyUnreadable,
        JsonSettingUnread,
        RuntimeStatusResult,
        ResponseBodiesMerged,
        FormFieldOmitted,
        UnknownSuccessResponse,
        QueryMemberOmitted,
        ParameterUnreachable,
        AppResponseSettingUnreadable,
        IndistinguishableActions,
        RouteTokenUnresolved,
        PlaceholderWithoutValue,
        BodyOnGet,
        FurtherRoutes,
        ActionWithoutHttpMethod,
        OverloadsNumbered,
        ActionsNotToldApart,
        OverloadNotReached,
        StreamingResponse,
        MemoryTypeNotBound,
        MinimalApisNotRead,
        BoundControllerProperty,
        OwnModelBinder,
        EnumTypeConverter,
        OwnResultUnread,
        NavigationResult,
        ValidationErrorsNotWritten,
        ProblemMembersNotWritten,
        ProblemPairUntold,
        RouteOptionsUnread,
        AsyncSuffixUnread,
        UndeclaredStatusAnswered,
        FormKeyIsParameterName,
        ParameterWithoutSourceOmitted,
        ConventionalRouteNotRead,
        ControllerWithoutSource,
        ApplicationPartsNotRead,
        ClassificationRepeatsMethod,
        QueryWithUnsafeMethod,
        QueryWithoutCacheEntry,
        HeaderParameterOmitted,
        HeaderNotSettableInBrowser,
        ServiceNotProven,
        HubCancellationToken,
        HubStreamResult,
        HubStreamParameter,
        HubMethodNameTaken,
        HubSendEventNotApplied,
        HubWithoutEvents,
        HubRouteNotRead,
        HubNotMapped,
        HubMappedTwice,
        HubWithoutSource,
        HubPolymorphicByRuntimeType,
        HubAsyncStreamInPayload,
        HubPayloadWrittenOtherwise,
        ExtensionDataConflict,
        DanglingTypeReference,
        EnumConverterNamingUnknown,
        PropertyRenameNotApplied,
        AttributeWithoutEffect,
        EnumMemberNotSafeInteger,
        EnumMembersShareJsonName,
        VariantWithoutDiscriminator,
        GenericPolymorphicType,
        UnknownConfigKey,
        IneffectiveConfigKey,
        UnknownTargetName,
        UnknownConfigType,
        OperationPatternRepeatsMethod,
        OperationPatternPartlyRepeatsMethod,
        UnmatchedOperationPattern,
        ConfigContradictsSource,
        ProjectLoadFailure,
        ProjectLoadWarning,
        CompilerErrors,
        UnresolvedReferencedTypes,
        NoSourceFiles,
        ProjectNotOpened,
        NothingToGenerate,
        CompilerErrorsOfUnloadedCode,
        ProjectLanguageNotRead,
        ReferencedProjectWithoutSources,
        ProjectLoadTimedOut,
    ];
}
