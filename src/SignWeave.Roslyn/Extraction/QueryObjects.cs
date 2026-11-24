using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>A member of a query object that is left out of the request, and why.</summary>
internal sealed record OmittedQueryMember(string Path, string Reason);

/// <summary>
/// A query object as it was read: its members with keys that have no prefix yet, the explicit
/// name of its parameter, and the members a flat query cannot carry.
/// </summary>
internal sealed record QueryObject(string? ExplicitName, IReadOnlyList<RestQueryMember> Members, IReadOnlyList<OmittedQueryMember> Omitted);

/// <summary>
/// Reads an object an action binds from the query with <c>[FromQuery]</c> (#29, ADR 0031): the
/// members the client sends, under the keys ASP.NET Core's model binding reads them from.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>A key is the property's name, or the explicit name on it (<c>[FromQuery(Name = …)]</c>,
///   <c>[BindProperty(Name = …)]</c>, <c>[ModelBinder(Name = …)]</c>). Model binding does not
///   know the JSON naming policy or <c>[JsonPropertyName]</c>.</item>
///   <item>A member is listed when the binder reads it and the client's type has it: a value or
///   an array needs a public setter (<c>init</c> counts); a collection or an object is filled in
///   place and needs none.</item>
///   <item>A collection of objects, a dictionary and a type without a known text are left out
///   and reported: a flat query cannot carry them.</item>
/// </list>
/// </remarks>
internal static class QueryObjects
{
    private const string FromQueryAttribute = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string BindNeverAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindNeverAttribute";
    private const string TypeConverterAttribute = "System.ComponentModel.TypeConverterAttribute";

    private static readonly HashSet<string> NameAttributes =
    [
        FromQueryAttribute,
        "Microsoft.AspNetCore.Mvc.ModelBinderAttribute",
        "Microsoft.AspNetCore.Mvc.BindPropertyAttribute",
    ];

    /// <summary>
    /// The query object <paramref name="parameter"/> binds, or null when it is not one: it has
    /// no <c>[FromQuery]</c>, or its type is not an object the client has a type for.
    /// </summary>
    public static QueryObject? Read(IParameterSymbol parameter, TypeRegistry registry)
    {
        if (!parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == FromQueryAttribute)
            || ObjectType(parameter.Type, registry) is not { } type)
        {
            return null;
        }

