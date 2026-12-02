using Scriban;

namespace SignWeave.Templating;

/// <summary>
/// The one place a generator creates the Scriban context it renders a template with (#299).
/// Scriban's defaults are limits for templates of unknown origin; ours are part of the generator
/// and render the backend's model, whose size has no such bound.
/// </summary>
internal static class TemplateContexts
{
    /// <summary>
    /// A context without the limits that would cut or fail large output:
    /// <list type="bullet">
    ///   <item><c>LimitToString</c> (1,048,576 characters by default) cuts a value, and the whole
    ///   output, at that length and appends "...", without an error. 0 turns it off (Scriban
    ///   checks <c>LimitToString &gt; 0</c>).</item>
    ///   <item><c>LoopLimit</c> (1,000 by default) throws when a loop of a template runs more
    ///   often, e.g. over more than 1,000 controllers. 0 turns it off.</item>
    /// </list>
    /// The other limits stay: <c>RecursiveLimit</c> (no template calls itself) and
    /// <c>ObjectRecursionLimit</c> (no template writes a nested object).
    /// </summary>
    public static TemplateContext Create() => new() { LimitToString = 0, LoopLimit = 0 };
}
