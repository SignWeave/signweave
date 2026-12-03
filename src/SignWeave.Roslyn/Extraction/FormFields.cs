using Microsoft.CodeAnalysis;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

internal enum FormFieldKind
{
    File,
    Files,
    Value,
}

/// <summary>One form value as the server binds it.</summary>
/// <param name="Name">The form key.</param>
/// <param name="Kind">A value, a file or several files.</param>
/// <param name="Type">The type of the parameter or the property.</param>
/// <param name="IsRequired">Whether the form needs the key.</param>
/// <param name="IsNullable">Whether the value may be null.</param>
/// <param name="Property">The property of the form's DTO the field comes from; null for a parameter of the action.</param>
/// <param name="DefaultsIn">
/// The DTO, where the field is optional only because form binding leaves a missing value at its
/// default (#262), and would be required by the serializer's rules: such a field is required
/// after all where the DTO is a JSON body as well, which keeps one statement per type.
/// </param>
internal sealed record FormField(
    string Name, FormFieldKind Kind, ITypeSymbol Type, bool IsRequired, bool IsNullable, IPropertySymbol? Property = null, INamedTypeSymbol? DefaultsIn = null)
{
    /// <summary>Whether the server refuses a form without the key of this collection (#275).</summary>
    public bool IsRefusedWithoutKey { get; init; }
}

/// <summary>
/// The form an action binds: its fields, whether it takes the whole form (<c>IFormCollection</c>),
/// the parameters that are bound from the form, and the members left out because a flat form can't
/// carry them.
/// </summary>
internal sealed record FormShape(
    IReadOnlyList<FormField> Fields,
    bool IsRaw,
    IReadOnlySet<IParameterSymbol> Parameters,
    IReadOnlyList<string> Omitted);

/// <summary>
/// Reads the multipart form an action binds (#132, ADR 0026): <c>IFormFile</c>, a collection of it or
/// <c>IFormFileCollection</c>, <c>IFormCollection</c>, <c>[FromForm]</c> values, and a DTO with
/// <c>IFormFile</c> members or under <c>[FromForm]</c>, whose members become fields. Field names are
/// what MVC binds: an explicit <c>Name</c>, else the parameter name, else the camel-cased property
/// name (form keys bind case-insensitively, and a DTO binds without a prefix).
/// </summary>
internal static class FormFields
{
    private const string HttpNamespace = "Microsoft.AspNetCore.Http";
    private const string FromFormAttribute = "Microsoft.AspNetCore.Mvc.FromFormAttribute";

    private static readonly HashSet<string> NameAttributes =
    [
        FromFormAttribute,
        "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
        "Microsoft.AspNetCore.Mvc.BindPropertyAttribute",
    ];

    private static readonly HashSet<string> ScalarStructs =
    [
        "System.Guid", "System.DateTimeOffset", "System.TimeSpan", "System.DateOnly", "System.TimeOnly", "System.Uri",
    ];

    /// <summary>The form <paramref name="action"/> binds, or null when it binds none.</summary>
    public static FormShape? Read(IMethodSymbol action)
    {
        var fields = new List<FormField>();
        var parameters = new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default);
        var omitted = new List<string>();
        var raw = false;

        foreach (var parameter in action.Parameters)
        {
            if (IsHttpType(parameter.Type, "IFormCollection"))
            {
                raw = true;
                parameters.Add(parameter);
                continue;
            }

            if (FileKind(parameter.Type) is { } fileKind)
            {
                parameters.Add(parameter);
                var nullable = NullabilityAnalyzer.IsNullable(parameter) && !NullabilityAnalyzer.IsExplicitlyRequired(parameter);
                fields.Add(new FormField(
                    NameOf(parameter, parameter.Name), fileKind, parameter.Type,
                    fileKind == FormFieldKind.File && !nullable && IsRequired(parameter), nullable));
                continue;
            }

            var fromForm = InheritedAttributes.Of(parameter).Any(a => a.AttributeClass?.ToDisplayString() == FromFormAttribute);
            if (!fromForm && !HasFormFileMembers(parameter.Type))
                continue;

            parameters.Add(parameter);
            if (IsComplex(parameter.Type))
            {
                Flatten((INamedTypeSymbol)parameter.Type, fields, omitted);
            }
            else
            {
                // Explicitly required: a null is no part of a form, so the field has none (#242).
                // Nor has a dictionary: model binding makes it empty, never null, and without its
                // key fills it with the other fields, so the client sends an empty one (#290).
                var explicitly = NullabilityAnalyzer.IsExplicitlyRequired(parameter);
                var nullable = NullabilityAnalyzer.IsNullable(parameter) && !explicitly && !IsDictionary(parameter.Type);
                fields.Add(new FormField(
                    NameOf(parameter, parameter.Name), FormFieldKind.Value, parameter.Type,
                    !nullable && IsRequired(parameter) && (explicitly || !IsCollection(parameter.Type)), nullable)
                {
                    // [BindRequired] on a dictionary parameter refuses even map=, the empty one
                    // (DictionaryBindingTests): the client refuses an empty one before the request.
                    IsRefusedWithoutKey = IsDictionary(parameter.Type) && NullabilityAnalyzer.HasBindRequired(parameter),
                });
            }
        }

