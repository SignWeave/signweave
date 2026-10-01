using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Reads the enum wire format a <c>[JsonConverter]</c> sets on an enum type or a property (#117,
/// ADR 0023): <c>JsonStringEnumConverter</c> / <c>JsonStringEnumConverter&lt;T&gt;</c> mean strings
/// as written (an attribute can't pass a naming policy), <c>JsonNumberEnumConverter&lt;T&gt;</c>
/// means integers, and a subclass of the string converter passes the policy of its parameterless
/// constructor's <c>base(JsonNamingPolicy.X)</c> call when that can be read.
/// </summary>
internal static class EnumConverters
{
    private const string JsonConverterAttribute = "System.Text.Json.Serialization.JsonConverterAttribute";
    private const string SerializationNamespace = "System.Text.Json.Serialization";

    /// <summary>The format set on <paramref name="holder"/>, or null when it has no enum converter.</summary>
    /// <param name="holder">An enum type or a property.</param>
    /// <param name="readSubclassNaming">Whether a subclass's naming policy may be read (type level only).</param>
    /// <param name="unreadableConverter">The name of a subclass whose naming was not read (taken as written).</param>
    public static EnumWireFormat? Read(ISymbol holder, bool readSubclassNaming, out string? unreadableConverter)
    {
        unreadableConverter = null;
        foreach (var attribute in holder.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != JsonConverterAttribute
                || attribute.ConstructorArguments is not [{ Value: INamedTypeSymbol converter }])
            {
                continue;
            }

            if (IsFramework(converter, "JsonNumberEnumConverter") || DerivesFrom(converter, "JsonNumberEnumConverter"))
                return new IntegerEnumWireFormat();
            if (IsFramework(converter, "JsonStringEnumConverter"))
                return new StringEnumWireFormat(NamingConvention.AsWritten);
            if (DerivesFrom(converter, "JsonStringEnumConverter"))
            {
                if (readSubclassNaming && TryReadSubclassNaming(converter, out var naming))
                    return new StringEnumWireFormat(naming);
                unreadableConverter = converter.Name;
                return new StringEnumWireFormat(NamingConvention.AsWritten);
            }
        }
        return null;
    }

    private static bool IsFramework(INamedTypeSymbol type, string name)
        => type.Name == name && type.ContainingNamespace?.ToDisplayString() == SerializationNamespace;

    private static bool DerivesFrom(INamedTypeSymbol type, string name)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
        {
            if (IsFramework(current, name))
                return true;
        }
        return false;
    }

    private static bool TryReadSubclassNaming(INamedTypeSymbol converter, out NamingConvention naming)
    {
        naming = NamingConvention.AsWritten;
        var constructor = converter.InstanceConstructors.FirstOrDefault(c => c.Parameters.Length == 0);
        var syntax = constructor?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() as ConstructorDeclarationSyntax;
        return syntax?.Initializer is { ArgumentList.Arguments: [var argument, ..] }
            && JsonOptionsDetector.TryReadJsonNamingPolicy(argument.Expression, out naming);
    }
}
