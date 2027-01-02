using SignWeave.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps a <see cref="HubDiscovery"/> to a <see cref="HubContract"/>: hub class
/// → ServerMethods (the methods SignalR lets a client invoke, inherited ones included), and
/// optional receiver interface → ReceiverMethods (its methods and those of its base interfaces).
/// </summary>
internal static class HubExtractor
{
    public static HubContract? Extract(
        HubDiscovery discovery, TypeRegistry registry, FilterContext filter, ICollection<SignWeaveDiagnostic>? warnings = null,
        Analysis.ServiceRegistrations? services = null)
    {
        // Apply filter: skip excluded hubs entirely.
        var decision = filter.Resolve(discovery.HubClass);
        if (!decision.IsIncluded)
            return null;

        // If [ClientRename] is set, use it verbatim; otherwise strip "Hub" suffix.
        var name = decision.RenamedTo
            ?? (discovery.HubClass.Name.EndsWith("Hub", StringComparison.Ordinal)
                ? discovery.HubClass.Name[..^"Hub".Length]
                : discovery.HubClass.Name);

        var serverMethods = ExtractServerMethods(discovery.HubClass, registry, filter, decision, warnings, services ?? Analysis.ServiceRegistrations.None);
        var interfaceEvents = discovery.ReceiverInterface is null
            ? Array.Empty<HubMethod>()
            : ExtractReceiverMethods(discovery.HubClass, discovery.ReceiverInterface, registry, filter, decision, warnings);
        var declaredEvents = DeclaredEvents(discovery.HubClass);
        var receiverMethods = interfaceEvents
            .Concat(ExtractDeclaredEvents(discovery.HubClass, declaredEvents, interfaceEvents, registry, filter, decision, warnings))
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .ToList();

        // ADR 0008: a hub's events have to be declared. A plain Hub may still send events with
        // Clients.*.SendAsync("name", …), which is not read (no call-site inference, ADR 0019),
        // so a client without any is said, not left to be found out (#63).
        if (discovery.ReceiverInterface is null && declaredEvents.Count == 0 && serverMethods.Count > 0)
            warnings?.Add(BuildNoEventsDiagnostic(discovery.HubClass));

        TypeRef? receiverInterfaceRef = discovery.ReceiverInterface is null
            ? null
            : TypeRefBuilder.Build(discovery.ReceiverInterface, registry);

        // The .NET façade and the TypeScript entry point (#88) both build a hub's URL from what is read.
        var routePath = discovery.Route is { } route ? route.Path : discovery.DefaultPath;
        if (serverMethods.Count + receiverMethods.Count > 0)
        {
            if (discovery.Route is { Why: { } why })
                warnings?.Add(BuildUnreadRouteDiagnostic(discovery.HubClass, why));
            else if (discovery.Route is null)
                warnings?.Add(BuildUnmappedDiagnostic(discovery.HubClass, discovery.DefaultPath));
            else if (discovery.Route is { Path: { } used, OtherPaths.Count: > 0 })
                warnings?.Add(BuildMappedTwiceDiagnostic(discovery.HubClass, used, discovery.Route.OtherPaths));
        }

        return new HubContract
        {
            Name = name,
            RoutePath = routePath,
            ServerMethods = serverMethods,
            ReceiverMethods = receiverMethods,
            ReceiverInterface = receiverInterfaceRef,
            Filter = filter.ToMetadata(decision),
        };
    }

