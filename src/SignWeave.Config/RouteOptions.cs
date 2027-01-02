namespace SignWeave.Config;

/// <summary>
/// ASP.NET route-level options that affect how SignWeave resolves route tokens
/// and formats generated path literals.
/// </summary>
public sealed record RouteOptions
{
    /// <summary>
    /// Mirrors ASP.NET Core's <c>RouteOptions.LowercaseUrls</c>: when <see langword="true"/>, the
    /// literal text of every path is lower-cased, a route token's value included; the names of
    /// placeholders stay as written. <see langword="null"/> when the key is not set: the value
    /// is then read from the backend's source where it is set literally, and is
    /// <see langword="false"/> (ASP.NET Core's default) otherwise (#361).
    /// </summary>
    public bool? LowercaseUrls { get; init; }

    /// <summary>
    /// Mirrors <c>MvcOptions.SuppressAsyncSuffixInActionNames</c>: when <see langword="true"/>,
    /// the action name that replaces the <c>[action]</c> route token is the method's name
    /// without a trailing <c>Async</c> (<c>GetAsync</c> is <c>Get</c>). <see langword="null"/> when
    /// the key is not set: the value is then read from the backend's source, and is
    /// <see langword="true"/> (ASP.NET Core's default) where the source does not set it (#380).
    /// </summary>
    public bool? SuppressAsyncSuffixInActionNames { get; init; }
}
