using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet;

internal static class Naming
{
    /// <summary>
    /// Reduces a fully-qualified <see cref="TypeId"/> to its simple C# name (no namespace,
    /// containing types, generic arity or <c>:union</c> suffix). Only the fallback for ids
    /// without a definition — emitters go through <see cref="TypeNameResolver"/>, which
    /// honours a type-level <c>[ClientRename]</c>.
    /// </summary>
    public static string TypeIdToCsName(TypeId id)
    {
        var value = id.Value;
        if (value.EndsWith(":union", StringComparison.Ordinal))
            value = value[..^":union".Length];

        var genericIdx = value.IndexOf('<', StringComparison.Ordinal);
        if (genericIdx >= 0)
            value = value[..genericIdx];

        var dotIdx = value.LastIndexOf('.');
        return dotIdx >= 0 ? value[(dotIdx + 1)..] : value;
    }

    /// <summary>
    /// The prefix for the façade, options and DI-extension names: the configured
    /// <see cref="GeneratorOptions.ClientName"/> (validated at config load), otherwise the
    /// sanitized source project name.
    /// </summary>
    /// <remarks>
    /// The façade's file declares <see cref="FacadeTypes"/> and uses the clients of the
    /// controllers and hubs (<see cref="ClientTypes"/>). Where one of the façade's names is
    /// already a client's, the façade's type hides the client's there, and the client did not
    /// compile (CS1729, CS0144, CS0029, CS1503). Examples: <c>ShopController</c> in a project
    /// <c>Shop</c> is <c>ShopClient</c>; <c>IShopController</c> is <c>IShopClient</c>, the
    /// façade's interface; in a project <c>IShop</c>, the façade <c>IShopClient</c> is the
    /// interface of <c>ShopController</c>'s client; a hub <c>ChatHub</c> in a project
    /// <c>ChatHub</c> is <c>ChatHubClient</c>. So <c>Api</c> is appended to the root until no name
    /// is shared (#313): <c>ShopApiClient</c>. The TypeScript family's entry point has the same
    /// rule (ADR 0037). Names are compared with their case: C# tells <c>shopClient</c> from
    /// <c>ShopClient</c>, and no two generated .NET files differ in case only.
    /// </remarks>
    public static string ClientPrefix(Model model, GeneratorOptions options)
    {
        var root = options.ClientName ?? SanitizeIdentifier(model.Header.SourceProjectName);
        var clients = ClientTypes(model).ToHashSet(StringComparer.Ordinal);
        while (FacadeTypes(root).Any(clients.Contains))
            root += "Api";
        return root;
    }

    /// <summary>
    /// The façade's names that a client's name can be: <c>&lt;Root&gt;Client</c> and its
    /// interface. The façade also declares <c>&lt;Root&gt;RestClients</c>,
    /// <c>&lt;Root&gt;HubClients</c>, <c>&lt;Root&gt;ClientOptions</c> and
    /// <c>&lt;Root&gt;ClientServiceCollectionExtensions</c>, but no client has these names: every
    /// client's name ends in <c>Client</c>.
    /// </summary>
    public static IEnumerable<string> FacadeTypes(string root) => [$"{root}Client", $"I{root}Client"];

    /// <summary>The client types of the controllers (<c>Rest</c>) and the hubs (<c>Hubs</c>), with their interfaces.</summary>
    public static IEnumerable<string> ClientTypes(Model model)
        => model.Rest.SelectMany(r => new[] { $"{r.Name}Client", $"I{r.Name}Client" })
            .Concat(model.Hubs.SelectMany(h => new[] { $"{h.Name}HubClient", $"I{h.Name}HubClient" }));

    /// <summary>
    /// Sanitizes an arbitrary string (typically <c>Model.Header.SourceProjectName</c>, which is
    /// derived from the backend project's file name and may contain <c>.</c> or other characters
    /// that are legal in a project file name but not in a bare C# identifier) into a valid,
    /// non-reserved C# identifier suitable for use as a type/method-name prefix.
    ///
    /// Invalid characters (anything that isn't a letter, digit, or underscore — including `.`)
    /// are dropped rather than replaced, so <c>"MyCompany.Core"</c> becomes <c>"MyCompanyCore"</c>, not
    /// <c>"MyCompany_Core"</c>. A leading digit is prefixed with `_` since C# identifiers can't start
    /// with one. An empty or all-invalid-characters input falls back to `_`.
    ///
    /// Deliberately independent of the `RootNamespace` fallback (`DotNetTargetOptions.DefaultRootNamespace`):
    /// that value governs `namespace X;` declarations, where dotted names are valid C# and
    /// should be preserved as-is.
    /// </summary>
    public static string SanitizeIdentifier(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
                sb.Append(ch);
        }

        if (sb.Length == 0)
            return "_";

        if (char.IsDigit(sb[0]))
            sb.Insert(0, '_');

        return sb.ToString();
    }
}