    private static IReadOnlyList<HubMethod> ExtractServerMethods(
        INamedTypeSymbol hub, TypeRegistry registry, FilterContext filter, FilterDecision classDecision,
        ICollection<SignWeaveDiagnostic>? warnings, Analysis.ServiceRegistrations services)
    {
        var methods = new List<HubMethod>();
        var invocable = InvocableMethods(hub);

        // SignalR refuses a generic method and a parameter passed by reference when MapHub runs
        // (#253): the application does not start, and the client cannot call such a method.
        var unsupported = invocable.Where(m => WhyRefused(m) is not null).ToHashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        foreach (var method in unsupported)
        {
            var refusal = BuildRefusedMethodDiagnostic(hub, method, WhyRefused(method)!);
            warnings?.Add(refusal);
            filter.Recorder?.Refused(method, refusal);
        }
        invocable = invocable.Where(m => !unsupported.Contains(m)).ToList();

        // SignalR refuses to start an application whose hub has two methods of one name (#174):
        // an overload, or a [HubMethodName] that another method has, in any case. Neither can be
        // called, and the client gets none of them.
        var refused = invocable
            .GroupBy(InvocationName, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .ToList();
        foreach (var group in refused)
        {
            var duplicate = BuildDuplicateNameDiagnostic(hub, group.Key, group.ToList());
            warnings?.Add(duplicate);
            foreach (var member in group)
                filter.Recorder?.Refused(member, duplicate);
        }
        var left = refused.SelectMany(g => g).ToHashSet<IMethodSymbol>(SymbolEqualityComparer.Default);

        foreach (var member in invocable)
        {
            if (left.Contains(member))
                continue;

            var built = BuildHubMethod(member, registry, filter, classDecision, warnings: warnings, hub: hub, services: services);
            if (built is not null)
                methods.Add(built);
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The methods of a hub a client can invoke, as SignalR finds them (<c>HubReflectionHelper</c>,
    /// #69): the public instance methods of the hub class and of its base classes up to
    /// <c>Hub</c>, an overridden method once, in its most derived form. Left out are an override of
    /// a method of <c>object</c> (<c>ToString</c>) or of <c>Hub</c> (<c>OnConnectedAsync</c>), and
    /// the implementation of <c>IDisposable.Dispose</c>. A method hidden with <c>new</c> stays, as
    /// it does for SignalR, which then sees two methods of one name.
    /// </summary>
    /// <remarks>Derived classes first, each in the order of its declarations.</remarks>
    internal static IReadOnlyList<IMethodSymbol> InvocableMethods(INamedTypeSymbol hub)
    {
        var methods = new List<IMethodSymbol>();
        var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        var dispose = DisposeImplementation(hub);
        for (var type = hub; type is not null && !IsSignalRHub(type); type = type.BaseType)
        {
            foreach (var member in type.GetMembers().OfType<IMethodSymbol>())
            {
                if (member.MethodKind != MethodKind.Ordinary)
                    continue;
                if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                    continue;
                // A more derived class overrides it: SignalR calls that one.
                if (overridden.Contains(member.OriginalDefinition))
                    continue;
                for (var o = member.OverriddenMethod; o is not null; o = o.OverriddenMethod)
                    overridden.Add(o.OriginalDefinition);
                // Chain-walk rather than name-match, so a method that happens to have the name of
                // a lifecycle method without overriding it stays.
                if (RootDefinition(member).ContainingType is { } root
                    && (root.SpecialType == SpecialType.System_Object || IsSignalRHub(root)))
                {
                    continue;
                }
                if (dispose is not null && SymbolEqualityComparer.Default.Equals(member.OriginalDefinition, dispose.OriginalDefinition))
                    continue;

                methods.Add(member);
            }
        }
        return methods;
    }

    /// <summary><c>Microsoft.AspNetCore.SignalR.Hub</c> or <c>Hub&lt;T&gt;</c>.</summary>
    private static bool IsSignalRHub(INamedTypeSymbol type)
        => type.OriginalDefinition.ToDisplayString() is "Microsoft.AspNetCore.SignalR.Hub" or "Microsoft.AspNetCore.SignalR.Hub<T>";

    /// <summary>The method a method overrides at the top of the chain, or the method itself.</summary>
    private static IMethodSymbol RootDefinition(IMethodSymbol method)
    {
        var root = method;
        while (root.OverriddenMethod is { } next)
            root = next;
        return root;
    }

    /// <summary>The hub's implementation of <c>IDisposable.Dispose</c>, which SignalR does not call.</summary>
    private static IMethodSymbol? DisposeImplementation(INamedTypeSymbol hub)
    {
        var disposable = hub.AllInterfaces.FirstOrDefault(i => i.SpecialType == SpecialType.System_IDisposable);
        return disposable?.GetMembers("Dispose").OfType<IMethodSymbol>().FirstOrDefault() is { } dispose
            ? hub.FindImplementationForInterfaceMember(dispose) as IMethodSymbol
            : null;
    }

    /// <summary>
    /// The events of a receiver interface: its methods and those of the interfaces it extends,
    /// which SignalR's typed client implements all alike (#69).
    /// </summary>
    internal static IEnumerable<IMethodSymbol> ReceiverMethods(INamedTypeSymbol receiverInterface)
        => new[] { receiverInterface }.Concat(receiverInterface.AllInterfaces)
            .SelectMany(i => i.GetMembers().OfType<IMethodSymbol>())
            .Where(m => m.MethodKind == MethodKind.Ordinary);

    /// <summary>
    /// The name SignalR calls a hub method or sends an event by: the name of its
    /// <c>[HubMethodName]</c>, else the method's own name, an <c>Async</c> suffix included (#174).
    /// SignalR reads the attribute on a hub method and on a method of the receiver interface, and
    /// inherited: an override without one has the name of the nearest method it overrides that has
    /// one; an override with one of its own has that.
    /// </summary>
    internal static string InvocationName(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            foreach (var attribute in current.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() == HubMethodNameAttribute
                    && attribute.ConstructorArguments is [{ Value: string name }])
                {
                    return name;
                }
            }
        }
        return method.Name;
    }

    private const string HubMethodNameAttribute = "Microsoft.AspNetCore.SignalR.HubMethodNameAttribute";

    /// <summary>
    /// Why SignalR refuses the method, as the rest of a sentence about it, with SignalR's own
    /// words; null for a method it accepts (#253).
    /// </summary>
    private static string? WhyRefused(IMethodSymbol method)
    {
        if (method.IsGenericMethod)
            return "is generic (\"Method '…' is a generic method which is not supported on a Hub.\")";
        if (method.Parameters.FirstOrDefault(p => p.RefKind != RefKind.None) is { } byReference)
        {
            var kind = byReference.RefKind switch
            {
                RefKind.Out => "out",
                RefKind.Ref => "ref",
                RefKind.In => "in",
                _ => "ref readonly",
            };
            return $"has the {kind} parameter '{byReference.Name}' (\"Type must not be ByRef\")";
        }
        return null;
    }

    /// <summary>
    /// Why an event of the receiver interface is left out, as the rest of a sentence about it;
    /// null for one a client can subscribe to (#258).
    /// </summary>
    private static string? WhyRefusedEvent(IMethodSymbol method)
    {
        if (method.IsGenericMethod)
            return "is generic: SignalR sends it with whatever type it is called with, and a client has no type to receive it as";
        if (method.Parameters.FirstOrDefault(p => p.RefKind != RefKind.None) is { } byReference)
        {
            var (kind, word) = byReference.RefKind switch
            {
                RefKind.Out => ("out", "out"),
                RefKind.Ref => ("ref", "ref"),
                RefKind.In => ("in", "ref"),
                _ => ("ref readonly", "ref"),
            };
            return $"has the {kind} parameter '{byReference.Name}': SignalR's typed client of a Hub<T> throws at the first use of Clients "
                + $"(\"Client proxy methods must not have '{word}' parameters.\"), and then sends none of the interface's events";
        }
        return null;
    }

    private static SignWeaveDiagnostic BuildRefusedEventDiagnostic(INamedTypeSymbol hub, INamedTypeSymbol receiverInterface, IMethodSymbol method, string why)
        => new(
            DiagnosticCatalog.HubMethodNameTaken,
            $"{hub.Name}.{InvocationName(method)}",
            $"Event '{method.ContainingType.Name}.{method.Name}' of hub '{hub.Name}'"
            + (SymbolEqualityComparer.Default.Equals(method.ContainingType, receiverInterface) ? "" : $" (through {receiverInterface.Name})")
            + $" {why}. The event is not in the client. Give it concrete types and parameters passed by value.");

    private static SignWeaveDiagnostic BuildRefusedMethodDiagnostic(INamedTypeSymbol hub, IMethodSymbol method, string why)
        => new(
            DiagnosticCatalog.HubMethodNameTaken,
            $"{hub.Name}.{InvocationName(method)}",
            $"Hub method '{hub.Name}.{method.Name}'{DeclaredIn(hub, method)} {why}. SignalR refuses to start such a hub when MapHub runs, "
            + "so the method is not in the client. Give it concrete types, and pass a value as an argument and return what it gives back.");

    private static SignWeaveDiagnostic BuildDuplicateNameDiagnostic(INamedTypeSymbol hub, string name, IReadOnlyList<IMethodSymbol> methods)
    {
        var names = string.Join(", ", methods.Select(m => InvocationName(m) == m.Name ? m.Name : $"{m.Name} ([HubMethodName(\"{InvocationName(m)}\")])"));
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.HubMethodNameTaken,
            $"{hub.Name}.{InvocationName(methods[0])}",
            $"Hub '{hub.Name}' has {methods.Count} methods that SignalR calls '{name}' (the case does not count): {names}. "
            + "SignalR refuses to start such a hub (\"Duplicate definitions … Overloading is not supported.\"), so none of them "
            + "is in the client. Give each method a name of its own, with another method name or [HubMethodName].");
    }

    private const string HubSendEventAttribute = "SignWeave.HubSendEventAttribute";

    /// <summary>An event a <c>[HubSendEvent]</c> declares: its name on the wire and the types of its arguments.</summary>
    internal sealed record DeclaredEvent(string EventName, IReadOnlyList<ITypeSymbol> ArgumentTypes);

    /// <summary>
    /// The events the <c>[HubSendEvent]</c> attributes of the hub and of its base classes declare
    /// (the attribute is inherited), the hub's own first, each class's in the order of its attributes.
    /// </summary>
    internal static IReadOnlyList<DeclaredEvent> DeclaredEvents(INamedTypeSymbol hub)
    {
        var events = new List<DeclaredEvent>();
        for (var type = hub; type is not null && !IsSignalRHub(type); type = type.BaseType)
        {
            foreach (var attribute in type.GetAttributes())
            {
                if (attribute.AttributeClass?.ToDisplayString() != HubSendEventAttribute
                    || attribute.ConstructorArguments is not [{ Value: string name }, .. var types])
                {
                    continue;
                }

                // (string), (string, Type) and (string, Type, Type, params Type[]). A null or
                // typeof(void) of the second is an event without arguments, as it always was.
                var arguments = types
                    .SelectMany(t => t.Kind == TypedConstantKind.Array ? t.Values : [t])
                    .Select(t => t.Value)
                    .OfType<ITypeSymbol>()
                    .ToList();
                if (types.Length == 1 && arguments is [{ SpecialType: SpecialType.System_Void }])
                    arguments = [];
                events.Add(new DeclaredEvent(name, arguments));
            }
        }
        return events;
    }

    /// <summary>
    /// The events of the <c>[HubSendEvent]</c> attributes (#63), next to those of the receiver
    /// interface. The client's name is the event name with an upper-case first letter, and, where
    /// it has characters no identifier has, with each word after one upper-case too
    /// (<c>message-received</c> is <c>MessageReceived</c>); the client subscribes under the
    /// event name. An event of a name the hub has already is not added again, with SW3005.
    /// </summary>
    private static IEnumerable<HubMethod> ExtractDeclaredEvents(
        INamedTypeSymbol hub, IReadOnlyList<DeclaredEvent> declared, IReadOnlyList<HubMethod> interfaceEvents,
        TypeRegistry registry, FilterContext filter, FilterDecision classDecision, ICollection<SignWeaveDiagnostic>? warnings)
    {
        var wireNames = new HashSet<string>(interfaceEvents.Select(e => e.InvocationName ?? e.Name), StringComparer.OrdinalIgnoreCase);
        var clientNames = new HashSet<string>(interfaceEvents.Select(e => e.Name), StringComparer.Ordinal);
        foreach (var e in declared)
        {
            var clientName = ClientEventName(e.EventName);
            if (clientName is null)
            {
                warnings?.Add(BuildSendEventDiagnostic(hub, e.EventName,
                    $"its name '{e.EventName}' has no letter or '_' to begin a name in the client with. Name the event with letters, digits and '_'"));
                continue;
            }
            if (!wireNames.Add(e.EventName) || !clientNames.Add(clientName))
            {
                warnings?.Add(BuildSendEventDiagnostic(hub, e.EventName,
                    $"the hub has an event of that name already (from its receiver interface or another [HubSendEvent], the case not counting, or one the client names '{clientName}'). Declare each event once"));
                continue;
            }

            var parameters = e.ArgumentTypes.Select((type, i) => new HubParameter
            {
                Name = e.ArgumentTypes.Count == 1 ? "payload" : "payload" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
                Type = TypeRefBuilder.BuildJson(type, registry),
                // typeof(int?) is a type of its own; typeof() has no way to mark a reference type.
                IsNullable = NullabilityAnalyzer.IsNullable(type),
                IsRequired = true,
            }).ToList();

            yield return new HubMethod
            {
                Name = clientName,
                InvocationName = clientName == e.EventName ? null : e.EventName,
                Parameters = parameters,
                Filter = filter.ToMetadata(classDecision),
            };
        }
    }

    /// <summary>The client's name of a declared event, or null for a name that gives none.</summary>
    private static string? ClientEventName(string eventName)
    {
        var name = new System.Text.StringBuilder();
        var upper = true;
        foreach (var c in eventName)
        {
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                name.Append(upper ? char.ToUpperInvariant(c) : c);
                upper = false;
            }
            else
            {
                upper = true;
            }
        }
        return name.Length > 0 && (char.IsLetter(name[0]) || name[0] == '_') ? name.ToString() : null;
    }

