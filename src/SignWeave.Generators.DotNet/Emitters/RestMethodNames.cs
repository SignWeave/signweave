using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// The names a generated REST method introduces next to the action's own parameters: the
/// parameters it adds (request body, form, cancellation token) and its locals.
/// </summary>
/// <remarks>
/// Each has a preferred name and steps aside for an action parameter of that name
/// (<c>query</c> becomes <c>__query</c>), which would otherwise be declared twice (CS0100,
/// CS0136) or used before its declaration (CS0841). A method without such a parameter is
/// generated exactly as before (#159).
/// </remarks>
internal sealed class RestMethodNames
{
    private readonly HashSet<string> _taken;
    private readonly Dictionary<string, string> _segments = new(StringComparer.Ordinal);

    /// <param name="op">The operation the method is generated for.</param>
    /// <param name="className">The client class the method is a member of.</param>
    public RestMethodNames(RestOperation op, string className)
    {
        // Only the parameters of the generated method: a cookie parameter is not one.
        _taken = new HashSet<string>(
            op.Parameters.Where(p => p.Location is RestParameterLocation.Path or RestParameterLocation.Query or RestParameterLocation.Header).Select(p => p.Name),
            StringComparer.Ordinal);

        // A field needs no other name: a parameter that hides it is bypassed with "this.".
        Http = _taken.Contains("_http") ? "this._http" : "_http";
        Json = _taken.Contains("_json") ? "this._json" : "_json";

        // Nor does a static method of the class: it is reached through the class.
        string Static(string method) => _taken.Contains(method) ? className + "." + method : method;
        PathSegment = Static(PathSegmentMethod);
        PathPart = Static(PathPartMethod);
        PathRest = Static(PathRestMethod);
        AddHeader = Static(AddHeaderMethod);
        HeaderElement = Static(HeaderElementMethod);

        // The parameters first: they are in the signature, so they get the plainer names.
        Body = Take("body");
        Form = Take("form");
        CancellationToken = Take("ct");

        Path = Take("path");
        Query = Take("query");
        Url = Take("url");
        Request = Take("request");
        Response = Take("response");
        Content = Take("content");
        Stream = Take("stream");
        Value = Take("__value");
        ResponseText = Take("__body");
        Item = Take("__item");
        Index = Take("__index");
        Entry = Take("__entry");
        Key = Take("__key");
        SegmentPart = Take("__s");
        HeaderValues = Take("__header");
        Owned = Take("__owned");
    }

    /// <summary>
    /// The local that disposes the response once the method has not handed it out: after the
    /// checks of the arms that hand it out (a file, a body nobody declares, #267).
    /// </summary>
    public string Owned { get; }

    /// <summary>The position of a dictionary's entry in its indexed pairs (#290).</summary>
    public string Index { get; }

    /// <summary>A dictionary's entry (#290).</summary>
    public string Entry { get; }

    /// <summary>The text of a dictionary entry's key, which must not be empty (#290).</summary>
    public string Key { get; }

    /// <summary>The names of the client class's checks on path values (ADR 0030).</summary>
    public const string PathSegmentMethod = "PathSegment", PathPartMethod = "PathPart", PathRestMethod = "PathRest";

    /// <summary>The names of the client class's helpers for header parameters (#240).</summary>
    public const string AddHeaderMethod = "AddHeader", HeaderElementMethod = "HeaderElement";

    /// <summary>Sets a header of the request from a header parameter's value.</summary>
    public string AddHeader { get; }

    /// <summary>One element of a header value that is a collection.</summary>
    public string HeaderElement { get; }

    /// <summary>The list of a collection's elements as they stand in the header.</summary>
    public string HeaderValues { get; }

    /// <summary>The <c>HttpClient</c> field.</summary>
    public string Http { get; }

    /// <summary>The check of a path value that is a whole segment.</summary>
    public string PathSegment { get; }

    /// <summary>The check of a path value that is part of a segment.</summary>
    public string PathPart { get; }

    /// <summary>The check of a catch-all value.</summary>
    public string PathRest { get; }

    /// <summary>The <c>JsonSerializerOptions</c> field.</summary>
    public string Json { get; }

    /// <summary>The request body parameter.</summary>
    public string Body { get; }

    /// <summary>The form parameter.</summary>
    public string Form { get; }

    public string CancellationToken { get; }

    /// <summary>The request path, without the query.</summary>
    public string Path { get; }

    /// <summary>The list of <c>name=value</c> pairs.</summary>
    public string Query { get; }

    /// <summary>The path with the query.</summary>
    public string Url { get; }

    public string Request { get; }

    public string Response { get; }

    /// <summary>The request content.</summary>
    public string Content { get; }

    /// <summary>The response body as a stream.</summary>
    public string Stream { get; }

    /// <summary>The success body read from <see cref="Stream"/> (#297).</summary>
    public string Value { get; }

    /// <summary>The response body as text.</summary>
    public string ResponseText { get; }

    /// <summary>The loop variable over a collection.</summary>
    public string Item { get; }

    /// <summary>The lambda parameter over the segments of a catch-all value.</summary>
    public string SegmentPart { get; }

    /// <summary>The local that holds a path parameter's encoded segment.</summary>
    public string Segment(RestParameter parameter)
    {
        if (!_segments.TryGetValue(parameter.Name, out var name))
            _segments[parameter.Name] = name = Take("__seg_" + parameter.Name);
        return name;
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
