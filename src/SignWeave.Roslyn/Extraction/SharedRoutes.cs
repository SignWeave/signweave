using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The routes that more than one action of the backend answers (#337), also actions a target
/// leaves out: the server picks one by the content type of the request (<c>[Consumes]</c>), and a
/// request without a body has none. It may then reach the other action, with a 200.
/// </summary>
internal sealed class SharedRoutes
{
    private readonly ILookup<string, Entry> _actions;

    private sealed record Entry(string Shape, string? Method, INamedTypeSymbol Controller, IMethodSymbol Action);

    private SharedRoutes(IEnumerable<Entry> actions) => _actions = actions.ToLookup(a => a.Shape, StringComparer.Ordinal);

    /// <param name="controllers">Every controller of the backend, whatever a target generates.</param>
    /// <param name="suppressAsyncSuffix"><c>routeOptions.suppressAsyncSuffixInActionNames</c>.</param>
    public static SharedRoutes Of(IEnumerable<INamedTypeSymbol> controllers, bool suppressAsyncSuffix)
        => new(from controller in controllers
               let prefix = ControllerActions.RoutePrefix(controller)
               from action in ControllerActions.Methods(controller)
               where prefix is not null || ControllerActions.HasTemplate(action)
               let tokens = RouteTokens.Values(controller, action, suppressAsyncSuffix)
               from route in ControllerActions.Routes(action)
               select new Entry(RestExtractor.RouteShape(Whole(prefix, route.Template, tokens)), route.Method, controller, action));

    /// <summary>Whether another action answers the method and the whole route too.</summary>
    public bool IsShared(INamedTypeSymbol controller, IMethodSymbol action, RestMethod method, string route)
        => _actions[RestExtractor.RouteShape(route)].Any(other =>
            (other.Method is null || other.Method.Equals(method.ToString(), StringComparison.OrdinalIgnoreCase))
            && !(SymbolEqualityComparer.Default.Equals(other.Controller, controller) && SymbolEqualityComparer.Default.Equals(other.Action, action)));

    private static string Whole(string? prefix, string template, IReadOnlyDictionary<string, string> tokens)
    {
        // "/" and "~/" replace the controller's prefix.
        var own = template.StartsWith("~/", StringComparison.Ordinal) ? template[1..] : template;
        return RestExtractor.FullRoute(RouteTokens.Replace(prefix ?? string.Empty, tokens).Template, RouteTokens.Replace(own, tokens).Template);
    }
}
