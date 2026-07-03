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
}
