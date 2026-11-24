using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The two memory types of bytes where model binding reads them (#171). System.Text.Json writes
/// a <c>ReadOnlyMemory&lt;byte&gt;</c> and a <c>Memory&lt;byte&gt;</c> as the Base64 string a
/// <c>byte[]</c> is, so in a JSON body they are bytes. Model binding has a binder for
/// <c>byte[]</c> only: it takes a memory type for an object to bind member by member, cannot
/// create it, and the action fails whatever is sent.
/// </summary>
internal static class MemoryParameters
{
    private static readonly (string Attribute, string Source)[] Sources =
    [
        ("Microsoft.AspNetCore.Mvc.FromQueryAttribute", "the query"),
        ("Microsoft.AspNetCore.Mvc.FromRouteAttribute", "the route"),
        ("Microsoft.AspNetCore.Mvc.FromFormAttribute", "a form"),
    ];

    /// <summary>Whether the type, or what a <c>Nullable&lt;T&gt;</c> wraps, is a memory type of bytes.</summary>
    public static bool IsMemoryOfBytes(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        return type is not IArrayTypeSymbol && TypeRefBuilder.IsBytes(type);
    }

    /// <summary>
    /// The message for each parameter of <paramref name="action"/> that is a memory type of bytes
    /// and is bound from the route, the query or a form.
    /// </summary>
    public static IEnumerable<string> Unbound(IMethodSymbol action)
    {
        foreach (var parameter in action.Parameters.Where(p => IsMemoryOfBytes(p.Type)))
        {
            var attributes = parameter.GetAttributes().Select(a => a.AttributeClass?.ToDisplayString()).ToList();
            if (Sources.FirstOrDefault(s => attributes.Contains(s.Attribute)) is { Source: { } source })
            {
                yield return $"The parameter '{parameter.Name}' is a {parameter.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)} read from {source}. "
                    + "Model binding has no binder for that type and cannot create it, so the action fails whatever a client sends. "
                    + "Declare the parameter as byte[], which model binding reads from one Base64 value.";
            }
        }
    }
}
