using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Finds the authorization a backend requires without an attribute (#53, ADR 0032):
/// <list type="bullet">
///   <item>a fallback policy, <c>AddAuthorization(o =&gt; o.FallbackPolicy = …)</c> or
///   <c>AddAuthorizationBuilder().SetFallbackPolicy(…)</c>, which guards the endpoints without
///   authorization metadata;</item>
///   <item><c>MapControllers().RequireAuthorization(…)</c>, which is metadata of every
///   controller endpoint.</item>
/// </list>
/// A policy is read where it is written: a chain on <c>new AuthorizationPolicyBuilder()</c>, a
/// builder lambda, <c>DefaultPolicy</c>, or policy names. One that is built elsewhere is not
/// followed; it is reported (SW2009) and requires nothing, instead of a guess.
/// </summary>
internal static class AppAuthorizationDetector
{
    private const string AuthorizationOptions = "Microsoft.AspNetCore.Authorization.AuthorizationOptions";

    /// <param name="compilation">The backend.</param>
    /// <param name="diagnostics">Receives SW2009 for a setting that is found but cannot be read.</param>
    /// <param name="fallback">The <c>responses.fallbackAuthorization</c> key; when set, the fallback policy in the source is not read.</param>
    /// <param name="controllers">The <c>responses.controllerAuthorization</c> key; when set, the convention in the source is not read.</param>
    public static (RequiredAuthorization Fallback, RequiredAuthorization Controllers) Detect(
        Compilation compilation,
        ICollection<SignWeaveDiagnostic> diagnostics,
        RequiredAuthorization? fallback,
        RequiredAuthorization? controllers)
    {
        if (fallback is not null && controllers is not null)
            return (fallback.Value, controllers.Value);

        var found = Find(compilation);

        if (fallback is null)
        {
            fallback = found.FallbackPolicies.Count == 0
                ? RequiredAuthorization.None
                : Agree(found.FallbackPolicies.Select(p => Policy(p, found)));
            if (fallback is null)
            {
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AppResponseSettingUnreadable,
                    "responses.fallbackAuthorization",
                    "A fallback policy is set, but what it requires could not be read where it is set (a policy built elsewhere, or set in several ways), "
                    + "so the operations without [Authorize] get no 401 or 403 arm from it. "
                    + "Set responses.fallbackAuthorization in signweave.yaml: authenticated when it only requires an authenticated user, policy when it requires more, none when it requires nothing."));
            }
        }

        if (controllers is null)
        {
            controllers = found.UnfollowableGroup
                ? null
                : found.Conventions.Count == 0
                    ? RequiredAuthorization.None
                    : Agree(found.Conventions.Select(c => Convention(c, found, compilation)));
            if (controllers is null)
            {
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AppResponseSettingUnreadable,
                    "responses.controllerAuthorization",
                    (found.UnfollowableGroup
                        ? "MapControllers() is called on a route group that comes from elsewhere (a parameter, a field), so whether the group requires authorization could not be read, "
                        : "RequireAuthorization(…) is called on the controllers or on the route group they are mapped on, but what it requires could not be read from its arguments (a policy built elsewhere), ")
                    + "and no operation gets a 401 or 403 arm from it. "
                    + "Set responses.controllerAuthorization in signweave.yaml: authenticated when it only requires an authenticated user, policy when it requires more, none when it requires nothing."));
            }
        }

        return (fallback ?? RequiredAuthorization.None, controllers ?? RequiredAuthorization.None);
    }

    private sealed record Findings(
        Compilation Compilation,
        List<ExpressionSyntax> FallbackPolicies, List<ExpressionSyntax> DefaultPolicies, HashSet<InvocationExpressionSyntax> Conventions)
    {
        /// <summary>The controllers are mapped on a route group whose origin is not visible.</summary>
        public bool UnfollowableGroup { get; set; }
    }

    private static Findings Find(Compilation compilation)
    {
        var findings = new Findings(compilation, [], [], []);
        var seen = new HashSet<SyntaxNode>();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            var invocations = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
            // group.RequireAuthorization(…) as a statement of its own, by the variable it is called on.
            var onLocals = invocations
                .Where(i => i.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "RequireAuthorization", Expression: IdentifierNameSyntax })
                .Select(i => (Invocation: i, Local: semanticModel.GetSymbolInfo(((MemberAccessExpressionSyntax)i.Expression).Expression).Symbol as ILocalSymbol))
                .Where(x => x.Local is not null)
                .ToLookup<(InvocationExpressionSyntax Invocation, ILocalSymbol? Local), ISymbol, InvocationExpressionSyntax>(x => x.Local!, x => x.Invocation, SymbolEqualityComparer.Default);

            foreach (var invocation in invocations)
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member)
                    continue;

                var arguments = invocation.ArgumentList.Arguments;
                switch (member.Name.Identifier.ValueText)
                {
                    // The controllers are mapped on something: a route group hands its
                    // conventions down to them.
                    case "MapControllers" or "MapDefaultControllerRoute" or "MapControllerRoute" or "MapAreaControllerRoute":
                        ReadGroup(member.Expression, semanticModel, onLocals, findings);
                        break;
                    case "SetFallbackPolicy" when arguments.Count == 1:
                        findings.FallbackPolicies.Add(arguments[0].Expression);
                        break;
                    case "SetDefaultPolicy" when arguments.Count == 1:
                        findings.DefaultPolicies.Add(arguments[0].Expression);
                        break;
                    case "RequireAuthorization" when IsOnControllers(member.Expression, semanticModel):
                        findings.Conventions.Add(invocation);
                        break;
                    default:
                        if (!ConfiguresAuthorizationOptions(member, invocation, semanticModel))
                            break;
                        // The options lambda, followed as far as the JSON options detection follows one.
                        foreach (var assignment in arguments
                            .SelectMany(a => ConfigurationLambda.Bodies(a.Expression, semanticModel))
                            .SelectMany(body => body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>()))
                        {
                            if (assignment.Left is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var property } || !seen.Add(assignment))
                                continue;
                            if (property == "FallbackPolicy")
                                findings.FallbackPolicies.Add(assignment.Right);
                            else if (property == "DefaultPolicy")
                                findings.DefaultPolicies.Add(assignment.Right);
                        }
                        break;
                }
            }
        }

        return findings;
    }

    private static bool ConfiguresAuthorizationOptions(MemberAccessExpressionSyntax member, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (member.Name.Identifier.ValueText is "AddAuthorization" or "AddAuthorizationCore")
            return true;
        if (member.Name is not GenericNameSyntax { Identifier.ValueText: "Configure" or "PostConfigure", TypeArgumentList.Arguments: [var typeArgument] })
            return false;
        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { TypeArguments: [var resolved] })
            return resolved.ToDisplayString() == AuthorizationOptions;
        return typeArgument.ToString().EndsWith("AuthorizationOptions", StringComparison.Ordinal);
    }

    /// <summary>
    /// Whether the receiver of <c>RequireAuthorization</c> is what <c>MapControllers()</c> (or a
    /// controller route mapping) returned: in the same chain, or through a local variable.
    /// </summary>
    private static bool IsOnControllers(ExpressionSyntax receiver, SemanticModel semanticModel)
    {
        for (var hops = 0; hops < 16; hops++)
        {
            switch (receiver)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    receiver = parenthesized.Expression;
                    break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }:
                    if (member.Name.Identifier.ValueText is "MapControllers" or "MapDefaultControllerRoute" or "MapControllerRoute" or "MapAreaControllerRoute")
                        return true;
                    receiver = member.Expression;
                    break;
                case IdentifierNameSyntax identifier
                    when semanticModel.GetSymbolInfo(identifier).Symbol is ILocalSymbol { DeclaringSyntaxReferences: [var declaration] }
                        && declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } initializer }
                        && initializer.SyntaxTree == semanticModel.SyntaxTree:
                    receiver = initializer;
                    break;
                default:
                    return false;
            }
        }
        return false;
    }

    /// <summary>
    /// Reads what <c>MapControllers()</c> is called on: every <c>RequireAuthorization(…)</c> in
    /// that chain, through local variables and on them, is a convention of the controllers
    /// (<c>app.MapGroup("api").RequireAuthorization().MapControllers()</c>). A route group that
    /// comes from where it cannot be followed is noted.
    /// </summary>
    private static void ReadGroup(
        ExpressionSyntax receiver, SemanticModel semanticModel, ILookup<ISymbol, InvocationExpressionSyntax> onLocals, Findings findings)
    {
        for (var hops = 0; hops < 32; hops++)
        {
            switch (receiver)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    receiver = parenthesized.Expression;
                    break;
                case InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member } invocation:
                    if (member.Name.Identifier.ValueText == "RequireAuthorization")
                        findings.Conventions.Add(invocation);
                    receiver = member.Expression;
                    break;
                case IdentifierNameSyntax identifier:
                    var symbol = semanticModel.GetSymbolInfo(identifier).Symbol;
                    if (symbol is ILocalSymbol local)
                    {
                        foreach (var convention in onLocals[local])
                            findings.Conventions.Add(convention);
                        if (local.DeclaringSyntaxReferences is [var declaration]
                            && declaration.GetSyntax() is VariableDeclaratorSyntax { Initializer.Value: { } initializer }
                            && initializer.SyntaxTree == semanticModel.SyntaxTree)
                        {
                            receiver = initializer;
                            break;
                        }
                    }

                    // The application itself (WebApplication, IEndpointRouteBuilder) carries no
                    // conventions. A group that is a parameter or a field does, unseen.
                    if (semanticModel.GetTypeInfo(identifier).Type is { Name: "RouteGroupBuilder" })
                        findings.UnfollowableGroup = true;
                    return;
                default:
                    return;
            }
        }
    }

    // ── What a policy requires; null when it cannot be read ──

    private static RequiredAuthorization? Convention(InvocationExpressionSyntax invocation, Findings found, Compilation compilation)
    {
        var arguments = invocation.ArgumentList.Arguments;
        // No argument: the default policy.
        if (arguments.Count == 0)
            return DefaultPolicy(found);

        // Policy names. Policies are not resolved, so a named one may require more than an
        // authenticated user: 401 and 403, as for [Authorize(Policy = …)] (ADR 0018).
        var semanticModel = ConfigurationLambda.ModelFor(invocation, compilation);
        if (arguments.All(a => semanticModel?.GetConstantValue(a.Expression) is { HasValue: true, Value: string }))
            return RequiredAuthorization.Policy;

        if (arguments.Count != 1)
            return null;

        return arguments[0].Expression switch
        {
            SimpleLambdaExpressionSyntax lambda => BuilderLambda(lambda.Body),
            ParenthesizedLambdaExpressionSyntax lambda => BuilderLambda(lambda.Body),
            // new AuthorizeAttribute(): the default policy, also with authentication schemes only.
            ObjectCreationExpressionSyntax { Type: var type } creation when type.ToString().EndsWith("AuthorizeAttribute", StringComparison.Ordinal)
                => creation.ArgumentList is null or { Arguments.Count: 0 }
                    && (creation.Initializer?.Expressions ?? []).All(e => e is AssignmentExpressionSyntax { Left: IdentifierNameSyntax { Identifier.ValueText: "AuthenticationSchemes" } })
                        ? DefaultPolicy(found)
                        : RequiredAuthorization.Policy,
            var policy => Policy(policy, found),
        };
    }

    private static RequiredAuthorization? DefaultPolicy(Findings found)
        => found.DefaultPolicies.Count == 0
            ? RequiredAuthorization.Authenticated // The framework's default policy: RequireAuthenticatedUser.
            : Agree(found.DefaultPolicies.Select(p => Policy(p, found, allowDefault: false)));

    private static RequiredAuthorization? Policy(ExpressionSyntax expression, Findings found, bool allowDefault = true)
    {
        while (expression is ParenthesizedExpressionSyntax or PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression })
        {
            expression = expression is ParenthesizedExpressionSyntax parenthesized
                ? parenthesized.Expression
                : ((PostfixUnaryExpressionSyntax)expression).Operand;
        }

        return expression switch
        {
            LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NullLiteralExpression } => RequiredAuthorization.None,
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DefaultPolicy" } when allowDefault => DefaultPolicy(found),
            InvocationExpressionSyntax
            {
                ArgumentList.Arguments.Count: 0,
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build", Expression: var builder },
            } => BuilderChain(builder, found.Compilation),
            _ => null,
        };
    }

    /// <summary><c>new AuthorizationPolicyBuilder(…).RequireX(…)…</c>, read from the last call back to the builder.</summary>
    private static RequiredAuthorization? BuilderChain(ExpressionSyntax builder, Compilation compilation)
    {
        var authenticated = false;
        var more = false;
        while (builder is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member })
        {
            switch (Requirement(member.Name.Identifier.ValueText))
            {
                case RequiredAuthorization.Authenticated:
                    authenticated = true;
                    break;
                case RequiredAuthorization.Policy:
                    more = true;
                    break;
                case null:
                    return null;
            }
            builder = member.Expression;
        }

        // The builder itself, with nothing but scheme names: a builder that starts from another
        // policy, or one that comes from elsewhere, has requirements that are not written here.
        if (builder is not ObjectCreationExpressionSyntax { Type: var type } creation
            || !type.ToString().EndsWith("AuthorizationPolicyBuilder", StringComparison.Ordinal)
            || (creation.ArgumentList?.Arguments ?? []).Any(a => !IsSchemeName(a.Expression, compilation)))
        {
            return null;
        }

        return more ? RequiredAuthorization.Policy : authenticated ? RequiredAuthorization.Authenticated : null;
    }

    /// <summary>
    /// An argument of <c>new AuthorizationPolicyBuilder(…)</c> that is a scheme name: a string,
    /// written as a literal or as a constant such as <c>JwtBearerDefaults.AuthenticationScheme</c>.
    /// The other constructor takes a policy to start from.
    /// </summary>
    private static bool IsSchemeName(ExpressionSyntax argument, Compilation compilation)
        => argument is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression }
            // In a helper of a referenced project the tree belongs to that project's compilation.
            || ConfigurationLambda.ModelFor(argument, compilation)?.GetTypeInfo(argument).Type is { SpecialType: SpecialType.System_String };

    /// <summary><c>policy =&gt; policy.RequireX(…)</c>: the builder calls in the lambda.</summary>
    private static RequiredAuthorization? BuilderLambda(SyntaxNode body)
    {
        var calls = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>()
            .Select(i => i.Expression is MemberAccessExpressionSyntax member ? Requirement(member.Name.Identifier.ValueText) : null)
            .ToList();

        // A requirement beyond "authenticated" settles it, whatever else the lambda calls.
        if (calls.Contains(RequiredAuthorization.Policy))
            return RequiredAuthorization.Policy;
        return calls.Count > 0 && calls.All(c => c is not null) && calls.Contains(RequiredAuthorization.Authenticated)
            ? RequiredAuthorization.Authenticated
            : null;
    }

    /// <summary>
    /// What a method of <c>AuthorizationPolicyBuilder</c> adds: nothing (None), "authenticated",
    /// or a requirement of its own (Policy). Null for a method that is not known.
    /// </summary>
    private static RequiredAuthorization? Requirement(string builderMethod) => builderMethod switch
    {
        "AddAuthenticationSchemes" => RequiredAuthorization.None,
        "RequireAuthenticatedUser" => RequiredAuthorization.Authenticated,
        "RequireRole" or "RequireClaim" or "RequireUserName" or "RequireAssertion" or "AddRequirements" => RequiredAuthorization.Policy,
        _ => null,
    };

    /// <summary>The one value all agree on; null when one is unknown or they differ.</summary>
    private static RequiredAuthorization? Agree(IEnumerable<RequiredAuthorization?> values)
    {
        var distinct = values.Distinct().ToList();
        return distinct is [{ } only] ? only : null;
    }
}
