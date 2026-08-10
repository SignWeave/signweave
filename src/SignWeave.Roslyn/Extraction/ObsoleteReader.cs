using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads <c>[System.Obsolete]</c> from a Roslyn symbol and reduces it to the
/// IR <see cref="Obsolescence"/> shape (message + error flag). Mirrors the
/// <see cref="XmlDocReader"/> pattern for doc-summary propagation.
/// </summary>
internal static class ObsoleteReader
{
    private const string ObsoleteAttributeFullName = "System.ObsoleteAttribute";

    public static Obsolescence? Read(ISymbol symbol)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != ObsoleteAttributeFullName)
                continue;

            // Ctors: (), (string? message), (string? message, bool error).
            var message = attr.ConstructorArguments.Length >= 1
                && attr.ConstructorArguments[0].Value is string s
                    ? s
                    : null;
            var isError = attr.ConstructorArguments.Length >= 2
                && attr.ConstructorArguments[1].Value is true;

            return new Obsolescence { Message = message, IsError = isError };
        }

        return null;
    }
}