    private static SignWeaveDiagnostic BuildSendEventDiagnostic(INamedTypeSymbol hub, string eventName, string why)
        => new(
            DiagnosticCatalog.HubSendEventNotApplied,
            $"{hub.Name}.{eventName}",
            $"[HubSendEvent(\"{eventName}\")] on hub '{hub.Name}' is not applied: {why}.");

    private static SignWeaveDiagnostic BuildUnreadRouteDiagnostic(INamedTypeSymbol hub, string why)
        => new(
            DiagnosticCatalog.HubRouteNotRead,
            hub.Name,
            $"The path of hub '{hub.Name}' cannot be read from its MapHub call: {why}. The generated client has no URL for the hub "
            + "and cannot connect: the .NET façade throws when it builds the connection, the TypeScript entry point rejects start(). Map the hub with a constant path (a literal, a const, a route group "
            + "with a constant prefix), or set the hub's path or URL in the client's options.");

    private static SignWeaveDiagnostic BuildMappedTwiceDiagnostic(INamedTypeSymbol hub, string used, IReadOnlyList<string> others)
        => new(
            DiagnosticCatalog.HubMappedTwice,
            hub.Name,
            $"Hub '{hub.Name}' is mapped at {string.Join(", ", new[] { used }.Concat(others).Select(p => $"'{p}'"))}. The hub is served at each; "
            + $"the generated client connects to '{used}', the first MapHub call in the source. Set the hub's path or URL in the client's options for another.");

