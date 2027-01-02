using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>What model binding is told about a member of an object it binds.</summary>
internal enum BindingBehavior
{
    /// <summary>Nothing: the member is bound when the request has its key.</summary>
    Optional,

    /// <summary><c>[BindRequired]</c>: a request without the key is refused.</summary>
    Required,

    /// <summary><c>[BindNever]</c>: the member is not bound, whatever the request has.</summary>
    Never,
}

/// <summary>
/// Reads <c>[BindRequired]</c>, <c>[BindNever]</c> and <c>[BindingBehavior]</c> as model binding
/// applies them to a member of a query object or a form (#242). What the framework does was
/// established against a hosted backend (<c>RequiredValueBindingTests</c>):
/// <list type="bullet">
///   <item>An attribute on the member itself decides. For a record that is created through its
///   constructor the member is the constructor's parameter, not the property.</item>
///   <item>Without one, the attribute on the class of the object that is bound counts, or on
///   the nearest base class that has one: for every property of the object, the inherited ones
///   included. It does not count for a constructor's parameter.</item>
/// </list>
/// The input formatter reads none of these: in a JSON body they mean nothing.
/// </summary>
internal static class BindingBehaviors
{
    private const string BindingBehaviorAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindingBehaviorAttribute";
    private const string BindRequiredAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindRequiredAttribute";
    private const string BindNeverAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute";

    /// <param name="member">The property, or the constructor's parameter the binder asks in its place.</param>
    /// <param name="container">The type of the object that is bound, which may be derived from the one that declares the member.</param>
    public static BindingBehavior Of(ISymbol member, INamedTypeSymbol container)
    {
        if (Own(member) is { } own)
            return own;
        if (member is IParameterSymbol)
            return BindingBehavior.Optional;

        for (var current = container; current is not null; current = current.BaseType)
        {
            if (Own(current) is { } onClass)
                return onClass;
        }
        return BindingBehavior.Optional;
    }

    private static BindingBehavior? Own(ISymbol symbol)
    {
        // A class is walked with its bases by the caller; a property has those of what it overrides.
        foreach (var attribute in InheritedAttributes.Of(symbol))
        {
            if (!Derives(attribute.AttributeClass, BindingBehaviorAttribute))
                continue;
            if (Derives(attribute.AttributeClass, BindRequiredAttribute))
                return BindingBehavior.Required;
            if (Derives(attribute.AttributeClass, BindNeverAttribute))
                return BindingBehavior.Never;

            // [BindingBehavior(BindingBehavior.Never)]: Optional is 0, Never 1, Required 2.
            return attribute.ConstructorArguments is [{ Value: int value }]
                ? value switch
                {
                    1 => BindingBehavior.Never,
                    2 => BindingBehavior.Required,
                    _ => BindingBehavior.Optional,
                }
                : BindingBehavior.Optional;
        }
        return null;
    }

    private static bool Derives(INamedTypeSymbol? type, string baseName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == baseName)
                return true;
        }
        return false;
    }
}
