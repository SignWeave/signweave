using SignWeave.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Config;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Walks Program.cs (and any other source) for the standard ASP.NET Core JSON
/// configuration patterns and extracts a <see cref="SerializationContext"/>.
/// Falls back to <see cref="NamingConvention.AsWritten"/> defaults plus warnings
/// when configuration is not statically detectable.
/// </summary>
internal static class JsonOptionsDetector
{
    /// <param name="compilation">The source compilation to scan for JSON registration patterns.</param>
    /// <param name="overrides">
    /// Optional <c>serialization</c> block from <c>signweave.yaml</c>. When
    /// <c>serialization.rest.propertyNaming</c> is set it overrides the detected
    /// REST property-naming policy (precedence: config override &gt; detector &gt;
    /// default) and suppresses the "no JSON registration" fallback warning for the
    /// REST surface. When <c>serialization.rest.enumNaming</c> is set it overrides the
    /// detected REST enum-naming policy with the same precedence, and additionally forces
    /// string (not numeric) enum emission — pinning a naming policy implies the enum is
    /// meant to be serialized as a string. SignalR detection is unaffected by either override.
    /// </param>
    public static (SerializationContext Context, IReadOnlyList<SignWeaveDiagnostic> Warnings) Detect(
        Compilation compilation,
        SerializationOverride? overrides = null)
    {
        var detection = DetectAll(compilation, overrides);
        return (detection.Context, detection.Warnings);
    }

    /// <summary>
    /// <see cref="Detect"/> plus the context of the HTTP JSON options
    /// (<c>Microsoft.AspNetCore.Http.Json.JsonOptions</c>), which serialize the responses of
    /// controller actions that return <c>IResult</c> (#138, ADR 0025). That context is null when
    /// no REST registration was found and none is pinned, because SW1001 already reports that.
    /// </summary>
    public static JsonDetection DetectAll(Compilation compilation, SerializationOverride? overrides = null)
    {
        var rest = new SurfaceFindings();
        var signalR = new SurfaceFindings();
        var http = new SurfaceFindings();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            var semanticModel = compilation.GetSemanticModel(tree);

            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member)
                    continue;

                var calleeName = member.Name.Identifier.ValueText;

