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
    /// meant to be serialized as a string. When <c>serialization.rest.defaultIgnoreCondition</c>
    /// is set it overrides the detected <c>DefaultIgnoreCondition</c> (ADR 0033); it says
    /// nothing about names, so it does not suppress the fallback warning. SignalR detection is
    /// unaffected by every override.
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
            overrides?.Rest?.ResolveEnumNaming(),
            overrides?.Rest?.ResolveDefaultIgnoreCondition());
        var signalRContext = BuildJsonContext(
            signalR,
            "SignalR (AddJsonProtocol)",
            warnings,
            propertyNamingOverride: null,
            enumNamingOverride: null,
            ignoreConditionOverride: null);

        // The HTTP JSON options always exist; unconfigured they hold the web defaults
        // (camelCase properties, numeric enums), like the MVC options.
        // A policy of theirs that cannot be evaluated is not compared (SW1002 would claim a
        // difference nobody knows of): it is taken to be what the client is typed with, and
        // reported, unless AddJsonOptions has the same expression and is reported already.
        foreach (var (unreadable, restUnreadable, what) in new[]
        {
            (http.UnreadablePropertyPolicy, rest.UnreadablePropertyPolicy, "property naming policy"),
            (http.UnreadableEnumPolicy, rest.UnreadableEnumPolicy, "naming policy of the JsonStringEnumConverter"),
        })
        {
            if (unreadable is not null && unreadable != restUnreadable)
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.NamingPolicyUnreadable,
                    "serialization.rest",
                    $"The {what} of the HTTP JSON options (ConfigureHttpJsonOptions) is '{unreadable}', which cannot be evaluated from the source: "
                    + "only null and the members of JsonNamingPolicy are read. Controller actions that return IResult write their responses with "
                    + "these options; whether those match the client's types, which follow AddJsonOptions (or serialization.rest), is not checked. "
                    + "Configure both from one helper."));
            }
        }

        var httpContext = rest.RegistrationFound || overrides?.Rest?.ResolvePropertyNaming() is not null || overrides?.Rest?.ResolveEnumNaming() is not null
            ? new JsonContext
            {
                PropertyNaming = http.UnreadablePropertyPolicy is not null ? restContext.PropertyNaming : http.PropertyNaming ?? NamingConvention.CamelCase,
                DefaultEnumNaming = http.UnreadableEnumPolicy is not null ? restContext.DefaultEnumNaming : http.EnumNaming ?? NamingConvention.AsWritten,
                StringEnumsEnabled = http.HasStringEnumConverter,
                DefaultIgnoreCondition = http.IgnoreCondition ?? IgnoreCondition.Never,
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

        // The lambda's own body, then the helpers it delegates to (e.g. `o => ConfigureJson(o.X)`).
        // A call into the framework (`o.X.Converters.Add(…)`) is no helper and is not followed (#186).
        foreach (var body in ConfigurationLambda.Bodies(invocation.ArgumentList.Arguments[0].Expression, semanticModel))
            AbsorbBody(body, findings);
    }

    private static void AbsorbBody(SyntaxNode body, SurfaceFindings findings)
    {
        // Only what is set on the options that are being configured counts (#164): another
        // options object that the lambda builds or reaches says nothing about the server's.
        var configured = ConfiguredNames(body);
        bool IsConfigured(ExpressionSyntax receiver) => configured.Count == 0 || (Root(receiver) is { } root && configured.Contains(root));

        foreach (var assignment in body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is not MemberAccessExpressionSyntax target || !IsConfigured(target.Expression))
                continue;

            if (assignment.Left is MemberAccessExpressionSyntax leftMember
                && leftMember.Name.Identifier.ValueText == "PropertyNamingPolicy")
            {
                // The last assignment decides. One that cannot be evaluated is remembered, so
                // that it is reported instead of being taken for the framework default (#164).
                var read = TryReadJsonNamingPolicy(assignment.Right, out var naming);
                findings.PropertyNaming = naming;
                findings.UnreadablePropertyPolicy = read ? null : assignment.Right.ToString();
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DefaultIgnoreCondition" }
                && TryReadIgnoreCondition(assignment.Right, out var condition))
            {
                findings.IgnoreCondition = condition;
            }
        }

        foreach (var add in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (add.Expression is not MemberAccessExpressionSyntax addMember)
                continue;
            if (addMember.Name.Identifier.ValueText != "Add")
                continue;
            if (!IsConvertersAdd(addMember) || !IsConfigured(addMember.Expression))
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

            // JsonStringEnumConverter(JsonNamingPolicy? namingPolicy = null, bool allowIntegerValues = true):
            // the policy is the argument of that name, or the first one without a name. Without
            // it the converter writes the member names as written.
            var arguments = creation.ArgumentList?.Arguments.ToList() ?? [];
            var policy = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "namingPolicy")
                ?? (arguments is [{ NameColon: null } first, ..] ? first : null);
            var enumNaming = NamingConvention.AsWritten;
            var enumRead = policy is null || TryReadJsonNamingPolicy(policy.Expression, out enumNaming);
            findings.EnumNaming = enumNaming;
            findings.UnreadableEnumPolicy = enumRead ? null : policy!.Expression.ToString();
        }
    }

    /// <summary>
    /// The names the configured options go by in <paramref name="body"/>: the parameters of the
    /// lambda or the helper the body belongs to, and the locals that are set to one of them or to
    /// something of theirs (<c>var json = o.JsonSerializerOptions;</c>). Empty when the body
    /// belongs to nothing with parameters; then everything in it counts, as before.
    /// </summary>
    private static HashSet<string> ConfiguredNames(SyntaxNode body)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var owner = body.Ancestors().FirstOrDefault(n => n is AnonymousFunctionExpressionSyntax or BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax);
        var parameters = owner switch
        {
            SimpleLambdaExpressionSyntax simple => [simple.Parameter],
            ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters,
            AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters,
            BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
            LocalFunctionStatementSyntax local => local.ParameterList.Parameters,
            _ => (IEnumerable<ParameterSyntax>)[],
        };
        names.UnionWith(parameters.Select(p => p.Identifier.ValueText));
        if (names.Count == 0)
            return names;

        // In the order of the source, so that an alias of an alias is found in one pass.
        foreach (var declarator in body.DescendantNodesAndSelf().OfType<VariableDeclaratorSyntax>())
        {
            if (declarator.Initializer?.Value is { } value && Root(value) is { } root && names.Contains(root))
                names.Add(declarator.Identifier.ValueText);
        }

        return names;
    }

    /// <summary>The identifier a member access starts from: <c>o</c> for <c>o.JsonSerializerOptions.Converters</c>.</summary>
    private static string? Root(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (Unwrap(expression))
            {
                case MemberAccessExpressionSyntax member:
                    expression = member.Expression;
                    break;
                case IdentifierNameSyntax identifier:
                    return identifier.Identifier.ValueText;
                default:
                    return null;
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

    /// <summary>
    /// Reads a naming policy from the expression that passes it: <c>null</c> (and
    /// <c>default</c>) is no policy, so the names are as written; a member of
    /// <c>JsonNamingPolicy</c> is that built-in policy. False for everything else: an instance of
    /// a class of the backend's own, a variable, a call, a condition. What such an expression
    /// does cannot be evaluated from the source, and <paramref name="naming"/> is then
    /// <see cref="NamingConvention.AsWritten"/>, which the caller reports (#164).
    /// </summary>
    internal static bool TryReadJsonNamingPolicy(ExpressionSyntax expr, out NamingConvention naming)
    {
        expr = Unwrap(expr);
        if (expr is LiteralExpressionSyntax literal && (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression))
            || expr is DefaultExpressionSyntax)
        {
            naming = NamingConvention.AsWritten;
            return true;
        }

        if (expr is MemberAccessExpressionSyntax member)
        {
            var enumName = member.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
                _ => null,
            };

            if (enumName == "JsonNamingPolicy" && MapPolicy(member.Name.Identifier.ValueText) is { } builtIn)
            {
                naming = builtIn;
                return true;
            }
        }

        naming = NamingConvention.AsWritten;
        return false;
    }

    /// <summary>The expression inside parentheses, a cast and a <c>!</c>.</summary>
    private static ExpressionSyntax Unwrap(ExpressionSyntax expr)
    {
        while (true)
        {
            switch (expr)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expr = parenthesized.Expression;
                    break;
                case CastExpressionSyntax cast:
                    expr = cast.Expression;
                    break;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expr = postfix.Operand;
                    break;
                default:
                    return expr;
            }
        }
    }

    /// <summary>
    /// Reads <c>JsonIgnoreCondition.X</c>. Only the two conditions about a value change what the
    /// serializer writes; it accepts <c>WhenReading</c> and <c>WhenWriting</c> in its options
    /// and ignores them there, and refuses <c>Always</c> (JsonMemberPremiseTests).
    /// </summary>
    private static bool TryReadIgnoreCondition(ExpressionSyntax expr, out IgnoreCondition condition)
    {
        condition = IgnoreCondition.Never;
        if (expr is not MemberAccessExpressionSyntax { Expression: var owner, Name.Identifier.ValueText: var member })
            return false;

        var enumName = owner switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
            _ => null,
        };
        if (enumName != "JsonIgnoreCondition")
            return false;

        condition = member switch
        {
            "WhenWritingNull" => IgnoreCondition.WhenWritingNull,
            "WhenWritingDefault" => IgnoreCondition.WhenWritingDefault,
            _ => IgnoreCondition.Never,
        };
        return true;
    }

    /// <summary>The built-in policies of <c>JsonNamingPolicy</c>; null for a member that is none of them.</summary>
    private static NamingConvention? MapPolicy(string memberName) => memberName switch
    {
        "CamelCase" => NamingConvention.CamelCase,
        "SnakeCaseLower" => NamingConvention.SnakeCase,
        "SnakeCaseUpper" => NamingConvention.ScreamingSnakeCase,
        "KebabCaseLower" => NamingConvention.KebabCase,
        "KebabCaseUpper" => NamingConvention.ScreamingKebabCase,
        _ => null,
    };

    private static JsonContext BuildJsonContext(
        SurfaceFindings findings,
        string surfaceLabel,
        List<SignWeaveDiagnostic> warnings,
        NamingConvention? propertyNamingOverride,
        NamingConvention? enumNamingOverride,
        IgnoreCondition? ignoreConditionOverride)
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

        // A policy that was found and cannot be evaluated (#164): the names are taken as written,
        // which is no better a guess than any other, so the warning names the key that says what
        // the policy does. SignalR's policies are applied to nothing yet (#62), and its keys
        // neither, so there is nothing to report for that surface.
        if (surfaceLabel.StartsWith("REST", StringComparison.Ordinal))
        {
            if (propertyNamingOverride is null && findings.UnreadablePropertyPolicy is { } property)
                warnings.Add(UnreadablePolicy("serialization.rest.propertyNaming", "property naming policy", surfaceLabel, property, "Property names"));
            if (enumNamingOverride is null && findings.UnreadableEnumPolicy is { } enumPolicy)
                warnings.Add(UnreadablePolicy("serialization.rest.enumNaming", "naming policy of the JsonStringEnumConverter", surfaceLabel, enumPolicy, "Enum member names"));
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
            // The framework default is Never: the web defaults write every property.
            DefaultIgnoreCondition = ignoreConditionOverride ?? findings.IgnoreCondition ?? IgnoreCondition.Never,
        };
    }

    private static SignWeaveDiagnostic UnreadablePolicy(string configKey, string what, string surfaceLabel, string expression, string names)
        => new(
            DiagnosticCatalog.NamingPolicyUnreadable,
            configKey,
            $"The {what} of {surfaceLabel} is '{expression}', which cannot be evaluated from the source: only null and the "
            + $"members of JsonNamingPolicy are read. {names} are taken as written. Set {configKey} in signweave.yaml to say what the policy does.");

    internal sealed record JsonDetection(
        SerializationContext Context,
        IReadOnlyList<SignWeaveDiagnostic> Warnings,
        JsonContext? HttpResults);

    private sealed class SurfaceFindings
    {
        public NamingConvention? PropertyNaming;
        public NamingConvention? EnumNaming;
        public string? UnreadablePropertyPolicy;
        public string? UnreadableEnumPolicy;
        public IgnoreCondition? IgnoreCondition;
        public bool RegistrationFound;
        public bool HasStringEnumConverter;
    }
}