        return parameters.Count == 0 ? null : new FormShape(fields, raw, parameters, omitted);
    }

    /// <summary>No C# default, or <c>[BindRequired]</c> or <c>[Required]</c>, which ask for a value whatever the default (#242).</summary>
    private static bool IsRequired(IParameterSymbol parameter)
        => NullabilityAnalyzer.IsRequired(parameter) || NullabilityAnalyzer.IsExplicitlyRequired(parameter);

    /// <summary>
    /// Whether model binding leaves the member at its default when a query or a form has no key
    /// for it, and nothing refuses that (#262, <c>MissingMemberBindingTests</c>): a value type
    /// that is not nullable, without <c>[BindRequired]</c>. <c>[Required]</c> and
    /// <c>[JsonRequired]</c> do not refuse it, since the member has a value then; the
    /// <c>required</c> modifier does not either, and still keeps the member required (ADR 0033,
    /// addendum).
    /// </summary>
    internal static bool LeftAtDefault(IPropertySymbol property, BindingBehavior behavior)
        => behavior != BindingBehavior.Required
           && !property.IsRequired
           && property.Type is { IsValueType: true } type
           && type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T;

    private static void Flatten(INamedTypeSymbol dto, List<FormField> fields, List<string> omitted)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = dto; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
            chain.Insert(0, current);

        foreach (var property in chain.SelectMany(t => t.GetMembers().OfType<IPropertySymbol>()))
        {
            if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null)
                continue;

            // Model binding sets a value, a file and an array through the setter, and never
            // without one; a collection it fills in place (ADR 0033, QueryObjectBindingTests).
            if (property.SetMethod is not { DeclaredAccessibility: Accessibility.Public }
                && (!IsCollection(property.Type) || property.Type is IArrayTypeSymbol))
            {
                continue;
            }

            // [BindNever], on the member or on the DTO: no field of the form (#242).
            var behavior = BindingBehaviors.Of(property, dto);
            if (behavior == BindingBehavior.Never)
                continue;

            var name = NameOf(property, char.ToLowerInvariant(property.Name[0]) + property.Name[1..]);
            // Explicitly required ([BindRequired], [Required]): the form has to carry the key
            // whatever the initializer, and a null is no part of a form.
            var explicitly = behavior == BindingBehavior.Required || NullabilityAnalyzer.HasRequiredAttribute(property);
            var nullable = NullabilityAnalyzer.IsNullable(property) && !explicitly;
            var required = (explicitly || NullabilityAnalyzer.IsRequired(property, dto)) && !nullable;
            if (FileKind(property.Type) is { } fileKind)
                fields.Add(new FormField(name, fileKind, property.Type, (fileKind == FormFieldKind.File || explicitly) && required, nullable, property));
            else if (IsDictionary(property.Type))
            {
                // Numbered pairs, and a key of its own for an empty one (#290): what its keys and
                // values can be, the extractor decides. The server refuses a form without the key
                // where a collection's is refused (#275), so the field is required there. It
                // accepts the empty form (Tags=), so the client refuses no empty one.
                var positional = NullabilityAnalyzer.FindPositionalRecordParameter(property, property.ContainingType);
                var refused = NullabilityAnalyzer.IsRefusedWithoutKey(property, dto, positional, behavior == BindingBehavior.Required);
                fields.Add(new FormField(name, FormFieldKind.Value, property.Type, required && (explicitly || refused), nullable, property));
            }
            else if (IsComplex(property.Type) || (IsCollection(property.Type) && IsComplex(ElementOf(property.Type)!)))
                omitted.Add(property.Name);
            else if (required && !nullable && LeftAtDefault(property, behavior))
                // A value form binding leaves at its default when the key is missing (#262).
                fields.Add(new FormField(name, FormFieldKind.Value, property.Type, false, nullable, property, dto));
            else if (IsCollection(property.Type))
            {
                // A collection is required where the server refuses a form without its key, or
                // where something asks for it explicitly (#275). Only where the server refuses the
                // missing key does the client refuse an empty one, which a form cannot carry.
                var positional = NullabilityAnalyzer.FindPositionalRecordParameter(property, property.ContainingType);
                var refused = NullabilityAnalyzer.IsRefusedWithoutKey(property, dto, positional, behavior == BindingBehavior.Required);
                fields.Add(new FormField(name, FormFieldKind.Value, property.Type, required && (explicitly || refused), nullable, property)
                {
                    IsRefusedWithoutKey = refused,
                });
            }
            else
                fields.Add(new FormField(name, FormFieldKind.Value, property.Type, required, nullable, property));
        }
    }

    /// <summary>The explicit form key from <c>[FromForm(Name = …)]</c> and the like, else <paramref name="fallback"/>.</summary>
    private static string NameOf(ISymbol symbol, string fallback)
        => InheritedAttributes.Of(symbol)
            .Where(a => a.AttributeClass is { } c && NameAttributes.Contains(c.ToDisplayString()))
            .Select(a => a.NamedArguments.FirstOrDefault(n => n.Key == "Name").Value.Value as string)
            .FirstOrDefault(n => !string.IsNullOrEmpty(n))
            ?? fallback;

    private static FormFieldKind? FileKind(ITypeSymbol type)
    {
        if (IsHttpType(type, "IFormFile"))
            return FormFieldKind.File;
        if (IsHttpType(type, "IFormFileCollection") || (ElementOf(type) is { } element && IsHttpType(element, "IFormFile")))
            return FormFieldKind.Files;
        return null;
    }

    private static bool IsHttpType(ITypeSymbol type, string name)
        => type.ContainingNamespace?.ToDisplayString() == HttpNamespace && type.Name == name;

    private static bool HasFormFileMembers(ITypeSymbol type)
        => IsComplex(type)
           && ((INamedTypeSymbol)type).GetMembers().OfType<IPropertySymbol>().Any(p => !p.IsStatic && FileKind(p.Type) is not null)
           || (type.BaseType is { } baseType && IsComplex(baseType) && HasFormFileMembers(baseType));

    private static bool IsCollection(ITypeSymbol type) => ElementOf(type) is not null;

    /// <summary>Whether the type is a dictionary: it is or implements <c>IDictionary&lt;K, V&gt;</c> or <c>IReadOnlyDictionary&lt;K, V&gt;</c>.</summary>
    private static bool IsDictionary(ITypeSymbol type)
        => type is INamedTypeSymbol named && named.AllInterfaces.Prepend(named).Any(i => i.OriginalDefinition.ToDisplayString()
            is "System.Collections.Generic.IDictionary<TKey, TValue>" or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");

    private static ITypeSymbol? ElementOf(ITypeSymbol type) => type switch
    {
        // A byte[] is one value, which form binding reads from one Base64 text (#171).
        _ when TypeRefBuilder.IsBytes(type) => null,
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol { SpecialType: SpecialType.System_String } => null,
        INamedTypeSymbol named => named.AllInterfaces.Prepend(named)
            .FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0],
        _ => null,
    };

    /// <summary>A type whose value is not one form value: a class, record or struct with members.</summary>
    private static bool IsComplex(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, SpecialType: SpecialType.None } named
            && !ScalarStructs.Contains(named.ToDisplayString())
            && !IsCollection(named)
            && FileKind(named) is null
            // A type model binding reads from one text (TryParse, IParsable<T>, a type converter:
            // IPAddress, Version, CultureInfo, Uri) is one form value, as in a query (#302).
            && ComplexTypes.IsComplex(named.WithNullableAnnotation(NullableAnnotation.None));
    }
}
