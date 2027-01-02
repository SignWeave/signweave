using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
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

    /// <summary>
    /// The members of an object the form carries member by member (#294), with keys behind the
    /// field's name (<c>in.X</c>); null for any other field. Empty where the form is read without
    /// the types of the model, only to find the types its fields name.
    /// </summary>
    public IReadOnlyList<RestQueryMember>? Members { get; init; }

    /// <summary>
    /// The form key where it is not <see cref="Name"/>: behind the prefix of the DTO's parameter
    /// (<c>filter.year</c>), which model binding then reads every member under. Null otherwise.
    /// </summary>
    public string? Key { get; init; }
}

/// <summary>
/// The form an action binds: its fields, whether it takes the whole form (<c>IFormCollection</c>),
/// the parameters that are bound from the form, and the members left out because a flat form can't
/// carry them, with the reason.
/// </summary>
internal sealed record FormShape(
    IReadOnlyList<FormField> Fields,
    bool IsRaw,
    IReadOnlySet<IParameterSymbol> Parameters,
    IReadOnlyList<OmittedQueryMember> Omitted)
{
    /// <summary>
    /// The DTOs sent without a prefix only because their one key is the parameter's name
    /// (<c>v</c> for <c>[FromForm] T v</c>), with that key. MVC's own binding reads it as
    /// <c>v.v</c> there, so only a binder registered through a provider gets the value.
    /// </summary>
    public IReadOnlyList<(IParameterSymbol Parameter, string Key)> KeyIsItsName { get; init; } = [];
}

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

    private const string NotFlat = "is an object or a collection of objects, which a flat form can't carry";
    private const string SendSeparately = "Send its values as separate form fields, or post JSON.";

    /// <summary>The form <paramref name="action"/> binds, or null when it binds none.</summary>
    /// <param name="action">The action.</param>
    /// <param name="registry">
    /// The types of the model, to read the members of an object in the form (#294). Null where
    /// only the types the fields name are wanted: such a field then has no members yet.
    /// </param>
    public static FormShape? Read(IMethodSymbol action, TypeRegistry? registry = null)
    {
        var fields = new List<FormField>();
        var parameters = new HashSet<IParameterSymbol>(SymbolEqualityComparer.Default);
        var omitted = new List<OmittedQueryMember>();
        var raw = false;
        // The DTOs among the parameters, and the fields each of them gave.
        var dtos = new List<(IParameterSymbol Parameter, int Start, int End)>();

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
                var start = fields.Count;
                Flatten((INamedTypeSymbol)parameter.Type, fields, omitted, registry);
                dtos.Add((parameter, start, fields.Count));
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

        var keyIsItsName = Prefix(fields, dtos, registry);
        return parameters.Count == 0 ? null : new FormShape(fields, raw, parameters, omitted) { KeyIsItsName = keyIsItsName };
    }

    /// <summary>
    /// Puts the fields of a DTO behind the prefix model binding reads them under (#294,
    /// <c>NestedMemberBindingTests</c>). It reads a DTO without a prefix, unless the parameter
    /// has an explicit name (<c>[FromForm(Name = "p")]</c>, <c>[Bind(Prefix = "p")]</c>,
    /// <c>[ModelBinder(Name = "p")]</c>), which is then always the prefix; or unless some key of
    /// the form is the parameter's name or is under it (<c>filter</c>, <c>filter.min</c>,
    /// <c>filter[0]</c>), without regard to case: then it reads every member behind that name,
    /// and none without. A file part does not count. So the fields get the prefix where the
    /// form would otherwise be read wrongly.
    /// <para>
    /// Three cases keep the keys as they are:
    /// <list type="bullet">
    ///   <item>An explicit empty name (<c>[FromForm(Name = "")]</c>, <c>[Bind(Prefix = "")]</c>):
    ///   model binding reads the DTO without a prefix, and does not fall back to the parameter's name.</item>
    ///   <item>A model binder of its own on the parameter or its type: only the binder knows the keys it reads.</item>
    ///   <item>A DTO whose only key is the parameter's name (<c>v</c> for <c>[FromForm] T v</c>
    ///   with one member <c>V</c>). A binder registered through a provider can't be seen in
    ///   the source, and may read that key. For a type without one, the key is read behind
    ///   the prefix, so the member arrives empty. That is a known limit, and it is no worse
    ///   than before #294, and it is reported (<c>SW2025</c>).</item>
    /// </list>
    /// </para>
    /// </summary>
    /// <returns>The DTOs of the third case, with their one key.</returns>
    private static List<(IParameterSymbol Parameter, string Key)> Prefix(List<FormField> fields, List<(IParameterSymbol Parameter, int Start, int End)> dtos, TypeRegistry? registry)
    {
        // Without the model, only the types the fields name are wanted.
        var keyIsItsName = new List<(IParameterSymbol Parameter, string Key)>();
        if (registry is null)
            return keyIsItsName;

        static IEnumerable<string> Keys(IReadOnlyList<RestQueryMember> members)
            => members.SelectMany(m => m.Members is { } nested ? Keys(nested) : [m.Key]);

        // The keys the client sends: not a file's, and not a value's that is left out (WhyNotSent).
        List<string> Sent(IEnumerable<FormField> of) => of
            .Where(f => f.Kind == FormFieldKind.Value && (f.Members is not null || IsSent(f, registry)))
            .SelectMany(f => f.Members is { } members ? Keys(members) : [f.Name])
            .ToList();

        var keys = Sent(fields);
        foreach (var (parameter, start, end) in dtos)
        {
            if (OwnModelBinder.Of(parameter, parameter.Type) is not null)
                continue;

            string? prefix;
            if (QueryObjects.ExplicitPrefix(parameter, inForm: true) is { } given)
            {
                prefix = given.Length == 0 ? null : given;
            }
            else
            {
                var own = Sent(fields.Skip(start).Take(end - start));
                var onlyItsName = own is [var only] && only.Equals(parameter.Name, StringComparison.OrdinalIgnoreCase);
                prefix = !onlyItsName && keys.Any(key => IsUnder(key, parameter.Name)) ? parameter.Name : null;
                if (onlyItsName)
                    keyIsItsName.Add((parameter, own[0]));
            }

            if (prefix is null)
                continue;

            for (var i = start; i < end; i++)
            {
                fields[i] = fields[i] with
                {
                    Key = prefix + "." + fields[i].Name,
                    Members = fields[i].Members is { } members ? QueryObjects.WithPrefix(members, prefix) : null,
                };
            }
        }

        return keyIsItsName;
    }

    /// <summary>
    /// Whether the client sends a value field: one a form can carry (#290). A field it cannot
    /// carry is left out of the form with a warning, where the operation is built.
    /// </summary>
    internal static bool IsSent(FormField field, TypeRegistry registry)
        => field is not { Kind: FormFieldKind.Value, Members: null }
           || ComplexTypes.IsReadFromText(field.Type)
           || QueryObjects.WhyNotSent(field.Type, registry, inForm: true) is null;

    /// <summary>Whether <paramref name="key"/> is <paramref name="name"/> or a key under it, as the binder compares them.</summary>
    private static bool IsUnder(string key, string name)
        => key.Equals(name, StringComparison.OrdinalIgnoreCase)
           || (key.Length > name.Length
               && key.StartsWith(name, StringComparison.OrdinalIgnoreCase)
               && key[name.Length] is '.' or '[');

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

    private static void Flatten(INamedTypeSymbol dto, List<FormField> fields, List<OmittedQueryMember> omitted, TypeRegistry? registry)
    {
        var constructor = QueryObjects.BoundConstructor(dto);
        foreach (var property in BoundProperties.Of(dto))
        {
            // A record is created through its constructor: the binder asks the parameter for the
            // binding attributes, not the property, and the value needs no setter (#485).
            var parameter = constructor?.Parameters.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
            ISymbol bound = parameter is null ? property : parameter;
            // Model binding sets a value, a file and an array through the setter, and never
            // without one; a collection it fills in place (ADR 0033, QueryObjectBindingTests). So
            // it does an object: it sets the members of the one it finds (#294).
            var hasSetter = parameter is not null || property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            if (!hasSetter && (!IsCollection(property.Type) || property.Type is IArrayTypeSymbol) && !IsComplex(property.Type))
                continue;

            // [BindNever], on the member or on the DTO: no field of the form (#242).
            var behavior = BindingBehaviors.Of(bound, dto);
            if (behavior == BindingBehavior.Never)
                continue;

            var name = NameOf(bound, char.ToLowerInvariant(property.Name[0]) + property.Name[1..]);
            // Explicitly required ([BindRequired], [Required]): the form has to carry the key
            // whatever the initializer, and a null is no part of a form.
            var explicitly = behavior == BindingBehavior.Required || NullabilityAnalyzer.HasRequiredAttribute(property);
            var nullable = NullabilityAnalyzer.IsNullable(property) && !explicitly;
            var required = (explicitly || NullabilityAnalyzer.IsRequired(property, dto)) && !nullable;
            if (!hasSetter && IsComplex(property.Type))
            {
                // An object without a setter, which model binding fills in place (#294): one an
                // auto-property holds is carried as any other. One a property computes is no part
                // of the form, as before.
                if (IsAutoProperty(property) && Nested(property, dto, name, required, nullable, omitted, registry) is { Field: { } readOnly })
                    fields.Add(readOnly);
                continue;
            }

            if (IsComplex(property.Type) && registry is not null && OwnModelBinder.Of(bound, property.Type) is { } binder)
            {
                // Only the binder knows which keys it reads (SW2023 for a query parameter): the
                // form does not send the members the default binder would read.
                omitted.Add(new OmittedQueryMember(
                    property.Name, $"is read by a model binder of its own ({binder}), which decides itself which keys it reads", QueryObjects.CheckTheBinder));
                continue;
            }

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
            else if (IsComplex(property.Type) && Nested(property, dto, name, required, nullable, omitted, registry) is { } nested)
            {
                // An object the form carries member by member, or one none of whose members it
                // can carry: each member left out is reported on its own, once (#294).
                if (nested.Field is { } field)
                    fields.Add(field);
            }
            else if (IsComplex(property.Type) || (IsCollection(property.Type) && IsComplex(ElementOf(property.Type)!)))
                omitted.Add(new OmittedQueryMember(property.Name, NotFlat, SendSeparately));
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

    /// <summary>
    /// The field of an object in the form, which the form carries member by member under keys
    /// behind the field's name (#294): <c>in.X=7</c>, <c>in.Deep.Y=3</c>. Null for an object it
    /// cannot carry that way, a struct and an object model binding cannot create: the caller
    /// reports that. For an object none of whose members can be sent, the result has no field,
    /// and the members left out are reported, each on its own.
    /// </summary>
    private static NestedField? Nested(
        IPropertySymbol property, INamedTypeSymbol dto, string name, bool required, bool nullable,
        List<OmittedQueryMember> omitted, TypeRegistry? registry)
    {
        if (registry is null)
        {
            // Only the types the form names are wanted: a class may be an object of the model.
            return property.Type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false }
                ? new NestedField(new FormField(name, FormFieldKind.Value, property.Type, false, nullable, property) { Members = [] })
                : null;
        }

        if (QueryObjects.FormObject(property.Type, registry) is not { } type)
            return null;
        var members = QueryObjects.FormMembers(property, type, dto, name, registry, omitted);
        if (members.Count == 0)
            return new NestedField(null);

        // An object its initializer creates is required where the server demands a key inside
        // it, also where its type admits null: the initializer makes it exist all the same.
        var demanded = QueryObjects.DemandsKeys(property, type, dto);
        return new NestedField(new FormField(name, FormFieldKind.Value, property.Type, required || demanded, nullable, property) { Members = members });
    }

    /// <summary>Whether the property keeps its value in a field of its own, as <c>{ get; } = new()</c> does.</summary>
    private static bool IsAutoProperty(IPropertySymbol property)
        => property.ContainingType.GetMembers().OfType<IFieldSymbol>()
            .Any(f => SymbolEqualityComparer.Default.Equals(f.AssociatedSymbol, property));

    /// <summary>An object of the form: its field, or none where none of its members can be sent.</summary>
    private sealed record NestedField(FormField? Field);

    /// <summary>The explicit form key from <c>[FromForm(Name = …)]</c> and the like, else <paramref name="fallback"/>.</summary>
    private static string NameOf(ISymbol symbol, string fallback)
        => InheritedAttributes.Of(symbol)
            .Where(a => a.AttributeClass is { } c && NameAttributes.Contains(c.ToDisplayString()))
            .Select(a => a.NamedArguments.FirstOrDefault(n => n.Key == "Name").Value.Value as string)
            .FirstOrDefault(n => !string.IsNullOrEmpty(n))
            ?? fallback;

    /// <summary>A file, several files, or null for any other type.</summary>
    internal static FormFieldKind? FileKind(ITypeSymbol type)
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