        var omitted = new List<OmittedQueryMember>();
        var members = Members(type, registry, keyPrefix: "", path: parameter.Name, [type], omitted);
        return new QueryObject(ExplicitName(parameter), members, omitted);
    }

    /// <summary>
    /// The key model binding reads a parameter from: its explicit name, else its own. For a
    /// query object that is the prefix of its members' keys.
    /// </summary>
    public static string BinderName(IParameterSymbol parameter) => ExplicitName(parameter) ?? parameter.Name;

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
    ///   <item>One of its keys is also a key of another query object or a plain query
    ///   parameter, or is under one. Both objects get their prefix, so that neither reads the
    ///   other's keys.</item>
    ///   <item>A key, its own or another parameter's, is the parameter's name or is under it.</item>
    /// </list>
    /// Keys are compared without regard to case, as the binder compares them.
    /// </remarks>
    public static IReadOnlyList<string?> Prefixes(IReadOnlyList<(string Name, string BinderName, QueryObject? Object)> parameters)
    {
        // What each parameter claims of the query: a plain parameter its key, an object with an
        // explicit name that name, any other object its keys and its own name, which the binder
        // takes for its prefix as soon as a key is under it.
        var claims = parameters
            .Select(p => p.Object switch
            {
                null => (IReadOnlyList<string>)[p.BinderName],
                { ExplicitName: not null } => [p.BinderName],
                { } queryObject => [.. Leaves(queryObject.Members), p.Name],
            })
            .ToList();

        var prefixes = new List<string?>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var (name, binderName, queryObject) = parameters[i];
            if (queryObject is null)
            {
                prefixes.Add(null);
                continue;
            }

            var own = Leaves(queryObject.Members).ToList();
            var needed = queryObject.ExplicitName is not null
                || own.Any(key => IsUnder(key, name))
                || claims.Where((_, other) => other != i).SelectMany(c => c).Any(theirs => claims[i].Any(mine => IsUnder(mine, theirs) || IsUnder(theirs, mine)));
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

    private static IEnumerable<string> Leaves(IReadOnlyList<RestQueryMember> members)
        => members.SelectMany(m => m.Members is { } nested ? Leaves(nested) : [m.Key]);

    private static List<RestQueryMember> Members(
        INamedTypeSymbol type, TypeRegistry registry, string keyPrefix, string path, IReadOnlyList<INamedTypeSymbol> around, List<OmittedQueryMember> omitted)
    {
        // The client's type has the fields of the record and of its bases. A property that is
        // not one of them ([JsonIgnore], extension data) cannot be passed, so it is not sent.
        var fields = FieldNames(type, registry);

        // Base-most first, as the binder's metadata lists them.
        var chain = new List<INamedTypeSymbol>();
        for (var current = type; current is { SpecialType: not SpecialType.System_Object and not SpecialType.System_ValueType }; current = current.BaseType)
            chain.Insert(0, current);

        var members = new List<RestQueryMember>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in chain.SelectMany(t => t.GetMembers().OfType<IPropertySymbol>()))
        {
            if (property.IsStatic || property.IsIndexer || property.DeclaredAccessibility != Accessibility.Public || property.GetMethod is null)
                continue;
            if (!fields.Contains(property.Name) || !seen.Add(property.Name))
                continue;
            if (property.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == BindNeverAttribute))
                continue;

            var hasSetter = property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
            // A positional record's parameter carries the binding attributes of its property.
            var name = ExplicitName(property)
                ?? (NullabilityAnalyzer.FindPositionalRecordParameter(property, property.ContainingType) is { } positional ? ExplicitName(positional) : null)
                ?? property.Name;
            var key = keyPrefix + name;
            var memberPath = path + "." + property.Name;
            var typeRef = TypeRefBuilder.Build(property.Type, registry);
            var nullable = NullabilityAnalyzer.IsNullable(property);

            if (IsValue(typeRef, registry))
            {
                // The binder sets a value through the setter, and never without one.
                if (hasSetter)
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = typeRef, IsNullable = nullable });
            }
            else if (ElementOf(typeRef) is { } element && IsValue(element, registry))
            {
                // One key=value pair per element. Without a setter the binder adds to the
                // collection it finds, which it cannot do with an array.
                if (hasSetter || typeRef is not ArrayTypeRef)
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = typeRef, IsNullable = nullable });
            }
            else if (ObjectType(property.Type, registry) is { } nested)
            {
                // Dot notation. Without a setter the binder sets the members of the object it finds.
                if (around.Contains(nested, SymbolEqualityComparer.Default))
                {
                    omitted.Add(new OmittedQueryMember(memberPath, "is an object that contains itself, which has no end in a flat query"));
                    continue;
                }

                var nestedMembers = Members(nested, registry, key + ".", memberPath, [.. around, nested], omitted);
                if (nestedMembers.Count > 0)
                    members.Add(new RestQueryMember { Field = property.Name, Key = key, Type = typeRef, IsNullable = nullable, Members = nestedMembers });
            }
            else
            {
                omitted.Add(new OmittedQueryMember(memberPath, typeRef switch
                {
                    MapTypeRef => "is a dictionary, which a flat query can't carry",
                    ListTypeRef or ArrayTypeRef => "is a collection of objects, which a flat query can't carry",
                    _ => "has a type without a known text",
                }));
            }
        }

        return members;
    }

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
        ArrayTypeRef { Element: PrimitiveRef { Kind: PrimitiveKind.Byte }, ElementNullable: false } => true,
        NamedTypeRef named => registry.DefinitionFor(named.Target) is EnumType,
        _ => false,
    };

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

    /// <summary>The name from <c>[FromQuery(Name = …)]</c> and the like, or null.</summary>
    private static string? ExplicitName(ISymbol symbol)
        => symbol.GetAttributes()
            .Where(a => a.AttributeClass is { } c && NameAttributes.Contains(c.ToDisplayString()))
            .Select(a => a.NamedArguments.FirstOrDefault(n => n.Key == "Name").Value.Value as string)
            .FirstOrDefault(n => !string.IsNullOrEmpty(n));
}
