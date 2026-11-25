using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// The names inside a generated REST method: the action's parameters, and what the method
/// declares itself (#162).
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>A name of the method's own steps aside for a parameter of that name
///   (<c>response</c> becomes <c>__response</c>), as in the .NET client. A method without such
///   a parameter is generated exactly as before.</item>
///   <item>A parameter keeps its name, unless TypeScript reserves the word or the name would
///   hide a global or an import the method calls. Then it gets a trailing underscore. Callers
///   pass arguments by position, so nothing changes for them, and the query key stays.</item>
/// </list>
/// </remarks>
internal sealed class RestMethodNames
{
    /// <summary>The name of the adapter parameter of the factory a method closes over.</summary>
    public const string FactoryAdapter = "adapter";

    private static readonly HashSet<string> Unusable = new(StringComparer.Ordinal)
    {
        // Reserved words, including those of strict mode, which a module is in.
        "break", "case", "catch", "class", "const", "continue", "debugger", "default", "delete", "do", "else", "enum",
        "export", "extends", "false", "finally", "for", "function", "if", "import", "in", "instanceof", "new", "null",
        "return", "super", "switch", "this", "throw", "true", "try", "typeof", "var", "void", "while", "with",
        "implements", "interface", "let", "package", "private", "protected", "public", "static", "yield",
        // Not allowed as a parameter of a strict or async function.
        "await", "arguments", "eval",
        // Globals and imports a method calls; a parameter of the same name would hide them.
        "String", "JSON", "FormData", "undefined", "ApiError", "fileResponse", "hasPathValue", "pathPart", "pathRest", "pathSegment",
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
        foreach (var p in InSignature(op))
            _parameters[p.Name] = TakeParameter(p.Name);

        Adapter = adapter;
        _taken.Add(adapter);

        // The parameters the method adds first: they are in the signature.
        Body = Take("body");
        Form = Take("form");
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

    /// <summary>The identifier of an action parameter in the method.</summary>
    public string Parameter(RestParameter parameter) => _parameters[parameter.Name];

    /// <summary>
    /// The alias a factory needs for its adapter, or null when no method of the resource has a
    /// parameter that hides it.
    /// </summary>
    public static string? AdapterAlias(RestResource resource)
    {
        var parameters = resource.Operations.SelectMany(InSignature).Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        if (!parameters.Contains(FactoryAdapter))
            return null;

        var alias = "__" + FactoryAdapter;
        while (parameters.Contains(alias))
            alias = "_" + alias;
        return alias;
    }

    /// <summary>Whether a parameter of the method hides the factory's adapter.</summary>
    public static bool HidesAdapter(RestOperation op) => InSignature(op).Any(p => p.Name == FactoryAdapter);

    /// <summary>
    /// The action's parameters that are parameters of the generated method. A cookie parameter
    /// is not one, so its name is free.
    /// </summary>
    private static IEnumerable<RestParameter> InSignature(RestOperation op)
        => op.Parameters.Where(p => p.Location is RestParameterLocation.Path or RestParameterLocation.Query or RestParameterLocation.Header);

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