                if (calleeName is "AddControllers" or "AddControllersWithViews" or "AddMvc")
                    rest.RegistrationFound = true;
                else if (calleeName == "AddSignalR")
                    signalR.RegistrationFound = true;
                else if (calleeName == "AddJsonOptions")
                {
                    rest.RegistrationFound = true;
                    AbsorbLambda(invocation, rest, semanticModel);
                }
                else if (calleeName == "AddJsonProtocol")
                {
                    signalR.RegistrationFound = true;
                    AbsorbLambda(invocation, signalR, semanticModel);
                }
                else if (calleeName == "ConfigureHttpJsonOptions" || ConfiguresHttpJsonOptions(member, invocation, semanticModel))
                {
                    http.RegistrationFound = true;
                    AbsorbLambda(invocation, http, semanticModel);
                }
            }
        }

        var warnings = new List<SignWeaveDiagnostic>();
        var restContext = BuildJsonContext(
            rest,
            "REST (AddJsonOptions)",
            warnings,
            overrides?.Rest?.ResolvePropertyNaming(),
            overrides?.Rest?.ResolveEnumNaming());
        var signalRContext = BuildJsonContext(
            signalR,
            "SignalR (AddJsonProtocol)",
            warnings,
            propertyNamingOverride: null,
            enumNamingOverride: null);

        // The HTTP JSON options always exist; unconfigured they hold the web defaults
        // (camelCase properties, numeric enums), like the MVC options.
        var httpContext = rest.RegistrationFound || overrides?.Rest?.ResolvePropertyNaming() is not null || overrides?.Rest?.ResolveEnumNaming() is not null
            ? new JsonContext
            {
                PropertyNaming = http.PropertyNaming ?? NamingConvention.CamelCase,
                DefaultEnumNaming = http.EnumNaming ?? NamingConvention.AsWritten,
                StringEnumsEnabled = http.HasStringEnumConverter,
            }
            : null;

        return new JsonDetection(
            new SerializationContext { Rest = restContext, SignalR = signalRContext },
            warnings,
            httpContext);
    }

    /// <summary>
    /// <c>Configure&lt;T&gt;</c> or <c>PostConfigure&lt;T&gt;</c> with T =
    /// <c>Microsoft.AspNetCore.Http.Json.JsonOptions</c>. The MVC <c>JsonOptions</c> shares the
    /// simple name, so the type argument is resolved semantically, with the written name as a
    /// fallback when the model can't bind it.
    /// </summary>
    private static bool ConfiguresHttpJsonOptions(MemberAccessExpressionSyntax member, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (member.Name is not GenericNameSyntax { Identifier.ValueText: "Configure" or "PostConfigure", TypeArgumentList.Arguments: [var typeArgument] })
            return false;

        const string HttpJsonOptions = "Microsoft.AspNetCore.Http.Json.JsonOptions";
        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { TypeArguments: [var resolved] })
            return resolved.ToDisplayString() == HttpJsonOptions;
        return typeArgument.ToString().EndsWith("Http.Json.JsonOptions", StringComparison.Ordinal);
    }

    private static void AbsorbLambda(InvocationExpressionSyntax invocation, SurfaceFindings findings, SemanticModel semanticModel)
    {
        if (invocation.ArgumentList.Arguments.Count != 1)
            return;

        var arg = invocation.ArgumentList.Arguments[0].Expression;
        SyntaxNode? body = arg switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Body,
            ParenthesizedLambdaExpressionSyntax parens => parens.Body,
            _ => null,
        };
        if (body is null)
            return;

        // Pass 1: walk the lambda body itself for the two patterns we recognise.
        AbsorbBody(body, findings);

        // Pass 2: if the lambda body delegates to a helper (e.g. `o => ConfigureJson(o.X)`),
        // resolve and walk it too. SemanticModel-based first (precise); syntactic-name
        // fallback second (best-effort, covers partial-Compilation cases like consumer-csproj
        // builds where MSBuildLocator/MSBuildWorkspace yield an incomplete reference set).
        foreach (var nestedInvocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            var resolvedAny = false;
            var symbol = semanticModel.GetSymbolInfo(nestedInvocation).Symbol;
            if (symbol is IMethodSymbol method && method.DeclaringSyntaxReferences.Length > 0)
            {
                foreach (var syntaxRef in method.DeclaringSyntaxReferences)
                {
                    if (AbsorbCallableBody(syntaxRef.GetSyntax(), findings))
                        resolvedAny = true;
                }
            }

            if (!resolvedAny)
            {
                // SemanticModel could not bind. Fall back to syntactic name match across all trees.
                // False-positive risk: same-named method in another file with conflicting settings → last-write-wins.
                // Acceptable: cross-named conflicting JSON config in one project is implausible / a code smell.
                FallbackBySyntacticName(nestedInvocation, semanticModel.Compilation, findings);
            }
        }
    }

    private static void FallbackBySyntacticName(InvocationExpressionSyntax nestedInvocation, Compilation compilation, SurfaceFindings findings)
    {
        var name = ExtractInvocationName(nestedInvocation.Expression);
        if (string.IsNullOrEmpty(name))
            return;

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            foreach (var decl in root.DescendantNodes().OfType<MethodDeclarationSyntax>())
            {
                if (decl.Identifier.ValueText == name)
                    AbsorbCallableBody(decl, findings);
            }
            foreach (var local in root.DescendantNodes().OfType<LocalFunctionStatementSyntax>())
            {
                if (local.Identifier.ValueText == name)
                    AbsorbCallableBody(local, findings);
            }
            // Lambda-valued helpers: `Action<JsonSerializerOptions> configure = o => ...;`
            // invoked as `configure(o.X)`. The invocation binds to a delegate (no source
            // declaration), so walk the lambda assigned to the matching local/field directly.
            foreach (var declarator in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
            {
                if (declarator.Identifier.ValueText == name)
                    AbsorbLambdaValue(declarator.Initializer?.Value, findings);
            }
        }
    }

    /// <summary>
    /// Walks the body of a method or local-function declaration, following either its block
    /// body or its expression body (<c>=&gt; ...</c>). Returns whether the node was a callable
    /// whose body could be walked. Expression bodies matter for the isolated-build case where a
    /// consumer's JSON helper is written as an expression-bodied member.
    /// </summary>
    private static bool AbsorbCallableBody(SyntaxNode node, SurfaceFindings findings)
    {
        switch (node)
        {
            case MethodDeclarationSyntax { Body: { } body }:
                AbsorbBody(body, findings);
                return true;
            case MethodDeclarationSyntax { ExpressionBody.Expression: { } expr }:
                AbsorbBody(expr, findings);
                return true;
            case LocalFunctionStatementSyntax { Body: { } body }:
                AbsorbBody(body, findings);
                return true;
            case LocalFunctionStatementSyntax { ExpressionBody.Expression: { } expr }:
                AbsorbBody(expr, findings);
                return true;
            default:
                return false;
        }
    }

    private static void AbsorbLambdaValue(ExpressionSyntax? value, SurfaceFindings findings)
    {
        SyntaxNode? lambdaBody = value switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Body,
            ParenthesizedLambdaExpressionSyntax parens => parens.Body,
            _ => null,
        };
        if (lambdaBody is not null)
            AbsorbBody(lambdaBody, findings);
    }

    private static string? ExtractInvocationName(ExpressionSyntax expr) => expr switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        _ => null,
    };

    private static void AbsorbBody(SyntaxNode body, SurfaceFindings findings)
    {
        foreach (var assignment in body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is MemberAccessExpressionSyntax leftMember
                && leftMember.Name.Identifier.ValueText == "PropertyNamingPolicy")
            {
                if (TryReadJsonNamingPolicy(assignment.Right, out var naming))
                    findings.PropertyNaming = naming;
            }
        }

        foreach (var add in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (add.Expression is not MemberAccessExpressionSyntax addMember)
                continue;
            if (addMember.Name.Identifier.ValueText != "Add")
                continue;
            if (!IsConvertersAdd(addMember))
                continue;
            if (add.ArgumentList.Arguments.Count != 1)
                continue;
            if (add.ArgumentList.Arguments[0].Expression is not ObjectCreationExpressionSyntax creation)
                continue;

            var typeName = creation.Type switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                QualifiedNameSyntax qn => qn.Right.Identifier.ValueText,
                _ => null,
            };

            if (typeName != "JsonStringEnumConverter")
                continue;

            findings.HasStringEnumConverter = true;

            if (creation.ArgumentList?.Arguments.Count >= 1
                && TryReadJsonNamingPolicy(creation.ArgumentList.Arguments[0].Expression, out var enumNaming))
            {
                findings.EnumNaming = enumNaming;
            }
        }
    }

    private static bool IsConvertersAdd(MemberAccessExpressionSyntax addMember)
    {
        if (addMember.Expression is MemberAccessExpressionSyntax convertersMember
            && convertersMember.Name.Identifier.ValueText == "Converters")
        {
            return true;
        }
        return false;
    }

    internal static bool TryReadJsonNamingPolicy(ExpressionSyntax expr, out NamingConvention naming)
    {
        if (expr is MemberAccessExpressionSyntax member)
        {
            var enumName = member.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
                _ => null,
            };

            if (enumName == "JsonNamingPolicy")
            {
                naming = MapPolicy(member.Name.Identifier.ValueText);
                return true;
            }
        }

        naming = NamingConvention.AsWritten;
        return false;
    }

    private static NamingConvention MapPolicy(string memberName) => memberName switch
    {
        "CamelCase" => NamingConvention.CamelCase,
        "SnakeCaseLower" => NamingConvention.SnakeCase,
        "KebabCaseLower" => NamingConvention.KebabCase,
        "SnakeCaseUpper" => NamingConvention.ScreamingSnakeCase,
        _ => NamingConvention.AsWritten,
    };

    private static JsonContext BuildJsonContext(
        SurfaceFindings findings,
        string surfaceLabel,
        List<SignWeaveDiagnostic> warnings,
        NamingConvention? propertyNamingOverride,
        NamingConvention? enumNamingOverride)
    {
        // A config override is the explicit escape hatch: it wins over detection and
        // suppresses the fallback warning, since the user has pinned the policy.
        if (propertyNamingOverride is null && enumNamingOverride is null && !findings.RegistrationFound)
        {
            var configKey = $"serialization.{(surfaceLabel.StartsWith("REST", StringComparison.Ordinal) ? "rest" : "signalR")}";
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.NoJsonRegistration,
                configKey,
                $"No JSON registration detected for {surfaceLabel}. Falling back to AsWritten policy "
                + $"for property and enum naming. Set {configKey}.* in signweave.yaml to override."));
        }

        return new JsonContext
        {
            // Precedence: config override > detector > framework default.
            PropertyNaming = propertyNamingOverride
                ?? findings.PropertyNaming
                ?? (findings.RegistrationFound ? NamingConvention.CamelCase : NamingConvention.AsWritten),
            DefaultEnumNaming = enumNamingOverride ?? findings.EnumNaming ?? NamingConvention.AsWritten,
            // Pinning an enum-naming override is itself the signal that the enum is meant to be
            // serialized as a string — mirroring how a detected `new JsonStringEnumConverter(naming)`
            // sets both HasStringEnumConverter and EnumNaming together.
            StringEnumsEnabled = enumNamingOverride is not null || findings.HasStringEnumConverter,
        };
    }

    internal sealed record JsonDetection(
        SerializationContext Context,
        IReadOnlyList<SignWeaveDiagnostic> Warnings,
        JsonContext? HttpResults);

    private sealed class SurfaceFindings
    {
        public NamingConvention? PropertyNaming;
        public NamingConvention? EnumNaming;
        public bool RegistrationFound;
        public bool HasStringEnumConverter;
    }
}
