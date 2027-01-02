using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>A member of a query object that is left out of the request, why, and what to do about it.</summary>
internal sealed record OmittedQueryMember(string Path, string Reason, string Advice);

/// <summary>A query object as it was read; its keys have no prefix yet.</summary>
/// <param name="ExplicitName">The explicit name of its parameter, which is then the prefix.</param>
/// <param name="Members">The members a client sends.</param>
/// <param name="Omitted">The members that are left out and reported.</param>
/// <param name="ReadKeys">
/// Every key model binding reads for the object, also for a member no client sends. The prefix
/// is decided on these: the binder reads a key whether or not the client meant it for the object.
/// </param>
internal sealed record QueryObject(
    string? ExplicitName, IReadOnlyList<RestQueryMember> Members, IReadOnlyList<OmittedQueryMember> Omitted, IReadOnlyList<string> ReadKeys)
{
    /// <summary>
    /// The object names no source, on a controller without <c>[ApiController]</c> (#230): the
    /// binder asks the route for every key before it asks the query.
    /// </summary>
    public bool ReadsRoute { get; init; }

    /// <summary>
    /// The members are sent in a form, which the binder asks before the route: a route value
    /// with a member's key does not get in the way, one with the parameter's name still does.
    /// </summary>
    public bool SentInForm { get; init; }

    /// <summary>
    /// The parameter's explicit name is empty (<c>[FromQuery(Name = "")]</c>): model binding reads
    /// the object without a prefix, and never takes the parameter's name for one (#294).
    /// </summary>
    public bool WithoutPrefix { get; init; }
}

/// <summary>
/// Reads an object an action binds from the query with <c>[FromQuery]</c> (#29, ADR 0031): the
/// members the client sends, under the keys ASP.NET Core's model binding reads them from.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>A key is the property's name, or the explicit name on it (<c>[FromQuery(Name = …)]</c>,
///   <c>[BindProperty(Name = …)]</c>, <c>[ModelBinder(Name = …)]</c>). For a record the binder
///   creates through its constructor, the constructor's parameter is asked instead of the
///   property. Model binding does not know the JSON naming policy or <c>[JsonPropertyName]</c>.</item>
///   <item>A member is listed when the binder reads it and the client's type has it: a value or
///   an array needs a public setter (<c>init</c> counts) or a constructor parameter; a
///   collection or an object is filled in place and needs none.</item>
///   <item>A collection of objects, a dictionary, a struct, a type without a known text and a
///   member with a binding source of its own are left out and reported.</item>
/// </list>
/// </remarks>
internal static class QueryObjects
{
    private const string FromQueryAttribute = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string FromFormAttribute = "Microsoft.AspNetCore.Mvc.FromFormAttribute";
    private const string TypeConverterAttribute = "System.ComponentModel.TypeConverterAttribute";
    private const string BindAttribute = "Microsoft.AspNetCore.Mvc.BindAttribute";

    private const string BindAsMembers = "Bind its values as members of their own, or post JSON.";
    private const string MakeItAClass = "Make it a class or a record class.";
    private const string DeclareAsDictionary = "Declare it as Dictionary<K, V> or IDictionary<K, V>, which the client sends as numbered pairs.";
    private const string DeclareAsCollection = "Declare it as List<T> or T[], which the client sends as a repeated key.";
    private const string BindAsParameter = "Bind it as a parameter of its own, which the client sends as the text.";
    private const string DeclareValuesAsCollection = "Declare its values as List<T> or T[], which the client sends.";
    private const string NoParameter = "The generated client has no parameter for it.";
    private const string NoConstructor = "has no constructor model binding can use: the action fails";
    private const string GiveItAConstructor = "Give it a constructor without parameters, or make it a record with one constructor.";
    private const string FileInDto = "Make it a member of the form's DTO itself, which the client sends as a file.";

    /// <summary>What a form says about a member that a model binder of its own reads (the advice of SW2023).</summary>
    internal const string CheckTheBinder = "Check which keys the binder reads, and send them as fields of their own.";

    private static readonly HashSet<string> NameAttributes =
    [
        FromQueryAttribute,
        "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
        "Microsoft.AspNetCore.Mvc.BindPropertyAttribute",
        // On a parameter of an action that is not read from the query (#209).
        "Microsoft.AspNetCore.Mvc.FromRouteAttribute",
        "Microsoft.AspNetCore.Mvc.FromHeaderAttribute",
    ];

    /// <summary>The attributes that make the binder read a member from somewhere else than the query.</summary>
    private static readonly Dictionary<string, string> OtherSources = new(StringComparer.Ordinal)
    {
        ["Microsoft.AspNetCore.Mvc.FromHeaderAttribute"] = "a header",
        ["Microsoft.AspNetCore.Mvc.FromRouteAttribute"] = "the route",
        ["Microsoft.AspNetCore.Mvc.FromFormAttribute"] = "a form",
        ["Microsoft.AspNetCore.Mvc.FromBodyAttribute"] = "the body",
        ["Microsoft.AspNetCore.Mvc.FromServicesAttribute"] = "the services",
        ["Microsoft.Extensions.DependencyInjection.FromKeyedServicesAttribute"] = "the services",
    };

    /// <summary>
    /// The query object <paramref name="parameter"/> binds, or null when it is not one: it has
    /// no <c>[FromQuery]</c>, or its type is not an object the client has a type for.
    /// </summary>
    /// <param name="parameter">The action's parameter.</param>
    /// <param name="registry">The types of the model.</param>
    /// <param name="withoutSource">
    /// The parameter names no source and its controller has no <c>[ApiController]</c> (#230):
    /// the binder reads its members from the form, the route and the query, as it reads those of
    /// a <c>[FromQuery]</c> object from the query alone.
    /// </param>
    public static QueryObject? Read(IParameterSymbol parameter, TypeRegistry registry, bool withoutSource = false)
        => ReadObject(parameter, registry, withoutSource) is { } read ? read with { ReadsRoute = withoutSource } : null;

    /// <summary>
    /// The type of a form member that the form carries member by member (#294): a class or a
    /// record class the model has a record for, which model binding can create. Null for any
    /// other type, also for a struct, whose members model binding does not set (#276).
    /// </summary>
    public static INamedTypeSymbol? FormObject(ITypeSymbol type, TypeRegistry registry)
        => ObjectType(type, registry) is { TypeKind: TypeKind.Class } named && CanBeCreated(named) ? named : null;

