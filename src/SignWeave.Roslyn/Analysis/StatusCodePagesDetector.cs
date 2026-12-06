using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Finds out whether the backend fills an error response that has no body with a ProblemDetails
/// (#53, ADR 0032): <c>AddProblemDetails()</c> together with <c>UseStatusCodePages()</c>. The
/// middleware then writes the body into every empty 4xx/5xx response that passes it.
/// </summary>
internal static class StatusCodePagesDetector
{
    public static bool WritesProblemDetails(Compilation compilation, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var (problemDetails, pages, custom) = Scan(compilation);

        // Only next to AddProblemDetails() is there a question to answer: then such pages may well
        // write a ProblemDetails. Without it nothing suggests one, and an arm without a body does
        // not read what they write, so a warning would only ask for a key that changes nothing.
        if (custom is not null && problemDetails && !pages)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.AppResponseSettingUnreadable,
                "responses.emptyErrorBody",
                $"AddProblemDetails() is called, and {custom}(…) answers error responses that have no body with a handler, a format or another path of its own, "
                + "and what that writes could not be read, so the error arms without a body stay without one. "
                + "Set responses.emptyErrorBody in signweave.yaml: problemDetails when it is a ProblemDetails, none otherwise."));
        }

        return problemDetails && pages;
    }

    /// <summary>
    /// Whether the backend calls <c>AddProblemDetails()</c>, wherever in its source, also in a
    /// helper of its own (#343). With it, MVC writes the problem results of a controller action
    /// through its own problem writer.
    /// </summary>
    public static bool AddsProblemDetails(Compilation compilation) => Scan(compilation).ProblemDetails;

    private static (bool ProblemDetails, bool Pages, string? Custom) Scan(Compilation compilation)
    {
        var problemDetails = false;
        var pages = false;
        string? custom = null;

        foreach (var invocation in compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>()))
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax member)
                continue;

            switch (member.Name.Identifier.ValueText)
            {
                case "AddProblemDetails":
                    problemDetails = true;
                    break;
                // Without arguments the middleware asks the registered IProblemDetailsService.
                case "UseStatusCodePages" when invocation.ArgumentList.Arguments.Count == 0:
                    pages = true;
                    break;
                // With a handler, a format or another path it writes what that says.
                case "UseStatusCodePages" or "UseStatusCodePagesWithReExecute" or "UseStatusCodePagesWithRedirects":
                    custom ??= member.Name.Identifier.ValueText;
                    break;
            }
        }
        return (problemDetails, pages, custom);
    }
}
