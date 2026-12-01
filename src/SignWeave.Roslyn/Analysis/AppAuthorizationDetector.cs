using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// The authorization settings that are set in the source but cannot be read (<c>SW2009</c>, #266).
/// Each counts as a policy of unknown content where it applies (ADR 0018, addendum).
/// </summary>
[Flags]
internal enum UnreadableAuthorization
{
    None = 0,

    /// <summary>A fallback policy: it guards the operations without authorization metadata.</summary>
    Fallback = 1,

    /// <summary>A <c>RequireAuthorization(…)</c> on the controllers or their route group, or a group that cannot be followed: metadata of every controller endpoint.</summary>
    Conventions = 2,

    /// <summary>A global <c>AuthorizeFilter</c>: combined with every action's attributes, and no endpoint metadata.</summary>
    Filters = 4,
}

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
/// followed; it is reported (SW2009) and counts as a policy of unknown content (#266): the
/// server answers 401 where it applies, so those operations are not taken as anonymous.
/// </summary>
internal static class AppAuthorizationDetector
{
    private const string AuthorizationOptions = "Microsoft.AspNetCore.Authorization.AuthorizationOptions";

    private const string AuthorizeFilter = "Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter";
    private const string AuthorizationPolicy = "Microsoft.AspNetCore.Authorization.AuthorizationPolicy";

    /// <summary>What is assumed for authorization that cannot be read (#266), for the text of SW2009.</summary>
    private const string TakenAsUnknown =
        "It is taken as authorization of unknown content: every operation it applies to, unless it is [AllowAnonymous], gets a 401 and a 403 arm and is not anonymous, "
        + "so the TypeScript adapter calls onUnauthorized for its 401. ";

    /// <summary>How to state what it requires, for the text of SW2009.</summary>
    private static string StateIt(string key)
        => $"Set responses.{key} in signweave.yaml to say what it requires: authenticated when only an authenticated user, policy when more, none when nothing.";