    /// <summary>
    /// The members of an object in a form (#294), with the keys model binding reads them from:
    /// the form field's name, a dot and the member's key, as in a query object (<c>in.X</c>,
    /// <c>in.Deep.Y</c>).
    /// </summary>
    /// <param name="property">The member of the form's DTO.</param>
    /// <param name="type">Its object type, from <see cref="FormObject"/>.</param>
    /// <param name="dto">The form's DTO, to stop at an object that contains it.</param>
    /// <param name="fieldName">The form field's name.</param>
    /// <param name="registry">The types of the model.</param>
    /// <param name="omitted">Receives the members that are left out and reported.</param>
    public static IReadOnlyList<RestQueryMember> FormMembers(
        IPropertySymbol property, INamedTypeSymbol type, INamedTypeSymbol dto, string fieldName, TypeRegistry registry, List<OmittedQueryMember> omitted)
        => Members(type, registry, keyPrefix: fieldName + ".", path: property.Name, around: [dto, type], omitted, readKeys: [], listed: true, inForm: true);

    /// <inheritdoc cref="DemandsKeys(IPropertySymbol, INamedTypeSymbol, IReadOnlyList{INamedTypeSymbol})"/>
    public static bool DemandsKeys(IPropertySymbol property, INamedTypeSymbol type, INamedTypeSymbol dto)
        => DemandsKeys(property, type, [dto]);

    /// <summary>
    /// Whether a query carries the type as one value or as a repeated key: a value with a known
    /// text, a <c>byte[]</c>, an enum, or a collection of those.
    /// </summary>
    public static bool IsValueOrValues(ITypeSymbol type, TypeRegistry registry)
        => TypeRefBuilder.Build(type, registry) is var reference
           && (IsValue(reference, registry) || (ElementOf(reference) is { } element && IsValue(element, registry)));

    /// <summary>
    /// Why a query or a form can't carry a value of this type, in words that follow the value's
    /// name, or null when it can (#290). It can carry a value model binding reads from one text,
    /// a collection of such values, and a dictionary of them that model binding can create. An
    /// object is no value here: it is a query object, or nothing.
    /// </summary>
    /// <param name="type">The type of the parameter, the member or the field.</param>
    /// <param name="registry">The types of the model.</param>
    /// <param name="inForm">Whether the value is a field of a form, which the words then name.</param>
    public static string? WhyNotSent(ITypeSymbol type, TypeRegistry registry, bool inForm)
    {
        var where = inForm ? "form" : "query";
        if (IsReadOnlyDictionary(type))
            return inForm
                ? "is an IReadOnlyDictionary, which model binding never creates from a form"
                : "is an IReadOnlyDictionary, which model binding never creates from a query";
        if (DictionaryOf(type) is not null)
        {
            if (!CanBeCreatedAsDictionary(type))
                return "is a dictionary model binding cannot create (an abstract class, or a class without a constructor without parameters)";
            return !HoldsObjects(type)
                ? null
                : DictionaryOfObjects(where);
        }

        if (IsCollectionClass(type, registry) && !CanBeFilledAsCollection(type))
            return "is a class derived from a collection that model binding cannot create or fill (it is abstract, has no constructor without parameters, or is read-only)";
        if (IsFlatValue(type))
            return null;
        if (ElementOf(type) is not null)
            return !HoldsObjects(type) ? null : CollectionOfObjects(where);
        return $"has a type without a known text, which a flat {where} can't carry";
    }

    private static string CollectionOfObjects(string where) => $"is a collection of objects or of collections, which a flat {where} can't carry";

    private static string DictionaryOfObjects(string where)
        => $"is a dictionary whose keys or values are objects, dictionaries or collections of objects, which a flat {where} can't carry";

    /// <summary>
    /// Whether the elements of a collection, or the keys or values of a dictionary, are more than
    /// one text each: objects, or collections of them. A value of a dictionary may be a collection of texts.
    /// </summary>
    private static bool HoldsObjects(ITypeSymbol type)
    {
        static bool IsValues(ITypeSymbol value) => ElementOf(value) is { } element && IsFlatValue(element);
        return DictionaryOf(type) is ({ } key, { } value)
            ? !IsFlatValue(key) || !(IsFlatValue(value) || IsValues(value))
            : ElementOf(type) is not null && !IsValues(type);
    }

    /// <summary>
    /// The type a query or a form value has in the client (#290):
    /// <list type="bullet">
    ///   <item>A type the backend parses from one text itself (<c>TryParse</c>, <c>IParsable</c>, a
    ///   type converter) is a string, as a single parameter of it is (#172), also as the element
    ///   of a collection and as the key or value of a dictionary.</item>
    ///   <item>A dictionary, also a class derived from one or a <c>SortedDictionary</c>, is a
    ///   <see cref="MapTypeRef"/> of its keys and values, as model binding reads them all alike.</item>
    ///   <item>Any other type is what <see cref="TypeRefBuilder"/> builds.</item>
    /// </list>
    /// </summary>
    public static TypeRef FlatTypeRef(ITypeSymbol type, TypeRegistry registry) => FlatTypeRef(type, registry, depth: 0);

    /// <summary>
    /// What a query or a form can carry has at most two levels: the values of a dictionary, and
    /// the elements of such a value. Anything below is not sent (<see cref="WhyNotSent"/>), and a
    /// collection that holds itself (<c>class Tree : List&lt;Tree&gt;</c>, <c>interface INodes : IList&lt;INodes&gt;</c>)
    /// has no end there (#467).
    /// </summary>
    private const int MaxFlatDepth = 2;

    private static TypeRef FlatTypeRef(ITypeSymbol type, TypeRegistry registry, int depth)
    {
        if (depth > MaxFlatDepth)
            return TypeRefBuilder.Build(type, registry);

        if (IsParsedText(type))
            return new PrimitiveRef(PrimitiveKind.String);

        var built = TypeRefBuilder.Build(type, registry);
        if (IsReadOnlyDictionary(type))
            return built;
        if (DictionaryOf(type) is ({ } key, { } value))
        {
            return new MapTypeRef
            {
                Key = FlatTypeRef(key, registry, depth + 1),
                Value = FlatTypeRef(value, registry, depth + 1),
                ValueNullable = NullabilityAnalyzer.IsNullable(value),
            };
        }

        if (IsCollectionClass(type, registry) && ElementOf(type) is { } item)
        {
            // Model binding reads it as the collection it derives from, and none of its own
            // members (#302, CollectionClassBindingTests).
            return new ListTypeRef
            {
                Element = FlatTypeRef(item, registry, depth + 1),
                ElementNullable = NullabilityAnalyzer.IsNullable(item),
                Shape = Implements(type, "System.Collections.Generic.ISet<T>") ? CollectionShape.Set : CollectionShape.List,
            };
        }

        if (ElementOf(type) is { } element && IsParsedText(element))
        {
            var text = new PrimitiveRef(PrimitiveKind.String);
            return built switch
            {
                ArrayTypeRef array => array with { Element = text },
                ListTypeRef list => list with { Element = text },
                _ => built,
            };
        }

        return built;
    }

