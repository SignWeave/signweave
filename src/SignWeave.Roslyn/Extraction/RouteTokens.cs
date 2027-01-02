using System.Text;
using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Replaces the route tokens of an attribute route (<c>[controller]</c>, <c>[action]</c>,
/// <c>[area]</c>) the way MVC does when it reads the controllers (#57, ADR 0001), and says what
/// each token stands for.
/// </summary>
internal static class RouteTokens
{
    private const string ActionNameAttribute = "Microsoft.AspNetCore.Mvc.ActionNameAttribute";
    private const string AreaAttribute = "Microsoft.AspNetCore.Mvc.AreaAttribute";

    /// <summary>
    /// The template with every token replaced by its value. A token's name is matched without
    /// regard to case, and <c>[[</c> and <c>]]</c> are a literal bracket each, in a constraint
    /// too. A token without a value stays as written and is listed in <c>Unresolved</c>: MVC
    /// refuses to start with such a template.
    /// </summary>
    public static (string Template, IReadOnlyList<string> Unresolved) Replace(string template, IReadOnlyDictionary<string, string> values)
    {
        var result = new StringBuilder(template.Length);
        var unresolved = new List<string>();
        var i = 0;
        while (i < template.Length)
        {
            var c = template[i];
            var doubled = i + 1 < template.Length && template[i + 1] == c;
            if (c is '[' or ']' && doubled)
            {
                result.Append(c);
                i += 2;
                continue;
            }

            var end = c == '[' ? template.IndexOf(']', i + 1) : -1;
            if (end < 0)
            {
                result.Append(c);
                i++;
                continue;
            }

            var name = template[(i + 1)..end];
            if (values.TryGetValue(name, out var value))
            {
                result.Append(value);
            }
            else
            {
                result.Append('[').Append(name).Append(']');
                unresolved.Add(name);
            }
            i = end + 1;
        }
        return (result.ToString(), unresolved);
    }

    /// <summary>
    /// The values of the tokens for an action: <c>controller</c>, <c>action</c>, and <c>area</c>
    /// when the action or its controller has one. The keys are compared without regard to case.
    /// </summary>
    /// <param name="controller">The controller class.</param>
    /// <param name="action">The action, or null for what the controller alone says.</param>
    /// <param name="suppressAsyncSuffix"><c>MvcOptions.SuppressAsyncSuffixInActionNames</c>, which is true unless the backend turns it off.</param>
    public static Dictionary<string, string> Values(INamedTypeSymbol controller, IMethodSymbol? action, bool suppressAsyncSuffix)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["controller"] = ControllerName(controller),
        };
        if (action is not null)
            values["action"] = ActionName(action, suppressAsyncSuffix);

        // A route value on the action wins over the controller's, and the nearest class over its bases.
        var holders = (action is null ? [] : Overridden(action).Cast<ISymbol>()).Concat(ClassChain(controller));
        if (holders.Select(Area).FirstOrDefault(area => area is not null) is { } areaName)
            values["area"] = areaName;
        return values;
    }

    /// <summary>The class name without a trailing "Controller", whatever its case.</summary>
    public static string ControllerName(INamedTypeSymbol controller)
        => controller.Name.EndsWith("Controller", StringComparison.OrdinalIgnoreCase) ? controller.Name[..^"Controller".Length] : controller.Name;

    /// <summary>
    /// The action's name: what <c>[ActionName]</c> says, else the method's name, without a
    /// trailing "Async" unless the backend keeps it. A name from the attribute is taken as it is.
    /// </summary>
    public static string ActionName(IMethodSymbol action, bool suppressAsyncSuffix)
    {
        foreach (var method in Overridden(action))
        {
            var explicitName = method.GetAttributes()
                .Where(a => a.AttributeClass?.ToDisplayString() == ActionNameAttribute)
                .Select(a => a.ConstructorArguments.Length > 0 ? a.ConstructorArguments[0].Value as string : null)
                .FirstOrDefault(name => name is not null);
            if (explicitName is not null)
                return explicitName;
        }

        const string Suffix = "Async";
        return suppressAsyncSuffix && action.Name.EndsWith(Suffix, StringComparison.Ordinal) ? action.Name[..^Suffix.Length] : action.Name;
    }

    /// <summary>
    /// An action of the controller whose path depends on whether the backend leaves a trailing
    /// <c>Async</c> out of action names (#380): it is named so, and <c>[action]</c> is in its route.
    /// Null when there is none.
    /// </summary>
    public static IMethodSymbol? ActionWithAsyncSuffix(INamedTypeSymbol controller)
    {
        var inPrefix = HasActionToken(ControllerActions.RoutePrefix(controller) ?? string.Empty);
        return ControllerActions.Methods(controller).FirstOrDefault(action =>
            ActionName(action, suppressAsyncSuffix: true) != ActionName(action, suppressAsyncSuffix: false)
            && ControllerActions.Routes(action).Any(route => HasActionToken(route.Template) || (inPrefix && !route.Template.StartsWith('/') && !route.Template.StartsWith("~/", StringComparison.Ordinal))));

        static bool HasActionToken(string template) => Replace(template, new Dictionary<string, string>()).Unresolved.Contains("action", StringComparer.OrdinalIgnoreCase);
    }

    private static string? Area(ISymbol symbol)
        => symbol.GetAttributes()
            .Where(a => a.AttributeClass?.ToDisplayString() == AreaAttribute)
            .Select(a => a.ConstructorArguments.Length > 0 ? a.ConstructorArguments[0].Value as string : null)
            .FirstOrDefault(area => area is not null);

    /// <summary>The method and those it overrides: an attribute of theirs is inherited.</summary>
    private static IEnumerable<IMethodSymbol> Overridden(IMethodSymbol method)
    {
        for (var current = method; current is not null; current = current.OverriddenMethod)
            yield return current;
    }

    private static IEnumerable<INamedTypeSymbol> ClassChain(INamedTypeSymbol controller)
    {
        for (var current = controller; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            yield return current;
    }
}
