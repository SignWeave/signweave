using System.Text;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Renders IR <see cref="Obsolescence"/> as a <c>[global::System.Obsolete]</c>
/// attribute so deprecation surfaces (CS0618 warning / CS0619 error + IDE
/// strikethrough) at every consumer call site of the generated client.
/// </summary>
internal static class ObsoleteRendering
{
    public static void AppendAttribute(StringBuilder sb, Obsolescence? obsolete, string indent)
    {
        if (obsolete is null)
            return;

        sb.Append(indent).Append("[global::System.Obsolete");
        if (obsolete.Message is not null || obsolete.IsError)
        {
            sb.Append('(');
            sb.Append(obsolete.Message is null ? "null" : "\"" + EscapeStringLiteral(obsolete.Message) + "\"");
            if (obsolete.IsError)
                sb.Append(", true");
            sb.Append(')');
        }
        sb.AppendLine("]");
    }

    /// <summary>
    /// True when any DTO type in the model is obsolete. Generated files that
    /// reference contract types then need a file-level
    /// <c>#pragma warning disable CS0612, CS0618, CS0619</c> so the generated
    /// code itself compiles warning-free (e.g. a non-obsolete operation whose
    /// signature references an obsolete DTO, or a <c>[JsonDerivedType(typeof(...))]</c>
    /// pointing at an obsolete union variant). The pragma only suppresses
    /// diagnostics inside the generated file — consumer call sites still warn.
    /// </summary>
    public static bool AnyObsoleteType(Model model)
        => model.Types.Any(t => t.Obsolete is not null);

    public static void AppendPragmaSuppression(StringBuilder sb, Model model)
    {
        if (!AnyObsoleteType(model))
            return;

        sb.AppendLine("#pragma warning disable CS0612, CS0618, CS0619 // generated code may reference obsolete contract types by design");
        sb.AppendLine();
    }

    private static string EscapeStringLiteral(string s) => s
        .Replace("\\", "\\\\")
        .Replace("\"", "\\\"")
        .Replace("\r", "\\r")
        .Replace("\n", "\\n")
        .Replace("\t", "\\t");
}
