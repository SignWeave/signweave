namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// What a client can do with a request header by its name (#240): whether the name is one at
/// all, whether the client's HTTP stack writes the header itself, and whether a browser lets a
/// page set it.
/// </summary>
internal static class ForbiddenHeaders
{
    /// <summary>
    /// The headers <c>fetch</c> writes itself for the request it is given, in a browser and in
    /// Node.js: the content type and length of the body, and what belongs to the connection. A
    /// browser drops a value for them; Node.js replaces it (<c>Host</c>, <c>Connection</c>) or
    /// fails the request (<c>Content-Length</c>, <c>Transfer-Encoding</c>, <c>Keep-Alive</c>,
    /// <c>Upgrade</c>, <c>Expect</c>). The generated method sets <c>Content-Type</c> for its body.
    /// </summary>
    private static readonly HashSet<string> SetByFetch = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Host", "Transfer-Encoding", "Connection", "Keep-Alive", "Upgrade", "Expect",
    };

    /// <summary>
    /// The headers <c>HttpClient</c> does not take on a request: the content headers, which are
    /// the body's (<c>HttpRequestMessage.Headers.TryAddWithoutValidation</c> refuses them), and
    /// the framing of the request. Established over a socket (<c>HeaderOnTheWireTests</c>).
    /// </summary>
    private static readonly HashSet<string> SetByHttpClient = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Content-Encoding", "Content-Language", "Content-Location", "Content-MD5", "Content-Range",
        "Content-Disposition", "Allow", "Expires", "Last-Modified", "Transfer-Encoding",
    };

    /// <summary>
    /// The forbidden request-header names of the Fetch standard that a script outside a browser
    /// can still set: <c>fetch</c> and <c>XMLHttpRequest</c> in a browser drop a value for one
    /// of them without an error and send the browser's own, or none. The three method-override
    /// headers are forbidden only for some values and are not listed.
    /// </summary>
    private static readonly HashSet<string> DroppedByBrowsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Accept-Charset", "Accept-Encoding", "Access-Control-Request-Headers", "Access-Control-Request-Method",
        "Cookie", "Cookie2", "Date", "DNT", "Origin", "Referer", "Set-Cookie", "TE", "Trailer", "Via",
    };

    /// <summary>Whether <paramref name="name"/> is a header name: a token of RFC 9110, letters, digits and <c>!#$%&amp;'*+-.^_`|~</c>.</summary>
    public static bool IsName(string name)
        => name.Length > 0 && name.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') || "!#$%&'*+-.^_`|~".Contains(c));

    /// <summary>Whether the HTTP stack of a client for <paramref name="adapter"/> writes the header itself for the request it builds.</summary>
    public static bool IsSetByClient(string name, string adapter)
        => (adapter == SignWeave.Config.Adapters.DotNet ? SetByHttpClient : SetByFetch).Contains(name);

    /// <summary>Whether a browser drops a value a page sets for the header <paramref name="name"/>.</summary>
    public static bool Contains(string name)
        => DroppedByBrowsers.Contains(name)
           || name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)
           || name.StartsWith("Sec-", StringComparison.OrdinalIgnoreCase);
}
