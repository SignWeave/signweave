using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The names inside a generated REST method: the action's parameters, and what the method
/// declares itself (#162).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>An action's parameter is a parameter of the method, or a member of its params object
///   (<see cref="ParamsObjects.IsMember"/>, ADR 0044). A member has the parameter's name whatever
///   it is, and takes no name from the method.</item>
///   <item>A name of the method's own steps aside for a parameter of the method that has it
///   (<c>response</c> becomes <c>__response</c>, <c>params</c> becomes <c>__params</c>), as in
///   the .NET client. A method without such a parameter has the plain names.</item>
///   <item>A parameter keeps its name, unless TypeScript reserves the word or the name would
///   hide a global or an import the method calls. Then it gets a trailing underscore. Callers
///   pass these arguments by position, so nothing changes for them.</item>
/// </list>
/// </remarks>
internal sealed class RestMethodNames
{
    /// <summary>The name of the adapter parameter of the factory a method closes over.</summary>
    public const string FactoryAdapter = "adapter";

    private static readonly HashSet<string> Unusable = new(TsSyntax.ReservedWords, StringComparer.Ordinal)
    {
        // Not allowed as a parameter of a strict function.
        "arguments", "eval",
        // Globals and imports a method calls; a parameter of the same name would hide them.
        "String", "JSON", "FormData", "undefined", "fileResponse", "hasPathValue", "isSuccessStatus", "pathPart", "pathRest", "pathSegment",
        "jsonBody", "readUnexpected", "requestHeader", "responseText", "stringBody", "stringBodyOrNull", "tryReadJson", "tryReadString",
    };

    private readonly HashSet<string> _taken = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _parameters = new(StringComparer.Ordinal);

    /// <param name="op">The operation the method is generated for.</param>
    /// <param name="adapter">
    /// The name the adapter has inside this method: <see cref="FactoryAdapter"/>, or the alias
    /// the factory declares when a parameter of the method hides it.
    /// </param>
    public RestMethodNames(RestOperation op, string adapter = FactoryAdapter)
    {
        foreach (var p in OfItsOwn(op))
            _parameters[p.Name] = TakeParameter(p.Name);

        Adapter = adapter;
        _taken.Add(adapter);

        // The parameters the method adds first: they are in the signature.
        Body = Take("body");
        Form = Take("form");
        Params = Take("params");
        Options = Take("options");

        Response = Take("response");
        FormData = Take("__form");
        FormValue = Take("__value");
        HasFormParts = Take("__hasParts");
        Text = Take("__text");
        ErrorBody = Take("__body");
    }

    public string Adapter { get; }

    /// <summary>The request body parameter.</summary>
    public string Body { get; }

    /// <summary>The form parameter.</summary>
    public string Form { get; }

    /// <summary>The object of the plain query values and the header values (ADR 0044).</summary>
    public string Params { get; }

    /// <summary>The per-call options, the last parameter of every method (ADR 0034).</summary>
    public string Options { get; }

    public string Response { get; }

    /// <summary>Whether the <c>FormData</c> of an object's members has a part (#230).</summary>
    public string HasFormParts { get; }

    /// <summary>The <c>FormData</c> built from the form parameter.</summary>
    public string FormData { get; }

    /// <summary>The loop variable over a collection of form values.</summary>
    public string FormValue { get; }

    /// <summary>The response body as text.</summary>
    public string Text { get; }

    /// <summary>The parsed body of an error arm.</summary>
    public string ErrorBody { get; }

    /// <summary>The identifier of an action parameter that is a parameter of the method.</summary>
    public string Parameter(RestParameter parameter) => _parameters[parameter.Name];

    /// <summary>
    /// The expression for an action parameter's value: the parameter, or the member of the params
    /// object. The object is read through an optional chain also where the type demands it: at
    /// run time the declared types guarantee nothing, as for a query object (ADR 0031).
    /// </summary>
    public string Value(RestParameter parameter)
        => ParamsObjects.IsMember(parameter) ? Params + TsSyntax.OptionalAccess(parameter.Name) : Parameter(parameter);

    /// <summary>The same value behind a check that it is there, which has shown that the object is.</summary>
    public string CheckedValue(RestParameter parameter)
        => ParamsObjects.IsMember(parameter) ? Params + TsSyntax.Access(parameter.Name) : Parameter(parameter);

    /// <summary>
    /// The name of the request body among the names of the action's parameters, for the one object
    /// that has them all (the Variables types and the keys of <c>queries.ts</c>, ADR 0041): there
    /// <c>body</c> steps aside for a parameter of any kind that has the name.
    /// </summary>
    public static string BodyMember(RestOperation op) => MemberBeside(op, "body");

    /// <summary>The same for the form.</summary>
    public static string FormMember(RestOperation op) => MemberBeside(op, "form");

    private static string MemberBeside(RestOperation op, string preferred)
    {
        var name = preferred;
        for (var prefix = "__"; InClient(op).Any(p => p.Name == name); prefix += "_")
            name = prefix + preferred;
        return name;
    }

    /// <summary>
    /// The alias a factory needs for its adapter, or null when no method of the resource has a
    /// parameter that hides it.
    /// </summary>
    public static string? AdapterAlias(RestResource resource)
    {
        var parameters = resource.Operations.SelectMany(OfItsOwn).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (!parameters.Contains(FactoryAdapter))
            return null;

        var alias = "__" + FactoryAdapter;
        while (parameters.Contains(alias))
            alias = "_" + alias;
        return alias;
    }

    /// <summary>Whether a parameter of the method hides the factory's adapter.</summary>
    public static bool HidesAdapter(RestOperation op) => OfItsOwn(op).Any(p => p.Name == FactoryAdapter);

    /// <summary>The action's parameters a caller of the generated method gives a value for: all but a cookie's.</summary>
    private static IEnumerable<RestParameter> InClient(RestOperation op)
        => op.Parameters.Where(p => p.Location is RestParameterLocation.Path or RestParameterLocation.Query or RestParameterLocation.Header);

    /// <summary>
    /// The action's parameters that are parameters of the generated method: the route values and
    /// the objects sent member by member. The name of any other is free.
    /// </summary>
    private static IEnumerable<RestParameter> OfItsOwn(RestOperation op) => InClient(op).Where(p => !ParamsObjects.IsMember(p));

    private string TakeParameter(string name)
    {
        // A lookup of enum member names is a constant of the module the method reads (#163).
        var identifier = Unusable.Contains(name) || EnumMemberLookups.IsLookupName(name) ? name + "_" : name;
        while (!_taken.Add(identifier))
            identifier += "_";
        return identifier;
    }

    private string Take(string preferred)
    {
        var name = preferred;
        if (!_taken.Add(name))
        {
            name = preferred.StartsWith('_') ? "_" + preferred : "__" + preferred;
            while (!_taken.Add(name))
                name = "_" + name;
        }
        return name;
    }
}