    private static SignWeaveDiagnostic BuildUnmappedDiagnostic(INamedTypeSymbol hub, string assumed)
        => new(
            DiagnosticCatalog.HubNotMapped,
            hub.Name,
            $"No MapHub<{hub.Name}> call is found in the code that runs at startup, so the generated client assumes the hub at '{assumed}'. "
            + "Map the hub with MapHub<T>(\"…\") where SignWeave reads it, or set the hub's path or URL in the client's options.");

    private static SignWeaveDiagnostic BuildNoEventsDiagnostic(INamedTypeSymbol hub)
        => new(
            DiagnosticCatalog.HubWithoutEvents,
            hub.Name,
            $"Hub '{hub.Name}' declares no events: it is a plain Hub without [HubReceiver] and without [HubSendEvent], so its client "
            + "has no event to subscribe to. An event it sends with Clients.*.SendAsync(\"name\", …) is not read from the hub's code. "
            + "Derive the hub from Hub<TClient> with an interface of its events, name such an interface with [HubReceiver(typeof(…))], "
            + "or declare each event with [HubSendEvent(\"name\", typeof(Payload))]. A hub that sends no events can say so with "
            + "[HubReceiver] and an interface without methods.");

    private static IReadOnlyList<HubMethod> ExtractReceiverMethods(
        INamedTypeSymbol hub, INamedTypeSymbol receiverInterface, TypeRegistry registry, FilterContext filter, FilterDecision classDecision,
        ICollection<SignWeaveDiagnostic>? warnings)
    {
        var methods = new List<HubMethod>();
        foreach (var member in ReceiverMethods(receiverInterface))
        {
            // An event no client can subscribe to as declared (#258): a generic one, which SignalR
            // sends with whatever type it is called with, and one with a parameter passed by
            // reference, for which SignalR's typed client throws at the first use of Clients.
            if (WhyRefusedEvent(member) is { } why)
            {
                var refusal = BuildRefusedEventDiagnostic(hub, receiverInterface, member, why);
                warnings?.Add(refusal);
                filter.Recorder?.Refused(member, refusal);
                continue;
            }

            var built = BuildHubMethod(member, registry, filter, classDecision, forceVoidReturn: true, recordFor: hub);
            if (built is not null)
                methods.Add(built);
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private static HubMethod? BuildHubMethod(
        IMethodSymbol method, TypeRegistry registry, FilterContext filter, FilterDecision classDecision,
        bool forceVoidReturn = false, ICollection<SignWeaveDiagnostic>? warnings = null, INamedTypeSymbol? hub = null,
        Analysis.ServiceRegistrations? services = null, INamedTypeSymbol? recordFor = null)
    {
        // Apply the method-level filter: a [ClientExclude] on this hub method (or an inherited
        // class-level exclude) skips it entirely — mirroring how an excluded hub returns null.
        var methodDecision = filter.ResolveMember(method, classDecision);
        if (!methodDecision.IsIncluded)
            return null;

        // A hub method that returns a stream is left out until the clients can call one (#80):
        // called like a method that returns one value, it fails on the server (#65).
        // Receiver-interface methods (forceVoidReturn) are client-side handlers; SignalR never
        // streams those.
        if (!forceVoidReturn && ResultStreamItem(method) is not null)
        {
            warnings?.Add(BuildStreamResultDiagnostic(hub, method));
            return null;
        }

        var parameters = new List<HubParameter>();
        foreach (var param in method.Parameters)
        {
            if (ServerOnlyFilter.IsServerOnly(param))
            {
                // A CancellationToken on a server hub method that is left in the client is
                // invalid: SignalR injects one only into a method that returns a stream, and
                // counts it as a client wire argument everywhere else.
                // Stripping it (below, by skipping) yields a client that under-sends by one and is
                // therefore uncallable. This is silent otherwise, so surface a build-time diagnostic.
                // (Receiver-interface methods — forceVoidReturn — are client-side handlers, not
                // server hub methods, so the injection rule does not apply to them.)
                if (!forceVoidReturn && ServerOnlyFilter.IsCancellationToken(param))
                    warnings?.Add(BuildCancellationTokenDiagnostic(hub, method));

                continue;
            }

            // A service SignalR takes from the container without an attribute (#252), as MVC does
            // for an action (#229): no argument the caller passes. A stream the caller sends is
            // an interface or an abstract class, and no service.
            if (!forceVoidReturn && services is not null && StreamItem(param.Type, orDerivedChannel: false) is null)
            {
                if (ServerOnlyFilter.IsHubService(param, hub ?? method.ContainingType, services, out var doubt))
                    continue;
                if (doubt is not null)
                    warnings?.Add(new SignWeaveDiagnostic(DiagnosticCatalog.ServiceNotProven, $"{HubName(hub, method)}.{method.Name}", doubt));
            }

            // A stream parameter stays, as the any-type: the caller passes the SignalR client's
            // own stream object, which the clients have no type for yet (#80). Typed as a list
            // it would be sent as an argument, and SignalR counts a stream as none.
            var isStream = !forceVoidReturn && StreamItem(param.Type, orDerivedChannel: false) is not null;
            if (isStream)
                warnings?.Add(BuildStreamParameterDiagnostic(hub, method, param));

            parameters.Add(new HubParameter
            {
                Name = param.Name,
                Type = isStream ? new PrimitiveRef(PrimitiveKind.Object) : TypeRefBuilder.BuildJson(param.Type, registry),
                // What the server sends with an event may be null where its code says nothing (#354).
                IsNullable = forceVoidReturn ? NullabilityAnalyzer.MayBeNull(param.Type) : NullabilityAnalyzer.IsNullable(param),
                IsRequired = NullabilityAnalyzer.IsRequired(param),
            });
        }

        TypeRef? returnRef = null;
        var returnNullable = false;
        if (!forceVoidReturn)
        {
            var unwrapped = UnwrapTaskLike(method.ReturnType);
            if (unwrapped is not null)
            {
                returnRef = TypeRefBuilder.BuildJson(unwrapped, registry);
                returnNullable = NullabilityAnalyzer.MayBeNull(unwrapped);
            }
        }

        // A [ClientRename] names the client's method (#56), [HubMethodName] the name SignalR calls
        // it by, which is what the client invokes or subscribes to (#174).
        var clientName = methodDecision.RenamedTo ?? method.Name;
        var invocationName = InvocationName(method);
        filter.Recorder?.HubMember(recordFor ?? hub ?? method.ContainingType, method, invocationName, isEvent: method.ContainingType.TypeKind == TypeKind.Interface);

        return new HubMethod
        {
            Name = clientName,
            InvocationName = invocationName == clientName ? null : invocationName,
            Parameters = parameters,
            ReturnType = returnRef,
            IsReturnNullable = returnNullable,
            XmlDoc = XmlDocReader.GetSummary(method),
            Obsolete = ObsoleteReader.Read(method),
            Filter = filter.ToMetadata(methodDecision),
        };
    }

    /// <summary>
    /// The hub a warning about a method is for: the hub that is generated, also for a method it
    /// has from a base hub, so that two hubs of one base have warnings of their own (#69).
    /// </summary>
    private static string HubName(INamedTypeSymbol? hub, IMethodSymbol method) => (hub ?? method.ContainingType).Name;

    /// <summary>Where an inherited method is declared, for the message: <c> (declared in BaseHub)</c>.</summary>
    private static string DeclaredIn(INamedTypeSymbol? hub, IMethodSymbol method)
        => hub is not null && !SymbolEqualityComparer.Default.Equals(hub, method.ContainingType) ? $" (declared in {method.ContainingType.Name})" : "";

    private static SignWeaveDiagnostic BuildCancellationTokenDiagnostic(INamedTypeSymbol? hub, IMethodSymbol method)
    {
        var hubName = HubName(hub, method);
        return new SignWeaveDiagnostic(DiagnosticCatalog.HubCancellationToken, $"{hubName}.{method.Name}", $"Hub method '{hubName}.{method.Name}'{DeclaredIn(hub, method)} declares a CancellationToken parameter but does "
             + "not return a stream. SignalR injects a CancellationToken only into a hub method that returns a "
             + "stream; everywhere else it treats the parameter as a client wire "
             + "argument, so the generated client omits it and the server expects one more argument than the "
             + "client sends — the method is uncallable. Remove the CancellationToken parameter and use "
             + "Context.ConnectionAborted inside the method instead.");
    }

    private static SignWeaveDiagnostic BuildStreamResultDiagnostic(INamedTypeSymbol? hub, IMethodSymbol method)
    {
        var hubName = HubName(hub, method);
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.HubStreamResult,
            $"{hubName}.{method.Name}",
            $"Hub method '{hubName}.{method.Name}'{DeclaredIn(hub, method)} returns a stream. The generated clients cannot call such a method yet, "
            + $"so it is left out of the client. Call it on a SignalR connection by the name SignalR knows it by: connection.stream(\"{InvocationName(method)}\", ...) "
            + $"in TypeScript, StreamAsync<T>(\"{InvocationName(method)}\", ...) or StreamAsChannelAsync<T> in .NET.");
    }

    private static SignWeaveDiagnostic BuildStreamParameterDiagnostic(INamedTypeSymbol? hub, IMethodSymbol method, IParameterSymbol parameter)
    {
        var hubName = HubName(hub, method);
        return new SignWeaveDiagnostic(
            DiagnosticCatalog.HubStreamParameter,
            $"{hubName}.{method.Name}",
            $"Parameter '{parameter.Name}' of hub method '{hubName}.{method.Name}'{DeclaredIn(hub, method)} is a stream. The generated clients have no "
            + "type for a stream yet, so the parameter is untyped. Pass the SignalR client's stream object: a signalR.Subject "
            + "in TypeScript, an IAsyncEnumerable<T> or a ChannelReader<T> in .NET.");
    }


    /// <summary>
    /// The types of a server method's signature that the type graph starts from. A stream stands
    /// for its items: the type of the stream itself is no contract, also when it is one of the
    /// backend's own.
    /// </summary>
    internal static IEnumerable<ITypeSymbol> SignatureTypes(IMethodSymbol method)
    {
        foreach (var parameter in method.Parameters)
            yield return StreamItem(parameter.Type, orDerivedChannel: false) ?? parameter.Type;
        yield return ResultStreamItem(method) ?? method.ReturnType;
    }

    /// <summary>The type of the items when the method's result is a stream, else null.</summary>
    private static ITypeSymbol? ResultStreamItem(IMethodSymbol method)
        => UnwrapTaskLike(method.ReturnType) is { } returned ? StreamItem(returned, orDerivedChannel: true) : null;

    /// <summary>
    /// The type of a stream's items, or null for a type that is no stream. What a stream is
    /// follows SignalR's own rule (<c>HubMethodDescriptor</c>, <c>ReflectionHelper.IsStreamingType</c>):
    /// <list type="bullet">
    ///   <item>A result, taken out of a <c>Task&lt;&gt;</c>/<c>ValueTask&lt;&gt;</c>, is a stream
    ///   when its type is or implements <c>IAsyncEnumerable&lt;T&gt;</c>, or is or derives from
    ///   <c>ChannelReader&lt;T&gt;</c>. Only then does SignalR inject a
    ///   <see cref="System.Threading.CancellationToken"/>.</item>
    ///   <item>A parameter is a stream when its type is or implements
    ///   <c>IAsyncEnumerable&lt;T&gt;</c>, or is <c>ChannelReader&lt;T&gt;</c> itself. SignalR does
    ///   not count it as a wire argument.</item>
    /// </list>
    /// </summary>
    private static ITypeSymbol? StreamItem(ITypeSymbol type, bool orDerivedChannel)
    {
        const string AsyncEnumerable = "System.Collections.Generic.IAsyncEnumerable<T>";
        const string ChannelReader = "System.Threading.Channels.ChannelReader<T>";

        var enumerable = Open(type, AsyncEnumerable) ?? type.AllInterfaces.Select(i => Open(i, AsyncEnumerable)).FirstOrDefault(i => i is not null);
        if (enumerable is not null)
            return enumerable.TypeArguments[0];

        for (var current = type; current is not null; current = orDerivedChannel ? current.BaseType : null)
        {
            if (Open(current, ChannelReader) is { } channel)
                return channel.TypeArguments[0];
        }
        return null;
    }

    /// <summary>The type as a constructed generic of the given open type, or null.</summary>
    private static INamedTypeSymbol? Open(ITypeSymbol type, string openName)
        => type is INamedTypeSymbol { IsGenericType: true } named && named.OriginalDefinition.ToDisplayString() == openName ? named : null;

    private static ITypeSymbol? UnwrapTaskLike(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            var openName = named.OriginalDefinition.ToDisplayString();
            if (openName is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
                && named.TypeArguments.Length == 1)
            {
                return named.TypeArguments[0];
            }

            if (openName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
                return null;

            if (named.SpecialType == SpecialType.System_Void)
                return null;
        }

        return type;
    }
}
