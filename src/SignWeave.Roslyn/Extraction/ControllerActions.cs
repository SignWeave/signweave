using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// What a controller has through its base classes (#47), read the way MVC's application model
/// reads it: the methods that can be actions, and the route attributes that apply to a
/// controller and to an action.
/// </summary>
internal static class ControllerActions
{
    private const string NonActionAttribute = "Microsoft.AspNetCore.Mvc.NonActionAttribute";
    private const string RouteTemplateProvider = "Microsoft.AspNetCore.Mvc.Routing.IRouteTemplateProvider";

    /// <summary>
    /// The methods of the controller and of its base classes that MVC takes for actions: public,
    /// not static, not generic, and without <c>[NonAction]</c>. An overridden method is there
    /// once, as its last override. A method that hides one of a base class (<c>new</c>) leaves
    /// the hidden one an action.
    /// </summary>
    public static IReadOnlyList<IMethodSymbol> Methods(INamedTypeSymbol controller)
    {
        var methods = new List<IMethodSymbol>();
        var overridden = new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default);
        for (var type = controller; type is { SpecialType: not SpecialType.System_Object }; type = type.BaseType)
        {
            foreach (var method in type.GetMembers().OfType<IMethodSymbol>())
            {
                var isOverridden = overridden.Contains(method.OriginalDefinition);
                if (method.OverriddenMethod is { } below)
                    overridden.Add(below.OriginalDefinition);

                if (isOverridden
                    || method.MethodKind != MethodKind.Ordinary
                    || method.IsStatic
                    || method.IsAbstract
                    || method.IsGenericMethod
                    || method.DeclaredAccessibility != Accessibility.Public
                    || IsNonAction(method))
                {
                    continue;
                }

                methods.Add(method);
            }
        }
        return methods;
    }

    /// <summary>
    /// The method whose route attributes (<c>[HttpGet]</c>, <c>[Route]</c>, …) are the action's:
    /// the method itself when it has one, else the method that declared it first. MVC does not
    /// look at the overrides in between.
    /// </summary>
    public static IMethodSymbol RouteSource(IMethodSymbol action)
    {
        if (action.GetAttributes().Any(IsRouteTemplate))
            return action;

        var first = action;
        while (first.OverriddenMethod is { } below)
            first = below;
        return first;
    }

    /// <summary>
    /// The template of the controller's <c>[Route]</c>: that of the nearest class, from the
    /// controller up, that has a route attribute. It replaces those of the classes below it. Of
    /// several on that class, under each of which MVC serves the actions, it is the first.
    /// Null when no class has one.
    /// </summary>
    public static string? RoutePrefix(INamedTypeSymbol controller)
    {
        for (var type = controller; type is { SpecialType: not SpecialType.System_Object }; type = type.BaseType)
        {
            var routes = type.GetAttributes().Where(IsRouteTemplate).ToList();
            if (routes.Count > 0)
                return routes.Select(Template).FirstOrDefault(template => template is not null);
        }
        return null;
    }

    /// <summary>One route of an action: a template of its own, and the HTTP method it is for.</summary>
    /// <param name="Method">The HTTP method in upper case; null when the route answers every method.</param>
    /// <param name="Template">The action's template as written; empty when it has none and the controller's is its route.</param>
    public sealed record ActionRoute(string? Method, string Template);

    /// <summary>
    /// The routes of an action, in the order of its attributes (#227): what attribute routing
    /// makes of <c>[Route]</c> and the HTTP method attributes together.
    /// <list type="bullet">
    ///   <item>Every attribute with a template is a route. An HTTP method attribute with a
    ///   template (<c>[HttpGet("a")]</c>, <c>[AcceptVerbs("GET", Route = "a")]</c>) is a route
    ///   for its own methods.</item>
    ///   <item>A <c>[Route]</c> is a route for the methods of the HTTP method attributes
    ///   without a template (<c>[HttpGet, Route("a")]</c>), and for every method when there is
    ///   none.</item>
    ///   <item>Without any template the action has the controller's route, for the methods of
    ///   its HTTP method attributes.</item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<ActionRoute> Routes(IMethodSymbol action)
    {
        var providers = RouteSource(action).GetAttributes()
            .Where(IsRouteTemplate)
            .Select(a => (Template: Template(a), Methods: HttpMethods(a)))
            .ToList();
        // The methods of the attributes that name no template apply to the routes that name no method.
        var shared = providers.Where(p => p.Template is null).SelectMany(p => p.Methods ?? []).Distinct(StringComparer.Ordinal).ToList();
        var templated = providers.Where(p => p.Template is not null).ToList();

        IEnumerable<ActionRoute> For(string template, IReadOnlyList<string> methods)
            => methods.Count == 0 ? [new ActionRoute(null, template)] : methods.Select(method => new ActionRoute(method, template));

        var routes = templated.Count == 0
            ? For(string.Empty, shared)
            : templated.SelectMany(p => For(p.Template!, p.Methods ?? shared));
        return routes.Distinct().ToList();
    }

    /// <summary>
    /// Whether one of the action's route attributes names a template, also an empty one
    /// (<c>[HttpGet("")]</c>): then attribute routing reaches the action whatever its controller has.
    /// </summary>
    public static bool HasTemplate(IMethodSymbol action)
        => RouteSource(action).GetAttributes().Where(IsRouteTemplate).Any(a => Template(a) is not null);

    /// <summary>
    /// The template of a route attribute; null when it names none: the constructor's string of
    /// <c>[Route]</c> and <c>[HttpGet]</c> and the like, the <c>Route</c> of <c>[AcceptVerbs]</c>.
    /// </summary>
    public static string? Template(AttributeData attribute)
    {
        if (IsOrDerivesFrom(attribute.AttributeClass, AcceptVerbsAttribute))
            return attribute.NamedArguments.FirstOrDefault(n => n.Key == "Route").Value.Value as string;
        return attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is string template ? template : null;
    }

    /// <summary>
    /// The HTTP methods of an HTTP method attribute, in upper case; null for an attribute that
    /// is none, such as <c>[Route]</c>.
    /// </summary>
    private static IReadOnlyList<string>? HttpMethods(AttributeData attribute)
    {
        if (IsOrDerivesFrom(attribute.AttributeClass, AcceptVerbsAttribute))
        {
            // AcceptVerbs(string method) or AcceptVerbs(params string[] methods).
            return attribute.ConstructorArguments
                .SelectMany(argument => argument.Kind == TypedConstantKind.Array ? argument.Values.Select(v => v.Value) : [argument.Value])
                .OfType<string>()
                .Select(method => method.ToUpperInvariant())
                .ToList();
        }

        for (var type = attribute.AttributeClass; type is not null; type = type.BaseType)
        {
            if (HttpMethodAttributes.TryGetValue(type.ToDisplayString(), out var method))
                return [method];
        }
        return null;
    }

    private static bool IsOrDerivesFrom(INamedTypeSymbol? type, string name)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == name)
                return true;
        }
        return false;
    }

    private const string AcceptVerbsAttribute = "Microsoft.AspNetCore.Mvc.AcceptVerbsAttribute";

    private static readonly Dictionary<string, string> HttpMethodAttributes = new(StringComparer.Ordinal)
    {
        ["Microsoft.AspNetCore.Mvc.HttpGetAttribute"] = "GET",
        ["Microsoft.AspNetCore.Mvc.HttpPostAttribute"] = "POST",
        ["Microsoft.AspNetCore.Mvc.HttpPutAttribute"] = "PUT",
        ["Microsoft.AspNetCore.Mvc.HttpPatchAttribute"] = "PATCH",
        ["Microsoft.AspNetCore.Mvc.HttpDeleteAttribute"] = "DELETE",
        ["Microsoft.AspNetCore.Mvc.HttpHeadAttribute"] = "HEAD",
        ["Microsoft.AspNetCore.Mvc.HttpOptionsAttribute"] = "OPTIONS",
    };

    /// <summary><c>[NonAction]</c> is inherited: on the method, or on one it overrides.</summary>
    private static bool IsNonAction(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
        {
            if (current.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == NonActionAttribute))
                return true;
        }
        return false;
    }

    private static bool IsRouteTemplate(AttributeData attribute)
        => attribute.AttributeClass is { } type && type.AllInterfaces.Any(i => i.ToDisplayString() == RouteTemplateProvider);
}
