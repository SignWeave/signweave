using SignWeave.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps a <see cref="HubDiscovery"/> to a <see cref="HubContract"/>: hub class
/// → ServerMethods (public methods declared on the hub itself), and optional
/// receiver interface → ReceiverMethods (every interface method).
/// </summary>
internal static class HubExtractor
{
    public static HubContract? Extract(
        HubDiscovery discovery, TypeRegistry registry, FilterContext filter, ICollection<SignWeaveDiagnostic>? warnings = null)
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

        var serverMethods = ExtractServerMethods(discovery.HubClass, registry, filter, decision, warnings);
        var receiverMethods = discovery.ReceiverInterface is null
            ? Array.Empty<HubMethod>()
            : ExtractReceiverMethods(discovery.ReceiverInterface, registry, filter, decision);

        TypeRef? receiverInterfaceRef = discovery.ReceiverInterface is null
            ? null
            : TypeRefBuilder.Build(discovery.ReceiverInterface, registry);

        return new HubContract
        {
            Name = name,
            RoutePath = discovery.MapPath,
            ServerMethods = serverMethods,
            ReceiverMethods = receiverMethods,
            ReceiverInterface = receiverInterfaceRef,
            Filter = filter.ToMetadata(decision),
        };
    }

    private static IReadOnlyList<HubMethod> ExtractServerMethods(
        INamedTypeSymbol hub, TypeRegistry registry, FilterContext filter, FilterDecision classDecision,
        ICollection<SignWeaveDiagnostic>? warnings)
    {
        var methods = new List<HubMethod>();
        foreach (var member in hub.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
                continue;
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            // Only methods declared on this hub class — not inherited from Hub<T>.
            if (!SymbolEqualityComparer.Default.Equals(member.ContainingType, hub))
                continue;
            // Skip overrides of Hub/Hub<T> lifecycle methods (OnConnectedAsync, OnDisconnectedAsync).
            // Chain-walk rather than name-match so the filter is general and doesn't exclude a
            // user method that happens to share a lifecycle name but is NOT an override.
            if (member.IsOverride && IsHubLifecycleOverride(member))
                continue;

            var built = BuildHubMethod(member, registry, filter, classDecision, warnings: warnings);
            if (built is not null)
                methods.Add(built);
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="method"/> overrides (directly or
    /// transitively) a method declared on <c>Microsoft.AspNetCore.SignalR.Hub</c> or
    /// <c>Microsoft.AspNetCore.SignalR.Hub&lt;T&gt;</c>.
    /// Chain-walks <see cref="IMethodSymbol.OverriddenMethod"/> rather than matching on name
    /// so that a user-defined method named <c>OnConnectedAsync</c> that is NOT an override is
    /// not filtered.
    /// </summary>
    private static bool IsHubLifecycleOverride(IMethodSymbol method)
    {
        var current = method.OverriddenMethod;
        while (current is not null)
        {
            var containingDisplay = current.ContainingType.OriginalDefinition.ToDisplayString();
            // The non-generic "Hub" arm catches every real case: OnConnected/DisconnectedAsync are
            // declared on Hub, so a Hub<T> subclass's override still chains to "...SignalR.Hub". The
            // "Hub<T>" arm is defensive/forward-looking should a future SignalR declare a virtual
            // method on Hub<T> itself.
            if (containingDisplay is "Microsoft.AspNetCore.SignalR.Hub"
                                  or "Microsoft.AspNetCore.SignalR.Hub<T>")
            {
                return true;
            }
            current = current.OverriddenMethod;
        }
        return false;
    }

    private static IReadOnlyList<HubMethod> ExtractReceiverMethods(
        INamedTypeSymbol receiverInterface, TypeRegistry registry, FilterContext filter, FilterDecision classDecision)
    {
        var methods = new List<HubMethod>();
        foreach (var member in receiverInterface.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
                continue;

            var built = BuildHubMethod(member, registry, filter, classDecision, forceVoidReturn: true);
            if (built is not null)
                methods.Add(built);
        }

        return methods.OrderBy(m => m.Name, StringComparer.Ordinal).ToList();
    }

    private static HubMethod? BuildHubMethod(
        IMethodSymbol method, TypeRegistry registry, FilterContext filter, FilterDecision classDecision,
        bool forceVoidReturn = false, ICollection<SignWeaveDiagnostic>? warnings = null)
    {
        // Apply the method-level filter: a [ClientExclude] on this hub method (or an inherited
        // class-level exclude) skips it entirely — mirroring how an excluded hub returns null.
        var methodDecision = filter.ResolveMember(method, classDecision);
        if (!methodDecision.IsIncluded)
            return null;

        // SignalR injects a CancellationToken into a hub method ONLY when the method streams
        // (IAsyncEnumerable<T> / ChannelReader<T>). Detection is purely return-type based.
        // Receiver-interface methods (forceVoidReturn) are client-side handlers, not server hub
        // methods, so they are never a server-streaming invocation regardless of return shape.
        var isStreaming = !forceVoidReturn && IsStreamingHubMethod(method);

        var parameters = new List<HubParameter>();
        foreach (var param in method.Parameters)
        {
            if (ServerOnlyFilter.IsServerOnly(param))
            {
                // A CancellationToken on a non-streaming server hub method is invalid: SignalR
                // does NOT inject one there — it counts the parameter as a client wire argument.
                // Stripping it (below, by skipping) yields a client that under-sends by one and is
                // therefore uncallable. This is silent otherwise, so surface a build-time diagnostic.
                // (Receiver-interface methods — forceVoidReturn — are client-side handlers, not
                // server hub methods, so the injection rule does not apply to them.)
                if (!forceVoidReturn && !isStreaming && ServerOnlyFilter.IsCancellationToken(param))
                    warnings?.Add(BuildCancellationTokenDiagnostic(method));

                continue;
            }

            parameters.Add(new HubParameter
            {
                Name = param.Name,
                Type = TypeRefBuilder.Build(param.Type, registry),
                IsNullable = NullabilityAnalyzer.IsNullable(param),
                IsRequired = NullabilityAnalyzer.IsRequired(param),
            });
        }

        TypeRef? returnRef = null;
        if (!forceVoidReturn)
        {
            var unwrapped = UnwrapTaskLike(method.ReturnType);
            if (unwrapped is not null)
                returnRef = TypeRefBuilder.Build(unwrapped, registry);
        }

        return new HubMethod
        {
            Name = method.Name,
            Parameters = parameters,
            ReturnType = returnRef,
            IsStreaming = isStreaming,
            XmlDoc = XmlDocReader.GetSummary(method),
            Obsolete = ObsoleteReader.Read(method),
            Filter = filter.ToMetadata(methodDecision),
        };
    }

    private static SignWeaveDiagnostic BuildCancellationTokenDiagnostic(IMethodSymbol method)
    {
        var hubName = method.ContainingType.Name;
        return new SignWeaveDiagnostic(DiagnosticCatalog.HubCancellationToken, $"{hubName}.{method.Name}", $"Hub method '{hubName}.{method.Name}' declares a CancellationToken parameter but is a "
             + "request/response (non-streaming) method. SignalR only injects a CancellationToken for "
             + "streaming hub methods; for a non-streaming method it treats the parameter as a client wire "
             + "argument, so the generated client omits it and the server expects one more argument than the "
             + "client sends — the method is uncallable. Remove the CancellationToken parameter and use "
             + "Context.ConnectionAborted inside the method instead.");
    }

    /// <summary>
    /// A hub method streams when it returns <c>IAsyncEnumerable&lt;T&gt;</c> or
    /// <c>ChannelReader&lt;T&gt;</c>, optionally wrapped in <c>Task&lt;&gt;</c>/<c>ValueTask&lt;&gt;</c>
    /// (SignalR accepts e.g. <c>Task&lt;ChannelReader&lt;T&gt;&gt;</c>). Only for these does SignalR
    /// inject a <see cref="System.Threading.CancellationToken"/>.
    /// </summary>
    private static bool IsStreamingHubMethod(IMethodSymbol method)
    {
        var type = method.ReturnType;
        if (type is INamedTypeSymbol named)
        {
            var open = named.OriginalDefinition.ToDisplayString();
            if (open is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
                && named.TypeArguments.Length == 1)
            {
                type = named.TypeArguments[0];
            }
        }

        var openName = (type as INamedTypeSymbol)?.OriginalDefinition.ToDisplayString();
        return openName is "System.Collections.Generic.IAsyncEnumerable<T>"
                        or "System.Threading.Channels.ChannelReader<T>";
    }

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