    /// <summary>
    /// Whether a key or a value of the dictionary, or an element of its value, is a type the
    /// backend parses from its own text and the client holds as an object of the model. A
    /// framework type such as <c>IPAddress</c> is the any-type in the client's type, which the
    /// caller fills with its text (#302).
    /// </summary>
    private static bool HasParsedText(ITypeSymbol dictionary, TypeRegistry registry)
    {
        bool Held(ITypeSymbol type) => IsParsedText(type) && IsModelObject(type, registry);
        return DictionaryOf(dictionary) is ({ } key, { } value)
           && (Held(key) || Held(value) || (ElementOf(value) is { } element && Held(element)));
    }

    /// <summary>
    /// Whether the type is a class derived from a collection that the backend parses from one text
    /// (<c>class StatusList : List&lt;string&gt;, IParsable&lt;StatusList&gt;</c>), or a collection or dictionary
    /// with one in it (#472). The field of the client's type is the collection, as JSON has it (#293).
    /// </summary>
    private static bool HoldsParsedCollection(ITypeSymbol type, TypeRegistry registry)
    {
        bool Is(ITypeSymbol? part) => part is not null && IsParsedText(part) && TypeRefBuilder.BuildJson(part, registry) is ListTypeRef or ArrayTypeRef or MapTypeRef;
        if (IsParsedText(type))
            return Is(type);
        return DictionaryOf(type) is ({ } key, { } value)
            ? Is(key) || Is(value) || (!IsParsedText(value) && Is(ElementOf(value)))
            : Is(ElementOf(type));
    }

    /// <summary>Whether the backend parses the type from one text with its own code, so that the client holds it as that text.</summary>
    private static bool IsParsedText(ITypeSymbol type)
        => !TypeRefBuilder.IsBytes(type) && ComplexTypes.IsReadFromText(type.WithNullableAnnotation(NullableAnnotation.None));

    /// <summary>Whether the type is <c>IReadOnlyDictionary&lt;K, V&gt;</c>, which model binding never creates (#290, <c>DictionaryBindingTests</c>).</summary>
    public static bool IsReadOnlyDictionary(ITypeSymbol type)
        => type.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>";

    /// <summary>
    /// Whether the type is a class derived from a collection (<c>Tags : List&lt;string&gt;</c>), which
    /// has no list type of its own here, while model binding reads it as the collection it derives
    /// from and none of its own members (#302, <c>CollectionClassBindingTests</c>).
    /// </summary>
    private static bool IsCollectionClass(ITypeSymbol type, TypeRegistry registry)
        => DictionaryOf(type) is null
           && ElementOf(type) is not null
           && TypeRefBuilder.Build(type, registry) is not (ArrayTypeRef or ListTypeRef);

