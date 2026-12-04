using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// The names of the TypeScript family's entry point (#88, ADR 0037): <c>create&lt;Root&gt;Client</c>
/// in <c>client.ts</c>, and the Vue and React wrappers named after it.
/// </summary>
internal static class ClientEntry
{
    /// <summary>The file of the entry point.</summary>
    public const string File = "client.ts";

    /// <summary>Whether the model has anything the entry point hands out.</summary>
    public static bool Has(Model model) => model.Rest.Count > 0 || model.Hubs.Count > 0;

    /// <summary>
    /// The root of the entry point's names: the backend project's name as an identifier, as the
    /// .NET façade has it (<c>SampleBackend</c>: <c>createSampleBackendClient</c>). Where a REST
    /// client or a hub client already has a name the entry point would take
    /// (<c>create&lt;Root&gt;Client</c>, <c>use&lt;Root&gt;Client</c>, the file of a composable or a
    /// hook), <c>Api</c> is appended until none has: a backend <c>Orders</c> with an
    /// <c>OrdersController</c> gets <c>createOrdersApiClient</c>. Names are compared without their
    /// case (#313): the names become file names (<c>composables/use&lt;Root&gt;Client.ts</c>), and
    /// on a file system that ignores case, <c>useMyshopClient.ts</c> of a project <c>my-shop</c>
    /// and <c>useMyShopClient.ts</c> of a <c>MyShopController</c> are one file. That project gets
    /// <c>createMyshopApiClient</c>.
    /// </summary>
    public static string RootName(Model model)
    {
        var root = Identifier(model.Header.SourceProjectName);
        while (model.Rest.Any(r => string.Equals(r.Name, root, StringComparison.OrdinalIgnoreCase))
            || model.Hubs.Any(h => string.Equals(h.Name + "Hub", root, StringComparison.OrdinalIgnoreCase)))
        {
            root += "Api";
        }
        return root;
    }

    /// <summary>The name of a REST client or a hub in the entry point's groups: <c>rest.orders</c>, <c>hubs.orderTracking</c>.</summary>
    public static string MemberName(string name)
        => string.IsNullOrEmpty(name) ? name : char.ToLowerInvariant(name[0]) + name[1..];

    /// <summary>
    /// A project name as an identifier: what is no letter, digit or <c>_</c> is dropped
    /// (<c>MyCompany.Api</c> is <c>MyCompanyApi</c>), a leading digit gets a <c>_</c> before it,
    /// and an upper-case first letter, as the names of the generated clients have it.
    /// </summary>
    private static string Identifier(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
                sb.Append(ch);
        }
        if (sb.Length == 0)
            return "Backend";
        if (char.IsDigit(sb[0]))
            sb.Insert(0, '_');
        sb[0] = char.ToUpperInvariant(sb[0]);
        return sb.ToString();
    }
}
