using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Finds out whether the backend keeps the automatic 400 of <c>[ApiController]</c> (#214,
/// ADR 0035): the response MVC writes, with a <c>ValidationProblemDetails</c> body, for a request
/// model binding refuses. <c>ApiBehaviorOptions</c> can turn it off
/// (<c>SuppressModelStateInvalidFilter = true</c>) or replace what is written
/// (<c>InvalidModelStateResponseFactory = …</c>).
/// </summary>
internal static class ApiBehaviorDetector
{
    private const string ApiBehaviorOptions = "Microsoft.AspNetCore.Mvc.ApiBehaviorOptions";
    private const string OptionsBuilder = "Microsoft.Extensions.Options.OptionsBuilder<TOptions>";

    private static readonly string[] ConfigureInterfaces =
    [
        "Microsoft.Extensions.Options.IConfigureOptions<TOptions>",
        "Microsoft.Extensions.Options.IConfigureNamedOptions<TOptions>",
        "Microsoft.Extensions.Options.IPostConfigureOptions<TOptions>",
    ];

    /// <summary>What the code that configures <c>ApiBehaviorOptions</c> says.</summary>
    private sealed class Findings
    {
        /// <summary>The last value the switch is set to; null for one that is no constant.</summary>
        public bool? Suppressed { get; set; } = false;

        /// <summary>A factory of the backend's own is set.</summary>
        public bool Replaced { get; set; }

        /// <summary>Where the options are configured by code that could not be read.</summary>
        public string? Unread { get; set; }
    }

    /// <summary>
    /// True when a request that fails model validation is answered with the framework's
    /// <c>ValidationProblemDetails</c>. False when the source turns the response off, and also
    /// when it replaces the response, sets the switch to something that is no constant, or
    /// configures the options in code that cannot be read: what is answered then is not known
    /// (<c>SW2009</c>, subject <c>responses.invalidModelState</c>).
    /// </summary>
    /// <remarks>
    /// Read wherever the options are configured in the source:
    /// <list type="bullet">
    ///   <item><c>ConfigureApiBehaviorOptions(…)</c>;</item>
    ///   <item><c>Configure&lt;ApiBehaviorOptions&gt;(…)</c>, <c>PostConfigure</c>,
    ///   <c>ConfigureAll</c>, <c>PostConfigureAll</c>;</item>
    ///   <item><c>AddOptions&lt;ApiBehaviorOptions&gt;().Configure(…)</c> and
    ///   <c>.PostConfigure(…)</c>;</item>
    ///   <item>a class that implements <c>IConfigureOptions&lt;ApiBehaviorOptions&gt;</c>,
    ///   <c>IConfigureNamedOptions</c> or <c>IPostConfigureOptions</c>: its <c>Configure</c> or
    ///   <c>PostConfigure</c> method.</item>
    /// </list>
    /// Each with a lambda or a method group, followed as far as
    /// <see cref="ConfigurationLambda"/> follows every options lambda, also into a referenced
    /// project. A later assignment replaces an earlier one; a condition around one is not
    /// evaluated. Options handed to a method that has no source are reported as not read.
    /// </remarks>
    public static bool AnswersWithValidationProblem(Compilation compilation, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var findings = new Findings();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member || !ConfiguresApiBehavior(member, invocation, semanticModel))
                    continue;

                foreach (var argument in invocation.ArgumentList.Arguments)
                {
                    var bodies = ConfigurationLambda.BodiesOf(argument.Expression, semanticModel).ToList();
                    // Neither a lambda nor a method of the source: a delegate from elsewhere.
                    if (bodies.Count == 0 && semanticModel.GetTypeInfo(argument.Expression).ConvertedType is { TypeKind: TypeKind.Delegate })
                        findings.Unread ??= $"the argument of {member.Name.Identifier.ValueText}(…)";
                    Read(bodies, compilation, findings);
                }
            }
        }

        // An options class of the backend's own: its Configure or PostConfigure method.
        foreach (var method in ConfigureMethods(compilation.Assembly.GlobalNamespace))
            Read(ConfigurationLambda.BodiesOf(method, compilation).ToList(), compilation, findings);

        if (findings.Suppressed == true)
            return false;

        const string Key = "Set responses.invalidModelState in signweave.yaml: validation (or all) when the framework's response is kept, none when it is turned off or replaced.";
        if (findings.Suppressed is null)
        {
            Report(diagnostics,
                "ApiBehaviorOptions.SuppressModelStateInvalidFilter is set to a value that is no constant, so whether [ApiController] answers an invalid request "
                + $"with its automatic 400 is not known, and no operation gets a 400 arm for it. {Key}");
            return false;
        }

        if (findings.Replaced)
        {
            Report(diagnostics,
                "ApiBehaviorOptions.InvalidModelStateResponseFactory is set, so [ApiController] answers an invalid request with what that factory writes, "
                + "and its status and body could not be read: no operation gets a 400 arm with a ValidationProblemDetails for it. "
                + $"{Key} Declare what the factory writes under responses.global, or with a response type among MVC's global filters.");
            return false;
        }

        if (findings.Unread is not null)
        {
            Report(diagnostics,
                $"ApiBehaviorOptions is configured by code that could not be read ({findings.Unread}), so whether [ApiController] answers an invalid request "
                + $"with its automatic 400 is not known, and no operation gets a 400 arm for it. {Key}");
            return false;
        }

        return true;
    }

    private static void Report(ICollection<SignWeaveDiagnostic> diagnostics, string message)
        => diagnostics.Add(new SignWeaveDiagnostic(DiagnosticCatalog.AppResponseSettingUnreadable, "responses.invalidModelState", message));

    /// <summary>Reads the assignments to the two settings in the bodies, the first of which is the lambda or method itself.</summary>
    private static void Read(IReadOnlyList<SyntaxNode> bodies, Compilation compilation, Findings findings)
    {
        for (var i = 0; i < bodies.Count; i++)
        {
            var body = bodies[i];
            // A body of another compilation is read with that compilation's model, never with ours.
            var model = ConfigurationLambda.ModelFor(body, compilation);
            foreach (var assignment in body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
            {
                switch (AssignedMember(assignment.Left))
                {
                    case "SuppressModelStateInvalidFilter":
                        findings.Suppressed = model?.GetConstantValue(assignment.Right) is { HasValue: true, Value: bool constant } ? constant : null;
                        break;
                    case "InvalidModelStateResponseFactory":
                        findings.Replaced = true;
                        break;
                }
            }

            // The options handed on to a method that has no source: what it sets is not known.
            if (i == 0 && model is not null && HandsOptionsOn(body, model) is { } unread)
                findings.Unread ??= unread;
        }
    }

    /// <summary>
    /// A call in the body that passes the options object itself to a method without source (of
    /// a package, or of a referenced assembly); null when there is none. A call to a method of
    /// the source is followed instead.
    /// </summary>
    private static string? HandsOptionsOn(SyntaxNode body, SemanticModel model)
    {
        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (model.GetSymbolInfo(call).Symbol is not IMethodSymbol { DeclaringSyntaxReferences.Length: 0, MethodKind: not MethodKind.DelegateInvoke } method)
                continue;

            var passesOptions = call.ArgumentList.Arguments.Any(a => model.GetTypeInfo(a.Expression).Type?.ToDisplayString() == ApiBehaviorOptions);
            if (passesOptions)
                return $"{method.ContainingType?.Name}.{method.Name}(…)";
        }
        return null;
    }

    private static string? AssignedMember(ExpressionSyntax target) => target switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        _ => null,
    };

    private static bool ConfiguresApiBehavior(MemberAccessExpressionSyntax member, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        var name = member.Name.Identifier.ValueText;
        if (name == "ConfigureApiBehaviorOptions")
            return true;
        if (name is not ("Configure" or "PostConfigure" or "ConfigureAll" or "PostConfigureAll"))
            return false;

        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol symbol)
        {
            // services.AddOptions<ApiBehaviorOptions>().Configure(…): a method of the options builder.
            if (symbol.ContainingType is { TypeArguments: [var built] } builder
                && builder.OriginalDefinition.ToDisplayString() == OptionsBuilder)
            {
                return built.ToDisplayString() == ApiBehaviorOptions;
            }

            // services.Configure<ApiBehaviorOptions>(…) and its relatives, also with the type
            // argument inferred from a delegate.
            return symbol.TypeArguments is [var configured] && configured.ToDisplayString() == ApiBehaviorOptions;
        }

        // The call does not bind (an incomplete reference set): the written names.
        return member.Name is GenericNameSyntax { TypeArgumentList.Arguments: [var typeArgument] }
            ? typeArgument.ToString().EndsWith("ApiBehaviorOptions", StringComparison.Ordinal)
            : member.Expression.ToString().Contains("AddOptions<ApiBehaviorOptions>", StringComparison.Ordinal);
    }

    /// <summary>
    /// The <c>Configure</c> and <c>PostConfigure</c> methods of the classes of the source that
    /// implement <c>IConfigureOptions&lt;ApiBehaviorOptions&gt;</c> or one of its relatives.
    /// </summary>
    private static IEnumerable<IMethodSymbol> ConfigureMethods(INamespaceOrTypeSymbol container)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamespaceSymbol ns)
            {
                foreach (var method in ConfigureMethods(ns))
                    yield return method;
            }
            else if (member is INamedTypeSymbol type)
            {
                if (type.AllInterfaces.Any(i => i.TypeArguments is [var options]
                        && options.ToDisplayString() == ApiBehaviorOptions
                        && ConfigureInterfaces.Contains(i.OriginalDefinition.ToDisplayString())))
                {
                    foreach (var method in type.GetMembers().OfType<IMethodSymbol>().Where(m => (m.Name is "Configure" or "PostConfigure" || m.ExplicitInterfaceImplementations.Length > 0)
                        && m.Parameters.Any(p => p.Type.ToDisplayString() == ApiBehaviorOptions)))
                    {
                        yield return method;
                    }
                }

                foreach (var method in ConfigureMethods(type))
                    yield return method;
            }
        }
    }
}