    /// <param name="compilation">The backend.</param>
    /// <param name="diagnostics">Receives SW2009 for a setting that is found but cannot be read.</param>
    /// <param name="fallback">The <c>responses.fallbackAuthorization</c> key; when set, the fallback policy in the source is not read.</param>
    /// <param name="controllers">
    /// The <c>responses.controllerAuthorization</c> key; when set, neither the convention on the
    /// controllers nor a global <c>AuthorizeFilter</c> is read: the key says what applies to every controller.
    /// </param>
    /// <returns>
    /// What the fallback policy, the convention on the controllers and MVC's global
    /// <c>AuthorizeFilter</c>s require. The filter is no endpoint metadata: the fallback policy
    /// still applies next to it (<c>GlobalAuthorizeFilterPremiseTests</c>). A setting that cannot
    /// be read requires <see cref="RequiredAuthorization.None"/> here and is in
    /// <c>Unreadable</c>: a hub reads the fallback policy without it.
    /// </returns>
    public static (RequiredAuthorization Fallback, RequiredAuthorization Controllers, RequiredAuthorization Filters, UnreadableAuthorization Unreadable) Detect(
        Compilation compilation,
        ICollection<SignWeaveDiagnostic> diagnostics,
        RequiredAuthorization? fallback,
        RequiredAuthorization? controllers)
    {
        if (fallback is not null && controllers is not null)
            return (fallback.Value, controllers.Value, RequiredAuthorization.None, UnreadableAuthorization.None);

        var found = Find(compilation);
        var unreadable = UnreadableAuthorization.None;

        if (fallback is null)
        {
            fallback = found.FallbackPolicies.Count == 0
                ? RequiredAuthorization.None
                : Agree(found.FallbackPolicies.Select(p => Policy(p, found)));
            if (fallback is null)
            {
                unreadable |= UnreadableAuthorization.Fallback;
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AppResponseSettingUnreadable,
                    "responses.fallbackAuthorization",
                    "A fallback policy is set, but what it requires could not be read where it is set (a policy built elsewhere, or set in several ways). "
                    + TakenAsUnknown
                    + StateIt("fallbackAuthorization")));
            }
        }

        var filters = RequiredAuthorization.None;
        if (controllers is null)
        {
            // A group that cannot be followed hides authorization only where some is seen: a
            // RequireAuthorization(…) on a route group. Without one nothing is assumed (#266).
            var unknownGroup = found.UnfollowableGroup && found.GroupRequiresAuthorization;
            var plainGroup = found.UnfollowableGroup && !found.GroupRequiresAuthorization;
            controllers = unknownGroup
                ? null
                : found.Conventions.Count == 0
                    ? RequiredAuthorization.None
                    : Agree(found.Conventions.Select(c => Convention(c, found, compilation)));
            var readFilters = found.UnreadableFilter ? null : Strictest(found.AuthorizeFilters.Select(read => read(found)));
            if (plainGroup && controllers is not null && readFilters is not null)
            {
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AppResponseSettingUnreadable,
                    "responses.controllerAuthorization",
                    "MapControllers() is called on a route group that comes from elsewhere (a parameter, a field), so whether the group requires authorization could not be read. "
                    + "No RequireAuthorization(…) on a route group is seen, so nothing is assumed: the operations without [Authorize] of their own are taken as anonymous, "
                    + "with no 401 or 403 arm from the group, and the TypeScript adapter does not call onUnauthorized for their 401. "
                    + StateIt("controllerAuthorization")));
            }
            if (controllers is null || readFilters is null)
            {
                var reasons = new List<string>();
                if (controllers is null)
                {
                    unreadable |= UnreadableAuthorization.Conventions;
                    reasons.Add(unknownGroup
                        ? "MapControllers() is called on a route group that comes from elsewhere (a parameter, a field), and RequireAuthorization(…) is called on a route group, so the group may require authorization that could not be read."
                        : "RequireAuthorization(…) is called on the controllers or on the route group they are mapped on, but what it requires could not be read from its arguments (a policy built elsewhere).");
                }
                else if (plainGroup)
                {
                    reasons.Add("MapControllers() is called on a route group that comes from elsewhere (a parameter, a field), so whether the group requires authorization could not be read.");
                }
                if (readFilters is null)
                {
                    unreadable |= UnreadableAuthorization.Filters;
                    reasons.Add("An AuthorizeFilter is added to MVC's global filters, but what it requires could not be read where it is added "
                        + "(a filter in a variable or from a method, a class derived from AuthorizeFilter, a policy built elsewhere, a helper that is not followed).");
                }
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.AppResponseSettingUnreadable,
                    "responses.controllerAuthorization",
                    "Authorization that applies to every controller is set up, but could not be read: " + string.Join(" ", reasons) + " "
                    + TakenAsUnknown
                    + StateIt("controllerAuthorization")));
                // The key's absence is no reason to drop what could be read.
                controllers ??= RequiredAuthorization.None;
            }
            filters = readFilters ?? RequiredAuthorization.None;
        }

        return (fallback ?? RequiredAuthorization.None, controllers.Value, filters, unreadable);
    }

    private sealed record Findings(
        Compilation Compilation,
        List<ExpressionSyntax> FallbackPolicies, List<ExpressionSyntax> DefaultPolicies, HashSet<InvocationExpressionSyntax> Conventions)
    {
        /// <summary>The controllers are mapped, in code that runs at startup, on a route group whose origin is not visible.</summary>
        public bool UnfollowableGroup { get; set; }

        /// <summary>
        /// <c>RequireAuthorization(…)</c> is called on a route group in code that runs at startup:
        /// with a group that cannot be followed, authorization is then seen and cannot be read.
        /// </summary>
        public bool GroupRequiresAuthorization { get; set; }

        /// <summary>What each global <c>AuthorizeFilter</c> requires, read once the default policy is known; null for one that cannot be read.</summary>
        public List<Func<Findings, RequiredAuthorization?>> AuthorizeFilters { get; } = [];

        /// <summary>An <c>AuthorizeFilter</c> is added where the filters cannot be read (a helper without a model).</summary>
        public bool UnreadableFilter { get; set; }
    }

    private static Findings Find(Compilation compilation)
    {
        var findings = new Findings(compilation, [], [], []);
        var seen = new HashSet<SyntaxNode>();
        // A route group that cannot be followed counts only where its code runs at startup (#266).
        var reachable = ServiceRegistrationDetector.ReachableCode(compilation)
            .GroupBy(r => r.Body.SyntaxTree)
            .ToDictionary(g => g.Key, g => g.Select(r => r.Body.Span).ToList());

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
                if (member.Name.Identifier.ValueText == "RequireAuthorization"
                    && semanticModel.GetTypeInfo(member.Expression).Type is { Name: "RouteGroupBuilder" }
                    && HubRouteDetector.Runs(invocation, reachable))
                {
                    findings.GroupRequiresAuthorization = true;
                }
                switch (member.Name.Identifier.ValueText)
                {
                    // The controllers are mapped on something: a route group hands its
                    // conventions down to them.
                    case "MapControllers" or "MapDefaultControllerRoute" or "MapControllerRoute" or "MapAreaControllerRoute":
                        ReadGroup(member.Expression, semanticModel, onLocals, findings, HubRouteDetector.Runs(invocation, reachable));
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
                        if (AppResponsesDetector.ConfiguresMvcOptions(member, invocation, semanticModel))
                        {
                            foreach (var body in arguments.SelectMany(a => ConfigurationLambda.Bodies(a.Expression, semanticModel)))
                            {
                                if (seen.Add(body))
                                    ReadAuthorizeFilters(body, compilation, findings);
                            }
                            break;
                        }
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
    /// The <c>AuthorizeFilter</c>s added to MVC's filters in an options body (#266):
    /// <c>Filters.Add(new AuthorizeFilter(…))</c>, <c>Add&lt;AuthorizeFilter&gt;()</c>,
    /// <c>Add(typeof(AuthorizeFilter))</c>, also <c>Insert</c>. MVC evaluates such a filter for every
    /// action without <c>[AllowAnonymous]</c>, its policy combined with the action's attributes.
    /// What is understood: no argument (the default policy), a policy name, and a policy written
    /// where the filter is made. Anything else, a class derived from the filter included, cannot
    /// be read.
    /// </summary>
    private static void ReadAuthorizeFilters(SyntaxNode body, Compilation compilation, Findings findings)
    {
        if (ConfigurationLambda.ModelFor(body, compilation) is not { } semanticModel)
        {
            findings.UnreadableFilter |= body.ToString().Contains("AuthorizeFilter", StringComparison.Ordinal);
            return;
        }

        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Name: var name, Expression: var collection }
                || name.Identifier.ValueText is not ("Add" or "Insert")
                || !AppResponsesDetector.IsFilterCollection(collection, semanticModel))
            {
                continue;
            }

            // Add<TFilter>() and Add(typeof(TFilter)): the filter is made by its constructor without arguments.
            var arguments = call.ArgumentList.Arguments;
            var filter = arguments.ElementAtOrDefault(name.Identifier.ValueText == "Insert" ? 1 : 0)?.Expression;
            var created = name is GenericNameSyntax { TypeArgumentList.Arguments: [var typeArgument] }
                ? semanticModel.GetTypeInfo(typeArgument).Type
                : filter is TypeOfExpressionSyntax typeOf ? semanticModel.GetTypeInfo(typeOf.Type).Type : null;
            if (created is not null)
            {
                if (IsAuthorizeFilter(created, exactly: false))
                    findings.AuthorizeFilters.Add(IsAuthorizeFilter(created, exactly: true) ? DefaultPolicy : _ => null);
                continue;
            }

            if (filter is null || !IsAuthorizeFilter(semanticModel.GetTypeInfo(filter).Type, exactly: false))
                continue;
            if (filter is not BaseObjectCreationExpressionSyntax creation || !IsAuthorizeFilter(semanticModel.GetTypeInfo(filter).Type, exactly: true))
            {
                findings.AuthorizeFilters.Add(_ => null);
                continue;
            }

            findings.AuthorizeFilters.Add(creation.ArgumentList?.Arguments switch
            {
                null or { Count: 0 } => DefaultPolicy,
                // A policy's name: not resolved, a requirement as [Authorize(Policy = …)] is (ADR 0018).
                [var only] when semanticModel.GetConstantValue(only.Expression) is { HasValue: true, Value: string }
                    => _ => RequiredAuthorization.Policy,
                [var only] when semanticModel.GetTypeInfo(only.Expression).Type?.ToDisplayString() == AuthorizationPolicy
                    => found => Policy(only.Expression, found),
                // The attributes' data (IEnumerable<IAuthorizeData>) or something else.
                _ => _ => null,
            });
        }
    }

    private static bool IsAuthorizeFilter(ITypeSymbol? type, bool exactly)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == AuthorizeFilter)
                return true;
            if (exactly)
                return false;
        }
        return false;
    }

    /// <summary>The strictest of what several filters require, which MVC combines; null when one cannot be read.</summary>
    private static RequiredAuthorization? Strictest(IEnumerable<RequiredAuthorization?> values)
    {
        var all = values.ToList();
        return all.Any(v => v is null) ? null : all.Select(v => v!.Value).DefaultIfEmpty(RequiredAuthorization.None).Max();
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
    /// comes from where it cannot be followed is noted, where the call runs at startup
    /// (<paramref name="runs"/>): a helper nobody calls maps nothing.
    /// </summary>
    private static void ReadGroup(
        ExpressionSyntax receiver, SemanticModel semanticModel, ILookup<ISymbol, InvocationExpressionSyntax> onLocals, Findings findings, bool runs)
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
                    if (runs && semanticModel.GetTypeInfo(identifier).Type is { Name: "RouteGroupBuilder" })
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
