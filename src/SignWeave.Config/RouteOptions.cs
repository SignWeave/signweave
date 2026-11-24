namespace SignWeave.Config;

/// <summary>
/// ASP.NET route-level options that affect how SignWeave resolves route tokens
/// and formats generated path literals.
/// </summary>
public sealed record RouteOptions
{
    /// <summary>
    /// When <see langword="true"/>, the controller segment substituted for the
    /// <c>[controller]</c> route token is lowercased, matching ASP.NET's
    /// <c>RouteOptions.LowercaseUrls = true</c> behaviour.
    /// Defaults to <see langword="false"/> (ASP.NET's default).
    /// </summary>
    public bool LowercaseUrls { get; init; }

    /// <summary>
    /// Mirrors <c>MvcOptions.SuppressAsyncSuffixInActionNames</c>: when <see langword="true"/>,
    /// the action name that replaces the <c>[action]</c> route token is the method's name
    /// without a trailing <c>Async</c> (<c>GetAsync</c> is <c>Get</c>). Defaults to
    /// <see langword="true"/>, as in ASP.NET Core; set it to <see langword="false"/> for a
    /// backend that turns the option off.
    /// </summary>
    public bool SuppressAsyncSuffixInActionNames { get; init; } = true;
}
