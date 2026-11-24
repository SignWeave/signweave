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

    /// <summary>The template a route attribute is constructed with; null when it has none.</summary>
    public static string? Template(AttributeData attribute)
        => attribute.ConstructorArguments.Length > 0 && attribute.ConstructorArguments[0].Value is string template ? template : null;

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