    /// <summary>
    /// Whether model binding can create and fill the collection class: not abstract, a public
    /// constructor without parameters, an <c>ICollection&lt;T&gt;</c>, and not read-only. A class
    /// without such a constructor fails the request with 500; one derived from
    /// <c>ReadOnlyCollection&lt;T&gt;</c> keeps its own items (<c>CollectionClassBindingTests</c>).
    /// </summary>
    private static bool CanBeFilledAsCollection(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeKind: TypeKind.Class, IsAbstract: false } named
           && named.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.IsEmpty)
           && named.AllInterfaces.Any(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_ICollection_T)
           && !BaseTypes(named).Any(b => b.OriginalDefinition.ToDisplayString()
               is "System.Collections.ObjectModel.ReadOnlyCollection<T>" or "System.Collections.ObjectModel.ReadOnlyObservableCollection<T>");

    private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
    {
        for (var current = type.BaseType; current is not null; current = current.BaseType)
            yield return current;
    }

    private static bool Implements(ITypeSymbol type, string openInterface)
        => type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == openInterface);

    /// <summary>
    /// The key and value types of a dictionary: a type that is or implements
    /// <c>IDictionary&lt;K, V&gt;</c> or <c>IReadOnlyDictionary&lt;K, V&gt;</c>; null for any other type.
    /// </summary>
    public static (ITypeSymbol Key, ITypeSymbol Value)? DictionaryOf(ITypeSymbol type)
    {
        if (type is not INamedTypeSymbol named)
            return null;
        var found = named.AllInterfaces.Prepend(named).FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>")
            ?? named.AllInterfaces.Prepend(named).FirstOrDefault(i => i.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>");
        return found is { TypeArguments: [var key, var value] } ? (key, value) : null;
    }

    /// <summary>
    /// Whether model binding can create the dictionary: the interface <c>IDictionary&lt;K, V&gt;</c>,
    /// for which it creates a <c>Dictionary</c>, or a class that is not abstract and has a public
    /// constructor without parameters (<c>DictionaryBindingTests</c>).
    /// </summary>
    private static bool CanBeCreatedAsDictionary(ITypeSymbol type)
        => type is INamedTypeSymbol named
           && (named.OriginalDefinition.ToDisplayString() == "System.Collections.Generic.IDictionary<TKey, TValue>"
               || (named.TypeKind == TypeKind.Class && !named.IsAbstract
                   && named.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.IsEmpty)));

    /// <summary>
    /// Whether model binding reads the type from one text: a type that is not complex in MVC's
    /// sense (a primitive, an enum, a type with a type converter or its own <c>TryParse</c>), or
    /// a <c>byte[]</c>. A framework enum the model has no definition for counts: the client writes
    /// its text, as before (#290). A type the backend parses itself is a string in the client
    /// (<see cref="FlatTypeRef(ITypeSymbol, TypeRegistry)"/>), also where the model has a record for it.
    /// </summary>
    private static bool IsFlatValue(ITypeSymbol type)
        // Without the annotation: IsComplex knows Uri by its name, and "Uri?" is not that name.
        => TypeRefBuilder.IsBytes(type) || !ComplexTypes.IsComplex(type.WithNullableAnnotation(NullableAnnotation.None));

    /// <summary>The element of a collection: an array or an <c>IEnumerable&lt;T&gt;</c> other than a string or a <c>byte[]</c>; null for any other type.</summary>
    private static ITypeSymbol? ElementOf(ITypeSymbol type) => type switch
    {
        _ when TypeRefBuilder.IsBytes(type) => null,
        { SpecialType: SpecialType.System_String } => null,
        IArrayTypeSymbol array => array.ElementType,
        INamedTypeSymbol named => named.AllInterfaces.Prepend(named)
            .FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0],
        _ => null,
    };

    private static QueryObject? ReadObject(IParameterSymbol parameter, TypeRegistry registry, bool withoutSource)
    {
        // A class derived from a dictionary is bound as a dictionary, not member by member (#290),
        // and one derived from a collection as that collection (#302).
        if (DictionaryOf(parameter.Type) is not null || IsCollectionClass(parameter.Type, registry))
            return null;

        if ((!withoutSource && !InheritedAttributes.Of(parameter).Any(a => a.AttributeClass?.ToDisplayString() == FromQueryAttribute))
            || ObjectType(parameter.Type, registry) is not { } type)
        {
            return null;
        }

        // Model binding cannot bind a struct member by member: the action fails with an
        // exception. Sending nothing is the least wrong a client can do, and it says so.
        if (type.TypeKind == TypeKind.Struct)
        {
            return new QueryObject(
                ExplicitName(parameter),
                Members: [],
                Omitted: [new OmittedQueryMember(parameter.Name, "is a struct, which model binding cannot bind from a query: the action fails", MakeItAClass)],
                ReadKeys: []);
        }

        // Nor can it bind an object it cannot create: the action fails, with or without keys.
        if (!CanBeCreated(type))
        {
            return new QueryObject(
                ExplicitName(parameter),
                Members: [],
                Omitted: [new OmittedQueryMember(parameter.Name, NoConstructor, GiveItAConstructor)],
                ReadKeys: []);
        }

        var omitted = new List<OmittedQueryMember>();
        var readKeys = new List<string>();
        var members = Members(type, registry, keyPrefix: "", path: parameter.Name, [type], omitted, readKeys, listed: true, BoundMembers(parameter) ?? BoundMembers(type));
        return new QueryObject(ExplicitName(parameter), members, omitted, readKeys) { WithoutPrefix = ExplicitPrefix(parameter, inForm: false) is "" };
    }

    /// <summary>
    /// Decides which query objects send their keys behind a prefix, and returns the prefix of
    /// each (null for none), in the order of <paramref name="parameters"/>.
    /// </summary>
    /// <remarks>
    /// Model binding reads a query object without a prefix, unless some key in the query is the
    /// parameter's name or is under it: then it reads every member behind that name, and none
    /// without. So an object gets its prefix where the query would otherwise be read wrongly:
    /// <list type="bullet">
    ///   <item>The parameter has an explicit name. Then that name is the prefix, always.</item>
    ///   <item>One of the keys the binder reads for it is also a key of another query object or
    ///   a plain query parameter, or is under one. Both objects get their prefix, so that neither
    ///   reads the other's keys. That counts for a member no client sends as well: the binder
    ///   reads its key all the same.</item>
    ///   <item>A key, its own or another parameter's, is the parameter's name or is under it.</item>
    /// </list>
    /// Keys are compared without regard to case, as the binder compares them.
    /// </remarks>
    /// <param name="parameters">The query parameters of the action.</param>
    /// <param name="routeKeys">
    /// The names of the route's placeholders. An object that names no source
    /// (<see cref="QueryObject.ReadsRoute"/>) reads a key from the route before the query, so a
    /// placeholder is a claim on its keys like another parameter's: behind its prefix the object
    /// is read from the query.
    /// </param>
    public static IReadOnlyList<string?> Prefixes(
        IReadOnlyList<(string Name, string BinderName, QueryObject? Object)> parameters, IReadOnlyCollection<string>? routeKeys = null)
    {
        // What each parameter claims of the query: a plain parameter its key, an object with an
        // explicit name that name, any other object the keys the binder reads for it and its own
        // name, which the binder takes for its prefix as soon as a key is under it.
        var claims = parameters
            .Select(p => p.Object switch
            {
                null => (IReadOnlyList<string>)[p.BinderName],
                { ExplicitName: not null } => [p.BinderName],
                { WithoutPrefix: true } queryObject => queryObject.ReadKeys,
                { } queryObject => [.. queryObject.ReadKeys, p.Name],
            })
            .ToList();

        var prefixes = new List<string?>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var (name, binderName, queryObject) = parameters[i];
            // An explicit empty name: the binder reads no prefix, whatever the other keys are.
            if (queryObject is null or { WithoutPrefix: true })
            {
                prefixes.Add(null);
                continue;
            }

            var needed = queryObject.ExplicitName is not null
                || queryObject.ReadKeys.Any(key => IsUnder(key, name))
                || claims.Where((_, other) => other != i).SelectMany(c => c)
                    .Any(theirs => claims[i].Any(mine => IsUnder(mine, theirs) || IsUnder(theirs, mine)))
                // The route is read before the query, but after a form: there only a route value
                // that is the parameter's name, which the binder takes for the prefix, counts.
                || (queryObject.ReadsRoute && (routeKeys ?? []).Any(theirs =>
                    (queryObject.SentInForm ? [name] : claims[i]).Any(mine => IsUnder(mine, theirs) || IsUnder(theirs, mine))));
            prefixes.Add(needed ? binderName : null);
        }

        return prefixes;
    }

    /// <summary>The members with <paramref name="prefix"/> and a dot before every key.</summary>
    public static IReadOnlyList<RestQueryMember> WithPrefix(IReadOnlyList<RestQueryMember> members, string prefix)
        => members.Select(m => m with
        {
            Key = prefix + "." + m.Key,
            Members = m.Members is { } nested ? WithPrefix(nested, prefix) : null,
        }).ToList();

    /// <summary>Whether <paramref name="key"/> is <paramref name="name"/> or a key under it, as the binder compares them.</summary>
    private static bool IsUnder(string key, string name)
        => key.Equals(name, StringComparison.OrdinalIgnoreCase)
           || (key.Length > name.Length
               && key.StartsWith(name, StringComparison.OrdinalIgnoreCase)
               && key[name.Length] is '.' or '[');

    /// <summary>
    /// The members of <paramref name="type"/> a client sends.
    /// </summary>
    /// <param name="type">The object's type.</param>
    /// <param name="registry">The types of the model.</param>
    /// <param name="keyPrefix">The keys of the objects around this one, with their dots.</param>
    /// <param name="path">The C# path to the object, for a warning.</param>
    /// <param name="around">The types of the objects around this one and its own, to find an object that contains itself.</param>
    /// <param name="omitted">Receives the members that are left out and reported.</param>
    /// <param name="readKeys">Receives every key the binder reads, sent or not.</param>
    /// <param name="listed">
    /// False inside a member the client's type does not have: nothing is sent and nothing is
    /// reported there, but the binder still reads the keys.
    /// </param>
    /// <param name="include">The only members of this object the binder sets (<c>[Bind("A", "B")]</c>); null for all.</param>
    /// <param name="inForm">The object is a member of a form (#294): <c>[FromForm]</c> is its own source, <c>[FromQuery]</c> another.</param>
    private static List<RestQueryMember> Members(
        INamedTypeSymbol type, TypeRegistry registry, string keyPrefix, string path, IReadOnlyList<INamedTypeSymbol> around,
        List<OmittedQueryMember> omitted, List<string> readKeys, bool listed, IReadOnlySet<string>? include = null, bool inForm = false)
    {
        // The client's type has the fields of the record and of its bases. A property that is
        // not one of them ([JsonIgnore], extension data) cannot be passed, so it is not sent.
        var fields = FieldNames(type, registry);
        var constructor = BoundConstructor(type);
        // What the warnings name: the query, or the form the object is in.
        var where = inForm ? "form" : "query";

        // Base-most first, as the binder's metadata lists them.
        var chain = new List<INamedTypeSymbol>();
        for (var current = type; current is { SpecialType: not SpecialType.System_Object and not SpecialType.System_ValueType }; current = current.BaseType)
            chain.Insert(0, current);

        // A field and a non-public property are members of the record only because the serializer
        // writes them (#293). Model binding never sets them, so a record that is only bound has
        // none of them in its request shape, as for [BindNever].
        foreach (var member in chain.SelectMany(t => t.GetMembers()))
        {
            if (member is IFieldSymbol { IsStatic: false, IsConst: false, IsImplicitlyDeclared: false }
                or IPropertySymbol { IsStatic: false, IsIndexer: false, DeclaredAccessibility: not Accessibility.Public })
            {
                registry.NeverBound.UnionWith(FieldsOf(type, member, registry).Select(f => f.Key));
            }
        }

        var members = new List<RestQueryMember>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in chain.SelectMany(t => t.GetMembers().OfType<IPropertySymbol>()))
        {
            if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null)
                continue;
            if (!seen.Add(property.Name))
                continue;

            // The binder creates a record through its constructor and then asks the parameter,
            // not the property, for the binding attributes; the value needs no setter.
            var parameter = constructor?.Parameters.FirstOrDefault(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));
            ISymbol bound = parameter is null ? property : parameter;
            // [BindRequired] and [BindNever], on the member or on the class of the object (#242).
            var behavior = BindingBehaviors.Of(bound, type);
            // What the attributes say holds for every record that has the member, each by what its
            // own property says; what its type says holds for all of them.
            var held = FieldsOf(type, property, registry);
            var keys = held.Select(h => h.Key).ToList();
            BindingBehavior BehaviorOf(IPropertySymbol declaration)
                => SymbolEqualityComparer.Default.Equals(declaration, property) ? behavior : BindingBehaviors.Of(declaration, declaration.ContainingType);
            if (behavior == BindingBehavior.Never)
            {
                registry.NeverBound.UnionWith(held.Where(h => BehaviorOf(h.Property) == BindingBehavior.Never).Select(h => h.Key));
                continue;
            }

            // [Bind("A", "B")] on the parameter or the type: no other member is bound at all.
            if (include is not null && !include.Contains(property.Name))
                continue;

            var inClient = listed && fields.Contains(property.Name);
            var memberPath = path + "." + property.Name;
            void Omit(string reason, string advice)
            {
                // A member the client does not send is no part of the request shape of a type
                // that is only bound, as a struct member is not (#276): the client's type does not
                // ask for what it cannot send (#294).
                registry.NeverBound.UnionWith(keys);
                if (inClient)
                    omitted.Add(new OmittedQueryMember(memberPath, reason, advice));
            }

            // A member with a source of its own is read from there; its name is no key of the query.
            if (OtherSource(bound, inForm) is { } source)
            {
                Omit($"is bound from {source}, not from the {where}", NoParameter);
                continue;
            }

            // The serializer writes a memory type of bytes like a byte[]; model binding does not
            // bind it, as it binds no struct (#171).
            if (MemoryParameters.IsMemoryOfBytes(property.Type))
            {
                Omit("is a memory type of bytes, which model binding does not bind", "Declare it as byte[], which is read from one Base64 value.");
                continue;
            }

            if (inForm && FormFields.FileKind(property.Type) is not null)
            {
                // Model binding reads a file part under the member's key (In.Doc), but the client's
                // type of the object has no file member: it is a record of the model.
                Omit("is a file inside an object, which the client does not send", FileInDto);
                continue;
            }

            if (inForm && OwnModelBinder.Of(bound, property.Type) is { } binder)
            {
                // Only the binder knows which keys it reads; the default binder's are no help.
                readKeys.Add(keyPrefix + (ExplicitName(bound, inForm) ?? property.Name));
                Omit($"is read by a model binder of its own ({binder}), which decides itself which keys it reads", CheckTheBinder);
                continue;
            }

            var hasSetter = parameter is not null || property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            var key = keyPrefix + (ExplicitName(bound, inForm) ?? property.Name);
            var typeRef = TypeRefBuilder.Build(property.Type, registry);
            var nullable = NullabilityAnalyzer.IsNullable(property);

            // Explicitly required: the request has to carry the key. A null is not sent, so
            // a value or a collection that must be sent has no null in the client (#242).
            void Require()
            {
                if (!inClient)
                    return;
                foreach (var (declaration, key) in held)
                {
                    if (BehaviorOf(declaration) == BindingBehavior.Required)
                        registry.BindingRequired.Add(key);
                    else if (!NullabilityAnalyzer.HasRequiredAttribute(declaration))
                        continue;
                    // The record is asked, not this use: that of a generic type has one member
                    // `T?` for every argument, a value type or not (#477).
                    if (NullabilityAnalyzer.IsNullable(InRecord(declaration, type, key.Record, registry)))
                        registry.BoundNotNull.Add(key);
                }
                // The null of a type argument stays: `T Value` of a Filter<int?> is an int? in the
                // client. One that is null is left out, as any.
                if (behavior == BindingBehavior.Required || NullabilityAnalyzer.HasRequiredAttribute(property))
                    nullable = nullable && IsNullableArgument(InRecord(property, type, keys[0].Record, registry), type);
            }

            // The records whose member the server refuses a request without.
            IEnumerable<(string Record, string Field)> Demanded()
                => held.Where(h => NullabilityAnalyzer.IsRefusedWithoutKey(
                        h.Property, type, SymbolEqualityComparer.Default.Equals(h.Property, property) ? parameter : null, BehaviorOf(h.Property) == BindingBehavior.Required))
                    .Select(h => h.Key);

            if (HoldsParsedCollection(property.Type, registry) && (IsParsedText(property.Type) || WhyNotSent(property.Type, registry, inForm) is null))
            {
                // Model binding reads one text, by the class's own code, and the client's type has
                // a list or a map there (#472). The binder never sets a value
                // or an array without a setter.
                if (!hasSetter && (IsParsedText(property.Type) || property.Type is IArrayTypeSymbol))
                    continue;
                readKeys.Add(key);
                Omit("is or holds a collection class that parses itself from one text, while the client's type has the collection", BindAsParameter);
            }
            else if (IsTextValue(property.Type, registry))
            {
                // The binder sets a value through the setter, and never without one.
                if (!hasSetter)
                    continue;
                readKeys.Add(key);
                Require();
                // A value the binder leaves at its default without the key (#262), also a
                // parameter of a record's constructor without a default.
                if (inClient)
                    registry.BoundDefault.UnionWith(held.Where(h => FormFields.LeftAtDefault(h.Property, BehaviorOf(h.Property))).Select(h => h.Key));
                if (inClient)
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = typeRef, IsNullable = nullable });
            }
            else if (typeRef is ArrayTypeRef or ListTypeRef && ElementOf(property.Type) is { } element && IsTextValue(element, registry))
            {
                // One key=value pair per element. Without a setter the binder adds to the
                // collection it finds, which it cannot do with an array.
                if (!hasSetter && typeRef is ArrayTypeRef)
                    continue;
                readKeys.Add(key);
                Require();
                if (inClient)
                {
                    members.Add(new RestQueryMember
                    {
                        Field = property.Name,
                        Key = key,
                        Type = typeRef,
                        IsNullable = nullable,
                        // An empty collection is no key, which the server may refuse (#275).
                        IsRefusedWithoutKey = NullabilityAnalyzer.IsRefusedWithoutKey(property, type, parameter, behavior == BindingBehavior.Required),
                    });
                }
            }
            else if (IsParsedText(property.Type) && IsModelObject(property.Type, registry))
            {
                // A record of the model that parses itself (#315, NestedMemberBindingTests): model
                // binding reads it from one text under its key, never member by member, and its
                // members are no keys. The client sends the text the caller passes as a string.
                // The binder sets the value through the setter, and never without one.
                if (!hasSetter)
                    continue;
                readKeys.Add(key);
                // The server demands it as it demands any value: [BindRequired], [Required], a
                // reference that may not be null (NestedMemberBindingTests).
                Require();
                if (inClient)
                {
                    registry.SentAsText.UnionWith(keys);
                    registry.TextDemanded.UnionWith(Demanded());
                    // A type whose converter only a base class declares was sent member by member
                    // before, as an object: the member keeps its place in the client's type.
                    if (ObjectType(property.Type, registry) is not null)
                        registry.TextInPlace.UnionWith(keys);
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = new PrimitiveRef(PrimitiveKind.String), IsNullable = nullable });
                }
            }
            else if (typeRef is ArrayTypeRef or ListTypeRef && ElementOf(property.Type) is { } textElement && IsParsedText(textElement) && IsModelObject(textElement, registry))
            {
                // A collection of such records: one text per element under the member's key, as
                // for any value (NestedMemberBindingTests). Without a setter the binder adds to the
                // collection it finds, which it cannot do with an array.
                if (!hasSetter && typeRef is ArrayTypeRef)
                    continue;
                readKeys.Add(key);
                Require();
                if (inClient)
                {
                    var refused = NullabilityAnalyzer.IsRefusedWithoutKey(property, type, parameter, behavior == BindingBehavior.Required);
                    registry.SentAsText.UnionWith(keys);
                    registry.TextDemanded.UnionWith(Demanded());
                    members.Add(new RestQueryMember
                    {
                        Field = property.Name,
                        Key = key,
                        Type = TextOf(typeRef, registry),
                        IsNullable = nullable,
                        IsRefusedWithoutKey = refused,
                    });
                }
            }
            else if (IsCollectionClass(property.Type, registry))
            {
                // Model binding reads it as its collection (#302), a repeated key, which the client
                // does not write for a member, as for a class derived from a dictionary. Declared
                // as a list it would be sent, unless its elements are objects.
                readKeys.Add(key);
                if (HoldsObjects(property.Type))
                    Omit(CollectionOfObjects(where), BindAsMembers);
                else
                    Omit("is a class derived from a collection, which the client does not write as a repeated key", DeclareAsCollection);
            }
            else if (DictionaryOf(property.Type) is not null)
            {
                // Numbered pairs, Tags[0].Key=…&Tags[0].Value=… (#290). The binder fills a
                // dictionary in place, so it needs no setter. One the client cannot send (objects
                // as values, an IReadOnlyDictionary, which the binder never sets) is no part of the
                // request shape of a type that is only bound, as a struct is not (#276). A class
                // derived from a dictionary is one the client does not write as pairs for a member.
                readKeys.Add(key);
                var why = IsReadOnlyDictionary(property.Type) ? WhyNotSent(property.Type, registry, inForm)
                    : HoldsObjects(property.Type) ? DictionaryOfObjects(where)
                    : typeRef is MapTypeRef ? null
                    : "is a class derived from a dictionary, which the client does not write as numbered pairs";
                if (why is not null)
                {
                    Omit(why, HoldsObjects(property.Type) && !IsReadOnlyDictionary(property.Type) ? BindAsMembers : DeclareAsDictionary);
                    continue;
                }

                // The member's type names the class of the values, which the clients have no text
                // for (#469), as for a member that is such a class itself.
                if (DictionaryOf(property.Type) is var (_, values) && IsCollectionClass(values, registry))
                {
                    Omit("is a dictionary whose values are of a collection class, which the client does not write as numbered pairs", DeclareValuesAsCollection);
                    continue;
                }

                Require();
                // A key or value the backend parses itself is sent as its text (#315,
                // NestedMemberBindingTests), as numbered pairs like any other.
                var parsedText = HasParsedText(property.Type, registry);
                if (inClient && parsedText)
                {
                    registry.SentAsText.UnionWith(keys);
                    registry.TextDemanded.UnionWith(Demanded());
                }
                if (inClient)
                {
                    members.Add(new RestQueryMember
                    {
                        Field = property.Name,
                        Key = key,
                        Type = parsedText ? TextOf(typeRef, registry) : typeRef,
                        IsNullable = nullable,
                        // Without its key the server may refuse the request; an empty dictionary
                        // has a key of its own (Tags=), so the client sends it as it is.
                        IsRefusedWithoutKey = NullabilityAnalyzer.IsRefusedWithoutKey(property, type, parameter, behavior == BindingBehavior.Required),
                    });
                }
            }
            else if (ObjectType(property.Type, registry) is { TypeKind: TypeKind.Struct })
            {
                // The binder sets the members of a copy, which is lost: nothing of a struct is bound.
                // So the server never reads it, and a type that is only bound has no such member
                // in its request shape, as for [BindNever] (#276, StructMemberBindingTests).
                Omit("is a struct, whose members model binding does not set", MakeItAClass);
            }
            else if (ObjectType(property.Type, registry) is { } uncreatable && !CanBeCreated(uncreatable))
            {
                // The binder fails as soon as a key is under the member; none must be, of any parameter.
                readKeys.Add(key);
                Omit(NoConstructor, GiveItAConstructor);
            }
            else if (ObjectType(property.Type, registry) is { } nested)
            {
                // Dot notation. Without a setter the binder sets the members of the object it finds.
                if (around.Contains(nested, SymbolEqualityComparer.Default) || EndlessGenerics.Grows(nested, around, throughMembers: true))
                {
                    readKeys.Add(key);
                    Omit($"is an object that contains itself, which has no end in a flat {where}", BindAsMembers);
                    continue;
                }

                var nestedMembers = Members(nested, registry, key + ".", memberPath, [.. around, nested], omitted, readKeys, inClient, inForm: inForm);
                if (nestedMembers.Count == 0)
                {
                    // Nothing of it is sent, so the client's type does not ask for it (#294).
                    registry.NeverBound.UnionWith(keys);
                    continue;
                }

                // An object its initializer creates, which the server refuses without a key it
                // demands inside (#294, NestedMemberBindingTests): the member is required.
                if (inClient)
                    registry.KeyDemanded.UnionWith(held.Where(h => DemandsKeys(h.Property, nested, around)).Select(h => h.Key));
                if (inClient)
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = typeRef, IsNullable = nullable, Members = nestedMembers });
            }
            else
            {
                // The binder reads these with indexed keys or through a converter; either way
                // from keys that start with this one.
                readKeys.Add(key);
                Omit(
                    typeRef switch
                    {
                        MapTypeRef => $"is a dictionary, which a flat {where} can't carry",
                        ListTypeRef or ArrayTypeRef => $"is a collection of objects, which a flat {where} can't carry",
                        _ => "has a type without a known text",
                    },
                    BindAsMembers);
            }
        }

        return members;
    }

    /// <summary>
    /// Whether the server refuses a request that has no key under the member (#294,
    /// <c>NestedMemberBindingTests</c>). That is so for an object its initializer creates without
    /// arguments (<c>= new()</c>) whose type has a member that model validation demands once the
    /// object exists: one that is refused without its key (<see cref="NullabilityAnalyzer.IsRefusedWithoutKey"/>),
    /// or another such object inside. <c>[BindRequired]</c> inside counts only once a key is under
    /// the object, so it does not count here.
    /// </summary>
    /// <param name="property">The member.</param>
    /// <param name="type">The member's object type.</param>
    /// <param name="around">The types of the objects around the member, to stop at one that contains itself.</param>
    internal static bool DemandsKeys(IPropertySymbol property, INamedTypeSymbol type, IReadOnlyList<INamedTypeSymbol> around)
    {
        if (!NullabilityAnalyzer.HasPlainNewInitializer(property) || around.Contains(type, SymbolEqualityComparer.Default) || EndlessGenerics.Grows(type, around, throughMembers: true))
            return false;

        for (var current = type; current is { SpecialType: not SpecialType.System_Object }; current = current.BaseType)
        {
            foreach (var member in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (member.IsStatic || member.IsIndexer || member.DeclaredAccessibility != Accessibility.Public || member.GetMethod is null)
                    continue;
                if (BindingBehaviors.Of(member, type) == BindingBehavior.Never)
                    continue;
                if (NullabilityAnalyzer.IsRefusedWithoutKey(member, type, parameter: null, bindRequired: false))
                    return true;
                if (member.Type is INamedTypeSymbol { TypeKind: TypeKind.Class } inner && DemandsKeys(member, inner, [.. around, type]))
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The constructor model binding creates the object through, or null when it sets the
    /// properties of an object it creates without arguments. That is the case for a record with
    /// one public constructor that has parameters; a constructor without parameters wins.
    /// </summary>
    private static IMethodSymbol? BoundConstructor(INamedTypeSymbol type)
    {
        if (!type.IsRecord || type.TypeKind != TypeKind.Class)
            return null;

        var constructors = type.InstanceConstructors.Where(c => c.DeclaredAccessibility == Accessibility.Public).ToList();
        return constructors is [{ Parameters.Length: > 0 } only] ? only : null;
    }

    /// <summary>
    /// Whether model binding can create the object: through a public constructor without
    /// parameters, or, for a record, through its only public constructor. A record with several
    /// constructors that have parameters, and a class with none without, make the action fail.
    /// </summary>
    private static bool CanBeCreated(INamedTypeSymbol type)
        => type.TypeKind != TypeKind.Class
           || type.InstanceConstructors.Any(c => c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0)
           || BoundConstructor(type) is not null;

    /// <summary>
    /// Where the binder reads a member from when it is not the query (or, with
    /// <paramref name="inForm"/>, not the form), in words; else null.
    /// </summary>
    private static string? OtherSource(ISymbol symbol, bool inForm)
        => symbol.GetAttributes()
            .Select(a => a.AttributeClass?.ToDisplayString() switch
            {
                FromQueryAttribute when inForm => "the query",
                FromFormAttribute when inForm => null,
                { } name when OtherSources.TryGetValue(name, out var source) => source,
                _ => null,
            })
            .FirstOrDefault(source => source is not null);

    /// <summary>
    /// The type as an object whose members are bound one by one: a class, record or struct the
    /// model has a record for. Null for a value, a collection, a dictionary, an abstract type and
    /// a type model binding reads from one value.
    /// </summary>
    private static INamedTypeSymbol? ObjectType(ITypeSymbol type, TypeRegistry registry)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];

        return type is INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false } named
            && TypeRefBuilder.Build(named, registry) is NamedTypeRef reference
            && registry.DefinitionFor(reference.Target) is RecordType
            && !IsReadFromOneValue(named)
            ? named
            : null;
    }

    /// <summary>
    /// One value in a query: a primitive with a known text (ADR 0029), a <c>byte[]</c> (one
    /// Base64 value) or an enum of the model.
    /// </summary>
    private static bool IsValue(TypeRef type, TypeRegistry registry) => type switch
    {
        PrimitiveRef { Kind: var kind } => kind != PrimitiveKind.Object,
        NamedTypeRef named => registry.DefinitionFor(named.Target) is EnumType,
        _ => false,
    };

    /// <summary>
    /// Whether a member of a query object or a form is one value the client writes as its text
    /// (#302), decided on the C# type as for a single parameter (#290): a type model binding
    /// reads from one text (<see cref="IsFlatValue"/>), unless the client's type holds it as an
    /// object of the model, whose text the backend's own code defines. So a framework enum
    /// (<c>DayOfWeek</c>), <c>char</c>, <c>IPAddress</c>, <c>Version</c>, <c>CultureInfo</c> and
    /// <c>Uri</c> are values, which the client's type has as the any-type or a primitive.
    /// </summary>
    private static bool IsTextValue(ITypeSymbol type, TypeRegistry registry)
        => IsFlatValue(type) && !IsModelObject(type, registry);

    /// <summary>The type with a <c>string</c> for every record of the model in it (#315, <see cref="TypeShapes.TextOf"/>).</summary>
    private static TypeRef TextOf(TypeRef type, TypeRegistry registry)
        => TypeShapes.TextOf(type, id => FlatValues.IsObject(registry.DefinitionFor(id)));

    /// <summary>Whether the client has a record or a union for the type, which it holds as an object.</summary>
    private static bool IsModelObject(ITypeSymbol type, TypeRegistry registry)
        => TypeRefBuilder.Build(type, registry) is NamedTypeRef named && FlatValues.IsObject(registry.DefinitionFor(named.Target));

    private static TypeRef? ElementOf(TypeRef type) => type switch
    {
        ListTypeRef list => list.Element,
        ArrayTypeRef array => array.Element,
        _ => null,
    };

    /// <summary>
    /// Whether model binding reads the type from one string instead of member by member: it has
    /// a type converter or can parse itself. The client does not know the text of such a value.
    /// </summary>
    private static bool IsReadFromOneValue(INamedTypeSymbol type)
        => type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == TypeConverterAttribute)
           || type.AllInterfaces.Any(i => i.OriginalDefinition.ToDisplayString() == "System.IParsable<TSelf>")
           || type.GetMembers("TryParse").OfType<IMethodSymbol>().Any(m =>
               m is { IsStatic: true, DeclaredAccessibility: Accessibility.Public, Parameters: [{ Type.SpecialType: SpecialType.System_String }, ..] });

    /// <summary>The names of the fields the client's type has: the record's own and its bases'.</summary>
    private static HashSet<string> FieldNames(INamedTypeSymbol type, TypeRegistry registry)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        TypeId? id = registry.GetOrCreateId(type);
        while (id is { } current && registry.DefinitionFor(current) is RecordType record)
        {
            names.UnionWith(record.Fields.Select(f => f.Name));
            id = record.BaseType;
        }
        return names;
    }

    /// <summary>
    /// The records that have the field of a member of <paramref name="type"/>, the nearest first,
    /// each with the property its field is for. That is one: the record's own or that of a base. A
    /// generic or an excluded base is no record of the model; the record below it has its members
    /// (#477). A member a derived class overrides, or one its record redeclares (ADR 0033), is a
    /// field of both, and the .NET client has that of the base.
    /// </summary>
    private static List<(TMember Property, (string Record, string Field) Key)> FieldsOf<TMember>(INamedTypeSymbol type, TMember member, TypeRegistry registry)
        where TMember : class, ISymbol
    {
        var fields = new List<(TMember Property, (string Record, string Field) Key)>();
        RecordType? record = registry.DefinitionFor(registry.GetOrCreateId(type)) as RecordType;
        var declaration = member;
        for (var level = type; level is not null && declaration is not null && record is not null; level = level.BaseType)
        {
            // The record of this class, or still that of the one below it.
            if (record.BaseType is { } below && registry.SymbolFor(below) is { } baseSymbol && SymbolEqualityComparer.Default.Equals(baseSymbol, level.OriginalDefinition))
                record = registry.DefinitionFor(below) as RecordType;
            if (record is not null && record.Fields.Any(f => f.Name == member.Name) && !fields.Any(f => f.Key.Record == record.Id.Value))
                fields.Add((declaration, (record.Id.Value, member.Name)));
            if (SymbolEqualityComparer.Default.Equals(declaration.ContainingType.OriginalDefinition, level.OriginalDefinition))
                declaration = (declaration as IPropertySymbol)?.OverriddenProperty as TMember;
        }
        return fields.Count > 0 ? fields : [(member, (registry.GetOrCreateId(type).Value, member.Name))];
    }

    /// <summary>
    /// The property as the record has it: with the type parameters of a generic record, and with
    /// the arguments a base is used with (<c>class IntFilter : Filter&lt;int?&gt;</c>).
    /// </summary>
    private static IPropertySymbol InRecord(IPropertySymbol property, INamedTypeSymbol type, string recordId, TypeRegistry registry)
    {
        for (var current = registry.SymbolFor(new TypeId(recordId)) ?? type.OriginalDefinition; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, property.ContainingType.OriginalDefinition))
                return current.GetMembers(property.Name).OfType<IPropertySymbol>().FirstOrDefault(p => !p.IsIndexer) ?? property;
        }
        return property;
    }

    /// <summary>Whether the property's type is a type parameter of <paramref name="type"/> that stands for a type with a null.</summary>
    private static bool IsNullableArgument(IPropertySymbol property, INamedTypeSymbol type)
        => property.Type is ITypeParameterSymbol parameter
           && SymbolEqualityComparer.Default.Equals(parameter.ContainingSymbol, type.OriginalDefinition)
           && NullabilityAnalyzer.IsNullable(type.TypeArguments[parameter.Ordinal]);

    /// <summary>
    /// The name model binding reads a parameter or a property under when an attribute gives it
    /// one (<c>[FromQuery(Name = …)]</c> and the like, <c>[Bind(Prefix = …)]</c>), or null. For
    /// a query object that is the prefix of its members' keys.
    /// </summary>
    public static string? ExplicitName(ISymbol symbol) => ExplicitName(symbol, inForm: false);

    /// <inheritdoc cref="ExplicitName(ISymbol)"/>
    /// <param name="symbol">The parameter or the property.</param>
    /// <param name="inForm">
    /// Whether it is read from a form, where <c>[FromForm(Name = …)]</c> names it as well
    /// (#294, <c>NestedMemberBindingTests</c>).
    /// </param>
    public static string? ExplicitName(ISymbol symbol, bool inForm)
        => GivenNames(symbol, inForm).FirstOrDefault(n => !string.IsNullOrEmpty(n));

    /// <summary>
    /// The prefix a parameter's attributes give it, also an empty one: model binding then reads
    /// the object without a prefix, and never falls back to the parameter's name (#294,
    /// <c>NestedMemberBindingTests</c>). Null where no attribute gives a name.
    /// </summary>
    public static string? ExplicitPrefix(IParameterSymbol parameter, bool inForm)
        => GivenNames(parameter, inForm).FirstOrDefault(n => n is not null);

    private static IEnumerable<string?> GivenNames(ISymbol symbol, bool inForm)
        => InheritedAttributes.Of(symbol)
            .Select(a => a.AttributeClass?.ToDisplayString() is not { } name ? null
                : NameAttributes.Contains(name) || (inForm && name == FromFormAttribute) ? a.NamedArguments.FirstOrDefault(n => n.Key == "Name").Value.Value as string
                : name == BindAttribute ? a.NamedArguments.FirstOrDefault(n => n.Key == "Prefix").Value.Value as string
                : null);

    /// <summary>
    /// The members <c>[Bind("A", "B")]</c> on a parameter or a type lets the binder set, by
    /// property name; null without such a list. A name may be several, separated by commas.
    /// </summary>
    private static IReadOnlySet<string>? BoundMembers(ISymbol symbol)
    {
        var attributes = symbol is IParameterSymbol ? InheritedAttributes.Of(symbol) : symbol.GetAttributes();
        var names = attributes
            .Where(a => a.AttributeClass?.ToDisplayString() == BindAttribute)
            .SelectMany(a => a.ConstructorArguments)
            .SelectMany(argument => argument.Kind == TypedConstantKind.Array ? argument.Values.Select(v => v.Value) : [argument.Value])
            .OfType<string>()
            .SelectMany(name => name.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .ToHashSet(StringComparer.Ordinal);
        return names.Count == 0 ? null : names;
    }
}
