using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Finds actions that bind form data: an <c>IFormFile</c>, <c>IFormFileCollection</c> or
/// <c>IFormCollection</c> parameter, a collection of <c>IFormFile</c>, a <c>[FromForm]</c>
/// parameter, or a DTO with <c>IFormFile</c> members. The generated clients send JSON only, so such
/// an action is left out (#61, ADR 0021) instead of becoming a method that silently sends no file.
/// </summary>
internal static class FormBinding
{
    private const string HttpNamespace = "Microsoft.AspNetCore.Http";
    private const string FromFormAttribute = "Microsoft.AspNetCore.Mvc.FromFormAttribute";

    private static readonly HashSet<string> FormTypes = ["IFormFile", "IFormFileCollection", "IFormCollection"];

    /// <summary>The form-bound parameters as <c>'name': reason</c>; empty when the action binds no form data.</summary>
    public static IReadOnlyList<string> Find(IMethodSymbol action)
    {
        var reasons = new List<string>();
        foreach (var parameter in action.Parameters)
        {
            if (parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == FromFormAttribute))
                reasons.Add($"'{parameter.Name}': [FromForm]");
            else if (IsFormType(parameter.Type) || IsCollectionOfFormFile(parameter.Type))
                reasons.Add($"'{parameter.Name}': {parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}");
            else if (HasFormFileMembers(parameter.Type))
                reasons.Add($"'{parameter.Name}': {parameter.Type.Name} with IFormFile members");
        }
        return reasons;
    }

    private static bool IsFormType(ITypeSymbol type)
        => type.ContainingNamespace?.ToDisplayString() == HttpNamespace && FormTypes.Contains(type.Name);

    private static bool IsFormFile(ITypeSymbol type)
        => type.ContainingNamespace?.ToDisplayString() == HttpNamespace && type.Name == "IFormFile";

    private static bool IsCollectionOfFormFile(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => IsFormFile(array.ElementType),
        INamedTypeSymbol { IsGenericType: true } named => named.TypeArguments.Any(IsFormFile),
        _ => false,
    };

    private static bool HasFormFileMembers(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, SpecialType: SpecialType.None } named)
            return false;

        for (var current = named; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            if (current.GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && (IsFormType(p.Type) || IsCollectionOfFormFile(p.Type))))
                return true;
        }
        return false;
    }
}
