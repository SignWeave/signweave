using SignWeave.Core.Diagnostics;
using SignWeaveDescriptor = SignWeave.Core.Diagnostics.DiagnosticDescriptor;
using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;
using SignWeave.Routing;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps an MVC controller class to a <see cref="RestResource"/> with all of
/// its <see cref="RestOperation"/>s.
/// </summary>
internal static class RestExtractor
{
    private const string FromBodyAttributeFullName = "Microsoft.AspNetCore.Mvc.FromBodyAttribute";
    private const string FromRouteAttributeFullName = "Microsoft.AspNetCore.Mvc.FromRouteAttribute";
    private const string FromQueryAttributeFullName = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string FromHeaderAttributeFullName = "Microsoft.AspNetCore.Mvc.FromHeaderAttribute";

    public static RestResource? Extract(
        INamedTypeSymbol controller,
        TypeRegistry registry,
        FilterContext filter,
        bool lowercaseUrls = false,
        ICollection<SignWeaveDiagnostic>? diagnostics = null,
        ICollection<string>? httpJsonOperations = null,
        AppResponses? appResponses = null,
        bool suppressAsyncSuffix = true,
        ServiceRegistrations? services = null,
        OperationClassifier? classifier = null,
        SemanticModels? models = null,
        ICollection<GlobalResponse>? reachedGlobals = null,
        Lazy<SharedRoutes>? sharedRoutes = null)
    {
        classifier ??= OperationClassifier.None;
        sharedRoutes ??= new Lazy<SharedRoutes>(() => SharedRoutes.Of([controller], suppressAsyncSuffix));
        appResponses ??= AppResponses.None;
        services ??= ServiceRegistrations.None;
        // Apply filter: skip excluded controllers entirely.
        var decision = filter.Resolve(controller);
        if (!decision.IsIncluded)
            return null;

        // The controller segment is the class name with "Controller" suffix stripped: the client's name.
        var controllerSegment = controller.Name.EndsWith("Controller", StringComparison.Ordinal)
            ? controller.Name[..^"Controller".Length]
            : controller.Name;

        // If [ClientRename] is set, use it for the client name; otherwise fall back to the segment.
        var name = decision.RenamedTo ?? controllerSegment;

        // The [Route] of the nearest class that has one, and the actions of every class (#47).
        var rawPrefix = ControllerActions.RoutePrefix(controller) ?? string.Empty;
        // The prefix with its route tokens replaced (#57). With a token whose value depends on the
        // action ([action], or an [area] the controller has none for) the resource has no prefix,
        // and every operation has its whole path.
        var (controllerPrefix, needsAction) = RouteTokens.Replace(rawPrefix, RouteTokens.Values(controller, action: null, suppressAsyncSuffix));
        var routes = new RouteContext(rawPrefix, needsAction.Count > 0 ? null : controllerPrefix, lowercaseUrls, suppressAsyncSuffix);
        var routePrefix = routes.Prefix is null ? string.Empty : routes.Cased(routes.Prefix);

        var actions = new List<BuiltAction>();
        foreach (var member in ControllerActions.Methods(controller))
        {
            // What an action reports is kept with it: an action that is left out for what the
            // other actions are reports nothing.
            var reported = new List<SignWeaveDiagnostic>();
            var operationLabel = $"{name}.{member.Name}";
            // The global arms of scope: answered the operation gets, counted only for an action that stays.
            var reached = new List<GlobalResponse>();
            var built = TryBuildOperation(member, controller, registry, routes, routePrefix, filter, decision, appResponses, services, classifier, models,
                report: (descriptor, message) => reported.Add(new SignWeaveDiagnostic(descriptor, operationLabel, message)), reached);
            // What the action's classification says, under the label of this target's run (ADR 0039).
            foreach (var diagnostic in classifier.About(controller, member, operationLabel))
                diagnostics?.Add(diagnostic);
            if (built is var (operation, writesBody, isRenamed))
            {
                // Without a body there is no content type, and the request may reach the other action (#337).
                if (operation.Body is { IsOptional: true } body
                    && sharedRoutes.Value.IsShared(controller, member, operation.Method, FullRoute(routePrefix, operation.Path)))
                {
                    operation = operation with { Body = body with { IsOptional = false } };
                }
                // A query someone classified against its HTTP method's default, which the TanStack
                // Query building blocks cannot cache (ADR 0041). A query by its method gets no entry
                // silently, also where an attribute or a pattern repeats the default (SW2034, SW5005):
                // removing that, as those warnings advise, changes nothing here.
                if (filter.GeneratesTanStackQuery && operation.Kind == SignWeave.Core.IR.OperationKind.Query
                    && classifier.KindOf(controller, member) == SignWeave.Core.IR.OperationKind.Query
                    && OperationKinds.ByMethod(operation.Method) == SignWeave.Core.IR.OperationKind.Mutation
                    && !OperationKinds.IsCacheable(operation))
                {
                    reported.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.QueryWithoutCacheEntry,
                        operationLabel,
                        NoCacheEntryMessage(operation)));
                }
                // Whether the bodies of an arm can be told apart is known once the model is (#269).
                registry.OperationLabels[operation.Responses] = operationLabel;
                actions.Add(new BuiltAction(member, operation, writesBody, isRenamed, operationLabel, reported, reached));
            }
            else
            {
                // An action that is no operation says why itself.
                foreach (var diagnostic in reported)
                    diagnostics?.Add(diagnostic);
            }
        }

        // Of the actions for one HTTP method and route a client reaches one at most, and
        // overloads get names of their own (#58).
        actions = WithOneActionPerRoute(actions, name, routePrefix, diagnostics);
        var (names, numbered) = OperationNames.Resolve(actions
            .Select(a => new OperationNames.Action(
                a.Method.Name, a.IsRenamed ? a.Operation.Name : null, a.Operation.Method, FullRoute(routePrefix, a.Operation.Path), Signature(a.Method)))
            .ToList());
        foreach (var group in numbered)
        {
            var renamed = string.Join(", ", group.Members
                .OrderBy(i => names[i], StringComparer.Ordinal)
                .Select(i => $"{Shown(actions[i], routePrefix)} is {names[i]}"));
            diagnostics?.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.OverloadsNumbered,
                $"{name}.{group.MethodName}",
                $"The overloads of {group.MethodName} are named by what distinguishes their routes, but {string.Join(" and ", group.Taken.Select(taken => $"'{taken}'"))} "
                + $"is the name of another action of the controller. They are numbered instead: {renamed}. "
                + "A name can change when routes or actions are added; [ClientRename(\"…\")] on an action pins it."));
        }

        var operations = new List<RestOperation>();
        for (var i = 0; i < actions.Count; i++)
        {
            var action = actions[i];
            operations.Add(action.Operation with { Name = names[i] });
            foreach (var diagnostic in action.Reported)
                diagnostics?.Add(diagnostic);
            foreach (var global in action.ReachedGlobals)
                reachedGlobals?.Add(global);
            // An IResult writes its body with the HTTP JSON options, not AddJsonOptions (#138, ADR 0025).
            // Only the bodies the action writes itself count: a global arm's body is not its own.
            if (ReturnsHttpResult(action.Method.ReturnType) && action.WritesBody)
                httpJsonOperations?.Add(action.Label);
        }

        operations = operations.OrderBy(o => o.Name, StringComparer.Ordinal).ToList();

        // A property of the controller that is bound from the request is read for every action,
        // and validated like a parameter. It is not modelled: no method has a parameter for it.
        // That is said, per property, instead of leaving the caller to find out (#214).
        if (operations.Count > 0)
        {
            foreach (var (property, source) in BoundProperties(controller))
            {
                diagnostics?.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.BoundControllerProperty,
                    $"{name}.{property.Name}",
                    $"The controller binds its property '{property.Name}' from the request ({source}), for every action. "
                    + "The client's methods have no parameter for a bound controller property, so a caller cannot send the value; "
                    + "where the property is required or validated, [ApiController] answers a request without a valid one with 400, and no arm of the operations stands for that. "
                    + "Read the value as a parameter of the actions that need it."));
            }
        }

        return new RestResource
        {
            Name = name,
            RoutePrefix = routePrefix,
            Operations = operations,
            Filter = filter.ToMetadata(decision),
        };
    }

    /// <summary>
    /// The public properties of the controller and its base classes that MVC binds from the
    /// request: those with an attribute that names a source (<c>[FromQuery]</c>,
    /// <c>[FromRoute]</c>, <c>[FromHeader]</c>, <c>[FromBody]</c>, <c>[FromForm]</c>) or with
    /// <c>[BindProperty]</c>, and every settable one of a class under <c>[BindProperties]</c>.
    /// Sorted by name, each with the attribute that binds it.
    /// </summary>
    private static IEnumerable<(IPropertySymbol Property, string Source)> BoundProperties(INamedTypeSymbol controller)
    {
        const string BindingSource = "Microsoft.AspNetCore.Mvc.ModelBinding.IBindingSourceMetadata";
        const string BindProperty = "Microsoft.AspNetCore.Mvc.BindPropertyAttribute";
        const string BindProperties = "Microsoft.AspNetCore.Mvc.BindPropertiesAttribute";

        var found = new SortedDictionary<string, (IPropertySymbol, string)>(StringComparer.Ordinal);
        for (var type = controller; type is { SpecialType: not SpecialType.System_Object }; type = type.BaseType)
        {
            // The framework's own controller classes have nothing a backend binds.
            if (type.DeclaringSyntaxReferences.Length == 0)
                continue;

            var all = type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == BindProperties);
            foreach (var property in type.GetMembers().OfType<IPropertySymbol>())
            {
                if (property is not { DeclaredAccessibility: Accessibility.Public, IsStatic: false } || found.ContainsKey(property.Name))
                    continue;

                var binding = property.GetAttributes().FirstOrDefault(a => a.AttributeClass is { } attribute
                    && !ServerOnlyFilter.IsServiceAttribute(attribute)
                    && (attribute.ToDisplayString() == BindProperty || attribute.AllInterfaces.Any(i => i.ToDisplayString() == BindingSource)));
                if (binding?.AttributeClass is { } bound)
                    found[property.Name] = (property, $"[{TrimAttribute(bound.Name)}]");
                else if (all && property.SetMethod is { DeclaredAccessibility: Accessibility.Public })
                    found[property.Name] = (property, "[BindProperties] on the class");
            }
        }
        return found.Values;

        static string TrimAttribute(string name) => name.EndsWith("Attribute", StringComparison.Ordinal) ? name[..^"Attribute".Length] : name;
    }

    /// <summary>What decides the routes of a controller's actions.</summary>
    /// <param name="RawPrefix">The controller's <c>[Route]</c> template as written.</param>
    /// <param name="Prefix">
    /// <paramref name="RawPrefix"/> with its tokens replaced, as written otherwise; null when a
    /// token's value depends on the action.
    /// </param>
    /// <param name="LowercaseUrls"><c>routeOptions.lowercaseUrls</c>.</param>
    /// <param name="SuppressAsyncSuffix"><c>routeOptions.suppressAsyncSuffixInActionNames</c>.</param>
    private sealed record RouteContext(string RawPrefix, string? Prefix, bool LowercaseUrls, bool SuppressAsyncSuffix)
    {
        /// <summary>
        /// The template as the client writes it: with <c>lowercaseUrls</c> its text in lower case,
        /// a token's value included. A placeholder stays as written, so its name still matches
        /// the parameter's (<c>{orderId}</c>).
        /// </summary>
        public string Cased(string template)
            => LowercaseUrls
                ? string.Concat(RouteTemplate.Parse(template).Select(part => part.ParameterName is null ? part.Text.ToLowerInvariant() : part.Text))
                : template;
    }

    /// <summary>An action that became an operation, with what the extraction of its controller still needs of it.</summary>
    private sealed record BuiltAction(
        IMethodSymbol Method, RestOperation Operation, bool WritesBody, bool IsRenamed, string Label, IReadOnlyList<SignWeaveDiagnostic> Reported,
        IReadOnlyList<GlobalResponse> ReachedGlobals);

    /// <summary>
    /// Settles the actions of one HTTP method whose routes match the same paths (#58): a client
    /// reaches one of them at most.
    /// <list type="bullet">
    ///   <item>Told apart by <c>[Consumes]</c>: the one that takes what a client sends stays,
    ///   the others are left out (<c>SW2018</c>).</item>
    ///   <item>Told apart by nothing: a request for the route fails in the framework with an
    ///   ambiguous match, whichever was meant, so none of them is an operation (<c>SW2010</c>).</item>
    ///   <item>Possibly told apart by something that is not read: the first stays, and a warning
    ///   says that the others have no method (<c>SW2017</c>).</item>
    /// </list>
    /// </summary>
    /// <remarks>
    /// Routes match the same paths when they differ in nothing but the case of their text and the
    /// names of their placeholders: <c>items/{id}</c> and <c>Items/{key}</c>. Constraints, an
    /// optional marker and a default value make two routes different ones, although some paths
    /// may still match both.
    /// </remarks>
    private static List<BuiltAction> WithOneActionPerRoute(
        List<BuiltAction> actions, string resourceName, string routePrefix, ICollection<SignWeaveDiagnostic>? diagnostics)
    {
        var leftOut = new HashSet<BuiltAction>(ReferenceEqualityComparer.Instance);
        void Report(SignWeaveDescriptor descriptor, BuiltAction subject, string message)
            => diagnostics?.Add(new SignWeaveDiagnostic(descriptor, $"{resourceName}.{subject.Method.Name}", message));
        string Methods(IEnumerable<BuiltAction> group)
            => string.Join(" and ", group.Select(a => $"{a.Method.Name}({Signature(a.Method)})").Order(StringComparer.Ordinal));

        var sameRoute = actions
            .GroupBy(a => a.Operation.Method + " " + RouteShape(FullRoute(routePrefix, a.Operation.Path)), StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (var group in sameRoute)
        {
            var route = Shown(group.First(), routePrefix);
            var candidates = group.ToList();

            // [Consumes] tells actions apart by the content type of the request. A client sends
            // one: JSON, or a multipart form. The action for it is the one that names it, else
            // the ones that name none; the others are out of the client's reach.
            if (candidates.Any(a => Consumed(a.Method) is not null))
            {
                bool ConsumesWhatIsSent(BuiltAction a) => Consumed(a.Method) is { } types && types.Any(type => IsSentAs(a.Operation, type));
                var reached = candidates.Any(ConsumesWhatIsSent)
                    ? candidates.Where(ConsumesWhatIsSent).ToList()
                    : candidates.Where(a => Consumed(a.Method) is null).ToList();
                foreach (var other in candidates.Except(reached))
                {
                    leftOut.Add(other);
                    var consumed = Consumed(other.Method) is { } types ? $"a request with the content type {string.Join(" or ", types)}" : "a request with another content type";
                    Report(
                        DiagnosticCatalog.OverloadNotReached,
                        other,
                        $"{other.Method.Name}({Signature(other.Method)}) answers {route} for {consumed} ([Consumes]). "
                        + $"The client sends {(other.Operation.Form is null ? "JSON" : "a multipart form")}, which another action of that route takes"
                        + (reached.Count > 0 ? $" ({Methods(reached)})" : string.Empty)
                        + ", so the action cannot be reached and is left out of the client. Give it a route of its own.");
                }
                candidates = reached;
            }

            if (candidates.Count < 2)
                continue;

            // Something the extractor does not know may tell them apart: an action constraint,
            // or an endpoint policy such as an API version. The first is the client's.
            if (candidates.Any(a => MayBeToldApart(a.Method)))
            {
                foreach (var other in candidates.Skip(1))
                    leftOut.Add(other);
                Report(
                    DiagnosticCatalog.ActionsNotToldApart,
                    candidates[0],
                    $"The actions {Methods(candidates)} all answer {route}, and an attribute on one of them may tell them apart in a way that is not read "
                    + $"(an action constraint, or an endpoint policy such as an API version). The client has a method for the first, {candidates[0].Method.Name}({Signature(candidates[0].Method)}), "
                    + "and none for the others. Give them different routes, or leave out with [ClientExclude] the ones a client is not to call.");
                continue;
            }

            foreach (var action in candidates)
                leftOut.Add(action);
            Report(
                DiagnosticCatalog.IndistinguishableActions,
                candidates[0],
                $"The actions {Methods(candidates)} all answer {route}. ASP.NET Core cannot tell them apart and fails every request for that route with an ambiguous match, "
                + "so none of them is a method of the client. Give them different routes or HTTP methods.");
        }

        return actions.Where(a => !leftOut.Contains(a)).ToList();
    }

    /// <summary>The operation's HTTP method and whole route, e.g. <c>GET /api/items/{id}</c>.</summary>
    private static string Shown(BuiltAction action, string routePrefix)
        => $"{action.Operation.Method.ToString().ToUpperInvariant()} /{FullRoute(routePrefix, action.Operation.Path)}";

    /// <summary>The content types of the action's <c>[Consumes]</c>; null without one.</summary>
    private static IReadOnlyList<string>? Consumed(IMethodSymbol method)
    {
        const string ConsumesAttribute = "Microsoft.AspNetCore.Mvc.ConsumesAttribute";
        var consumes = InheritedAttributes.Of(method).FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == ConsumesAttribute);
        return consumes?.ConstructorArguments
            .SelectMany(argument => argument.Kind == TypedConstantKind.Array ? argument.Values.Select(v => v.Value) : [argument.Value])
            .OfType<string>()
            .ToList();
    }

    /// <summary>Whether a client sends the operation's request with that content type: JSON, or a multipart form.</summary>
    private static bool IsSentAs(RestOperation operation, string contentType)
    {
        var mediaType = contentType.Split(';')[0].Trim();
        return operation.Form is not null
            ? mediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            : mediaType.EndsWith("/json", StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Whether the action has an attribute that may tell it apart from another action of the
    /// same route in a way the extractor does not read: one MVC selects actions by
    /// (<c>IActionConstraintMetadata</c>), or one of a namespace or an assembly for routing or
    /// versioning, such as <c>[Host]</c> or an API version. <c>[Consumes]</c> is read.
    /// </summary>
    private static bool MayBeToldApart(IMethodSymbol method)
    {
        const string ActionConstraint = "Microsoft.AspNetCore.Mvc.ActionConstraints.IActionConstraintMetadata";
        const string RouteTemplateProvider = "Microsoft.AspNetCore.Mvc.Routing.IRouteTemplateProvider";
        const string ConsumesAttribute = "Microsoft.AspNetCore.Mvc.ConsumesAttribute";
        static bool Names(string? text) => text is not null
            && (text.Contains("Versioning", StringComparison.OrdinalIgnoreCase) || text.Contains("Routing", StringComparison.OrdinalIgnoreCase));

        return InheritedAttributes.Of(method).Any(a => a.AttributeClass is { } type
            && type.ToDisplayString() != ConsumesAttribute
            && !type.AllInterfaces.Any(i => i.ToDisplayString() == RouteTemplateProvider)
            && (type.AllInterfaces.Any(i => i.ToDisplayString() == ActionConstraint)
                || Names(type.ContainingNamespace?.ToDisplayString())
                || Names(type.ContainingAssembly?.Name)));
    }

    /// <summary>
    /// What two routes have in common when every path that matches one matches the other: the
    /// text in lower case, and of each placeholder what restricts it, without its name.
    /// </summary>
    internal static string RouteShape(string route)
        => string.Concat(RouteTemplate.Parse(route).Select(part => part.ParameterName is null
            ? part.Text.ToLowerInvariant()
            : "{" + (part.IsCatchAll ? "*" : "") + string.Join(":", part.Constraints ?? []).ToLowerInvariant()
                + (part.IsOptional ? "?" : "") + (part.HasDefault ? "=" : "") + "}"));

    /// <summary>The whole route template of an operation: the controller's prefix and its own path, or its absolute path alone.</summary>
    internal static string FullRoute(string routePrefix, string path)
        => string.Join("/", new[] { path.StartsWith('/') ? string.Empty : routePrefix.Trim('/'), path.Trim('/') }.Where(part => part.Length > 0));

    /// <summary>The method's parameter types, as C# writes them.</summary>
    private static string Signature(IMethodSymbol method)
        => string.Join(", ", method.Parameters.Select(p => p.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));

    /// <summary>
    /// The warnings about what only a call sends: a form, a body, headers, a service that could
    /// be a body. A streaming operation is a URL only (#272), so it does not report them.
    /// </summary>
    private static readonly HashSet<SignWeaveDescriptor> RequestOnly =
    [
        DiagnosticCatalog.FormFieldOmitted,
        DiagnosticCatalog.ServiceNotProven,
        DiagnosticCatalog.HeaderParameterOmitted,
        DiagnosticCatalog.HeaderNotSettableInBrowser,
        DiagnosticCatalog.BodyOnGet,
    ];

    /// <summary>
    /// The operation of an action, or null when the method is none or is excluded.
    /// <c>WritesBody</c> says whether an arm the action declares itself has a body, and
    /// <c>IsRenamed</c> whether its name is one <c>[ClientRename]</c> gives it.
    /// </summary>
    private static (RestOperation Operation, bool WritesBody, bool IsRenamed)? TryBuildOperation(
        IMethodSymbol method,
        INamedTypeSymbol controller,
        TypeRegistry registry,
        RouteContext routes,
        string routePrefix,
        FilterContext filter,
        FilterDecision classDecision,
        AppResponses appResponses,
        ServiceRegistrations services,
        OperationClassifier classifier,
        SemanticModels? models,
        Action<SignWeaveDescriptor, string>? report,
        ICollection<GlobalResponse>? reachedGlobals = null)
    {
        // The action's routes: what its [Route] and HTTP method attributes make together (#227).
        // An override without a route attribute of its own has those of the method it overrides (#47).
        // A template starting with "/" or "~/" is absolute: it replaces the controller's [Route]
        // prefix. The leading "/" stays as the marker the emitters honour; "~/" means the same.
        var actionRoutes = ControllerActions.Routes(method)
            .Select(r => r with { Template = r.Template.StartsWith("~/", StringComparison.Ordinal) ? r.Template[1..] : r.Template })
            .ToList();

        // Conventional routing is not read (#230): without a template on the action, the
        // controller or a base class, attribute routing does not reach the action, and where a
        // conventional route does is in the application's code. A template counts when it is
        // there, also an empty one. An action with an HTTP method attribute looks like one a
        // client calls and is reported; any other is none of the client's, silently as before.
        if (ControllerActions.RoutePrefix(controller) is null && !ControllerActions.HasTemplate(method))
        {
            if (actionRoutes.Any(r => r.Method is not null) && filter.ResolveMember(method, classDecision).IsIncluded)
            {
                report?.Invoke(
                    DiagnosticCatalog.ConventionalRouteNotRead,
                    "The action has no route template, and neither has its controller or a base class, so only a conventional route "
                    + "(MapControllerRoute, e.g. {controller}/{action}) reaches it. Conventional routes are not read: the action is left out of the client. "
                    + "Give the controller or the action a route attribute ([Route(\"…\")], [HttpPost(\"…\")]).");
            }

            return null;
        }

        // Apply the method-level filter: a [ClientExclude] on this action (or an inherited
        // class-level exclude) skips it entirely — mirroring how an excluded controller returns
        // null. Since generators iterate resource.Operations directly, skipping here is what
        // actually removes the action from the emitted client.
        var operationDecision = filter.ResolveMember(method, classDecision);
        if (!operationDecision.IsIncluded)
            return null;

        // The route tokens of the action's template and of the controller's prefix (#57). A
        // prefix whose tokens depend on the action is part of the operation's own path, which
        // is then absolute.
        var tokens = RouteTokens.Values(controller, method, routes.SuppressAsyncSuffix);
        (string Path, string Whole, IReadOnlyList<string> Unresolved) Resolved(ControllerActions.ActionRoute r)
        {
            var (ownPath, unresolvedTokens) = RouteTokens.Replace(r.Template, tokens);
            var whole = ownPath;
            if (!ownPath.StartsWith('/'))
            {
                var (prefix, unresolvedInPrefix) = RouteTokens.Replace(routes.RawPrefix, tokens);
                unresolvedTokens = [.. unresolvedInPrefix, .. unresolvedTokens];
                whole = FullRoute(prefix, ownPath);
                if (prefix != routes.Prefix)
                    ownPath = "/" + whole;
            }
            return (ownPath, whole, unresolvedTokens);
        }

        string At(ControllerActions.ActionRoute r) => "/" + routes.Cased(Resolved(r).Whole).TrimStart('/');
        string Shown(ControllerActions.ActionRoute r) => $"{r.Method ?? "any method"} {At(r)}";

        // One client method per action, for its first route (ADR 0028): the one a client can
        // send, with an HTTP method the client knows.
        var known = actionRoutes.Where(r => r.Method is not null && Enum.TryParse<RestMethod>(r.Method, ignoreCase: true, out _)).ToList();
        if (known.Count == 0)
        {
            report?.Invoke(
                DiagnosticCatalog.ActionWithoutHttpMethod,
                actionRoutes.All(r => r.Method is null)
                    ? $"The action has no HTTP method attribute, so it answers every HTTP method at {At(actionRoutes[0])} "
                      + "and nothing says which one a client is to send. It is left out of the client. Add [HttpGet], [HttpPost] or the attribute of the method it is for."
                    : $"The action answers {string.Join(", ", actionRoutes.Select(Shown))}: no HTTP method a generated client sends. It is left out of the client.");
            return null;
        }

        var route = known[0];
        var httpMethod = (RestMethod?)Enum.Parse<RestMethod>(route.Method!, ignoreCase: true);
        var (path, wholeRoute, unresolved) = Resolved(route);
        if (unresolved.Count > 0)
        {
            // MVC refuses to start with such a template, so a token that is left over is one
            // whose value is not known here. The path would be wrong; the action is left out.
            var names = string.Join(", ", unresolved.Distinct(StringComparer.OrdinalIgnoreCase).Select(token => $"[{token}]"));
            report?.Invoke(
                DiagnosticCatalog.RouteTokenUnresolved,
                $"The route '{wholeRoute}' has the token {names}, whose value is not known, "
                + "so the action is left out of the client. [controller] and [action] always have a value, and [area] has the one of [Area(\"…\")] "
                + "on the action, the controller or a base class; a token of another route value attribute is not read. "
                + "Add the [Area], or write the value into the template.");
            return null;
        }
        path = routes.Cased(path);

        // An action that visibly streams (#268), as its signature and attributes show, cannot be
        // called by a client: the clients do not support streams, and calling it later is new
        // rather than a call whose result changes. It keeps what forms its URL, which every
        // target hands out (#272). One that only its code makes a stream (Response.Body of a
        // Task action) is not seen.
        var isStreaming = false;
        if (StreamsItsResponse(method, controller) is { } streamed)
        {
            isStreaming = true;
            var url = $"/{FullRoute(routePrefix, path)}";
            report?.Invoke(
                DiagnosticCatalog.StreamingResponse,
                $"The action {method.Name} streams its response ({streamed}), which the generated client cannot read: "
                + $"the client has its URL but cannot call it. Read the stream on that URL ({url}): "
                + (filter.Adapter == SignWeave.Config.Adapters.DotNet
                    ? "the operation's …Url method gives it, for HttpClient and SseParser (System.Net.ServerSentEvents)."
                    : "the url of the operation's member gives it, for an EventSource or fetch."));

            // Only the URL is kept: what only a call would send (a body, a form, headers) is no
            // concern of the client's, so it is not warned about. Route and query warnings stay.
            var all = report;
            report = all is null ? null : (descriptor, message) =>
            {
                if (!RequestOnly.Contains(descriptor))
                    all(descriptor, message);
            };
        }

        if (actionRoutes.Count > 1)
        {
            report?.Invoke(
                DiagnosticCatalog.FurtherRoutes,
                $"The action has {actionRoutes.Count} routes. The client method is for the first, {Shown(route)}; "
                + $"it does not call {string.Join(", ", actionRoutes.Where(r => r != route).Select(Shown))}.");
        }

        // A form-bound action sends multipart/form-data (#132, ADR 0026).
        var form = FormFields.Read(method, registry);
        foreach (var member in form?.Omitted ?? [])
        {
            report?.Invoke(
                DiagnosticCatalog.FormFieldOmitted,
                $"'{member.Path}' {member.Reason}, so it is left out of the form. {member.Advice}");
        }

        // The DTO is sent without a prefix, though only a binder from a provider reads it so (#294).
        foreach (var (parameter, key) in form?.KeyIsItsName ?? [])
        {
            report?.Invoke(
                DiagnosticCatalog.FormKeyIsParameterName,
                $"The form DTO '{parameter.Name}' is sent as '{key}=…', its only key, which is the parameter's name. "
                + $"MVC's own binding reads the DTO behind that name there ('{parameter.Name}.{key}') and binds nothing from '{key}', "
                + "unless a model binder registered through a provider reads the key. "
                + "Rename the parameter or the member, or put [ModelBinder(typeof(…))] on the type or the parameter, where SignWeave can see it.");
        }

        // A form value the client has no rule for is not sent as its String() (#290): a
        // dictionary goes as indexed pairs, anything else a form can't carry is left out.
        if (form is { Fields: var formFields })
        {
            var kept = new List<FormField>();
            foreach (var field in formFields)
            {
                // An object sent member by member (#294) is no value of its own.
                var why = field is { Kind: FormFieldKind.Value, Members: null } && !ComplexTypes.IsReadFromText(field.Type)
                    ? QueryObjects.WhyNotSent(field.Type, registry, inForm: true)
                    : null;
                if (why is null)
                {
                    kept.Add(field);
                    continue;
                }

                report?.Invoke(
                    DiagnosticCatalog.FormFieldOmitted,
                    $"'{field.Property?.Name ?? field.Name}' {why}, so it is left out of the form. "
                    + "Send its values as separate form fields, or post JSON.");
            }
            form = form with { Fields = kept };
        }

        // Model binding has no binder for a memory type of bytes (#171).
        foreach (var message in MemoryParameters.Unbound(method))
            report?.Invoke(DiagnosticCatalog.MemoryTypeNotBound, message);

        // The controller's prefix has placeholders too, unless an absolute template replaces it.
        var routeParamNames = ExtractRouteParamNames(path.StartsWith('/') ? path : routePrefix + "/" + path);
        // The route values every action has besides its placeholders (#230).
        string[] routeValues = HasArea(controller) ? ["action", "controller", "area"] : ["action", "controller"];

        var routeParts = RouteTemplate.Parse(path.StartsWith('/') ? path : routePrefix + "/" + path);
        var isApiController = IsApiController(controller);
        // Whether the action reads something whose refusal by model binding is an arm of its
        // result: [ApiController] answers such a request itself, with 400 (ADR 0035).
        var canBeRefused = form is not null;
        var parameters = new List<RestParameter>();
        // The query parameters as model binding reads them: their keys, and the objects among them.
        var queryBindings = new List<(int Index, string BinderName, QueryObject? Object)>();
        RestBody? body = null;
        // The parameter the body is, and whether [ApiController] inferred that or [FromBody] says it.
        (IParameterSymbol Parameter, bool IsInferred)? bodyParameter = null;
        // What is reported for an inferred body, once it is known that the operation stays.
        var unfilled = new List<string>();
        var reportedPlaceholders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // The injected services whose type a request could supply as well (#229).
        var injectedData = new List<IParameterSymbol>();
        // The headers the parameters so far are sent as (#240). A header's name has no case.
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var param in method.Parameters)
        {
            if (form?.Parameters.Contains(param) == true || ServerOnlyFilter.IsServerOnly(param) || ServerOnlyFilter.IsInjectedService(param))
                continue;

            // A service of a concrete type, which the container knows by its registration (#229).
            if (ServerOnlyFilter.IsRegisteredService(param, isApiController, services, out var doubt, out var couldBeBody))
            {
                if (couldBeBody)
                    injectedData.Add(param);
                continue;
            }
            if (doubt is not null)
                report?.Invoke(DiagnosticCatalog.ServiceNotProven, doubt);

            // [FromBody]?
            if (HasAttribute(param, FromBodyAttributeFullName))
            {
                canBeRefused = true;
                bodyParameter = (param, IsInferred: false);
                body = JsonBody(param, registry);
                continue;
            }

            // Explicit [From*] attributes win.
            RestParameterLocation? location = null;
            if (HasAttribute(param, FromRouteAttributeFullName))
                location = RestParameterLocation.Path;
            else if (HasAttribute(param, FromQueryAttributeFullName))
                location = RestParameterLocation.Query;
            else if (HasAttribute(param, FromHeaderAttributeFullName))
                location = RestParameterLocation.Header;

            // The name model binding reads the value under: an explicit one, else the parameter's (#209).
            var binderName = QueryObjects.ExplicitName(param) ?? param.Name;

            // A header (#240) is one value, or a collection of values in one comma-separated
            // line. Model binding reads an object under [FromHeader] from the members that name
            // a header themselves, which no client method has parameters for.
            var forbiddenHeader = false;
            if (location == RestParameterLocation.Header)
            {
                if (!ComplexTypes.IsReadFromText(param.Type) && !QueryObjects.IsValueOrValues(param.Type, registry))
                {
                    var typeName = param.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    report?.Invoke(
                        DiagnosticCatalog.HeaderParameterOmitted,
                        $"'{param.Name}' ({typeName}) is read from headers member by member, from the members that have a [FromHeader] of their own, "
                        + "or is a type no header value carries (a collection of objects, a dictionary, object). It is no parameter of the client method, and the client sends nothing for it. "
                        + "Read each header as a parameter of its own: [FromHeader(Name = \"…\")] with a value or a collection of values.");
                    continue;
                }

                // A name that is none never arrives, and a header the client's HTTP stack writes
                // itself for the request it builds is not the caller's to set: a method with such
                // a parameter could only fail, or send another content type than its body has.
                if (!ForbiddenHeaders.IsName(binderName))
                {
                    report?.Invoke(
                        DiagnosticCatalog.HeaderParameterOmitted,
                        $"'{param.Name}' is read from the header '{binderName}', which is no header name: a header name consists of letters, digits and !#$%&'*+-.^_`|~. "
                        + "No client can send it, so it is no parameter of the client method. Give the header a name that is one: [FromHeader(Name = \"…\")].");
                    continue;
                }

                if (ForbiddenHeaders.IsSetByClient(binderName, filter.Adapter))
                {
                    report?.Invoke(
                        DiagnosticCatalog.HeaderParameterOmitted,
                        $"'{param.Name}' is read from the header '{binderName}', which the client sets itself for the request it builds "
                        + (filter.Adapter == SignWeave.Config.Adapters.DotNet
                            ? "(HttpClient takes no content header and no framing on a request). "
                            : "(fetch writes the content type and length, the host and the connection headers; a browser drops a value for them, Node.js replaces it or fails the request). ")
                        + "It is no parameter of the client method, and the action reads what the client sends anyway. For a value of your own, read it from a header of another name.");
                    continue;
                }

                if (!headers.TryAdd(binderName, param.Name))
                {
                    report?.Invoke(
                        DiagnosticCatalog.ParameterUnreachable,
                        $"'{param.Name}' reads the header '{binderName}', which the parameter '{headers[binderName]}' sends already: model binding gives both the same value. "
                        + "It is not a parameter of the client method. Give the two parameters different headers.");
                    continue;
                }

                // A browser sets some headers itself and drops a value a page gives them.
                forbiddenHeader = filter.Adapter is SignWeave.Config.Adapters.TypeScript or SignWeave.Config.Adapters.Vue or SignWeave.Config.Adapters.React
                    && ForbiddenHeaders.Contains(binderName);
                if (forbiddenHeader)
                {
                    report?.Invoke(
                        DiagnosticCatalog.HeaderNotSettableInBrowser,
                        $"'{param.Name}' is read from the header '{binderName}', which a browser does not let a page set (a forbidden request header): "
                        + "the browser sends its own value, or none. The parameter is optional in this client whatever the action says, so a caller in a browser leaves it out; "
                        + "where the platform drops the header, the method refuses a value with a RangeError instead of sending the request without it. "
                        + "Outside a browser (Node.js) the value is sent.");
                }
            }

            // Implicit, under [ApiController] (#172): the framework infers the source in this
            // order, whatever the HTTP method. A complex type is read from the body, also when
            // the parameter's name is a placeholder of the route.
            // A parameter with a model binder of its own has that for its source, and the
            // binder reads the route and the query, so nothing is inferred for it.
            if (location is null && isApiController && !HasOwnModelBinder(param) && ComplexTypes.IsComplex(param.Type))
            {
                var typeName = param.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                if (routeParamNames.TryGetValue(param.Name, out var placeholder))
                {
                    reportedPlaceholders.Add(placeholder);
                    unfilled.Add(
                        $"'{param.Name}' is read from the request body, not from the route: [ApiController] reads a parameter of a complex type ({typeName}) "
                        + $"from the body, whatever its name. Nothing fills the placeholder '{{{placeholder}}}', so it is sent as written. "
                        + "Add [FromRoute] to read the parameter from the route, or take the placeholder out of the template.");
                }

                canBeRefused = true;
                bodyParameter ??= (param, IsInferred: true);
                body ??= JsonBody(param, registry);
                continue;
            }

            // Implicit, on a controller without [ApiController] (#230): the framework infers
            // nothing and never reads the body. It binds an object member by member from a
            // form, the route and the query, in that order. A client sends the members of a
            // query object (ADR 0031): in a form where the method has a body, else in the query.
            QueryObject? withoutSource = null;
            if (location is null && !isApiController && !HasOwnModelBinder(param) && ComplexTypes.IsComplex(param.Type))
            {
                withoutSource = QueryObjects.Read(param, registry, withoutSource: true);
                if (withoutSource is not null)
                {
                    // An object is never one route value: a placeholder of its name is its prefix.
                    location = RestParameterLocation.Query;
                }
                else if (QueryObjects.WhyNotSent(param.Type, registry, inForm: false) is { } whyNot)
                {
                    // Indexed keys, or nothing a query can say. The type stays in the model. A
                    // dictionary of values is sent from the query, which binds it (#290).
                    var typeName = param.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                    report?.Invoke(
                        DiagnosticCatalog.ParameterWithoutSourceOmitted,
                        $"'{param.Name}' ({typeName}) is no parameter of the client method. The controller has no [ApiController], so the framework reads "
                        + "a parameter that names no source from the form, the route and the query, and never from the body; "
                        + $"the parameter {whyNot}. "
                        + "Add [FromBody] to the parameter, or [ApiController] to the controller, to have it read from the JSON body.");
                    continue;
                }
            }

            // Implicit: route-template name match → Path. Which name is matched depends on the
            // controller (#209): [ApiController] decides the source by the parameter's own name
            // and then reads under the explicit one; a plain controller has no source and looks
            // the explicit name up in the route first.
            if (location is null && routeParamNames.Contains(isApiController ? param.Name : binderName))
                location = RestParameterLocation.Path;

            // Default: Query.
            location ??= RestParameterLocation.Query;

            // A type the framework parses from one text with the backend's own code (TryParse,
            // IParsable<T>, a type converter) is that text for a client: a string (#172).
            // A query value that a model binder of its own reads (#290): only the binder knows what
            // it reads. Under an explicit [FromQuery] the client sends what the default binder
            // reads, as before: an object member by member. Without a source attribute the object
            // was sent as its String(), which no binder reads; there the client takes a string.
            // Either way the client cannot know, and says so.
            var ownBinder = location == RestParameterLocation.Query ? OwnModelBinder(param) : null;
            var isText = ComplexTypes.IsReadFromText(param.Type) || (ownBinder is not null && !HasAttribute(param, FromQueryAttributeFullName));
            if (ownBinder is not null)
            {
                report?.Invoke(
                    DiagnosticCatalog.OwnModelBinder,
                    $"'{param.Name}' is read by the model binder {ownBinder}, which the client cannot see into. "
                    + (isText
                        ? $"The client method takes it as a string, sent as the query value '{binderName}'; pass the text the binder reads there. "
                        : "The client sends it as the default binder reads it, as a query value or member by member as a query object; that works only where the binder reads the same keys. ")
                    + "If the binder reads other keys, bind the values as parameters of their own instead.");
            }

            // An object under an explicit [FromQuery] is sent member by member (#29, ADR 0031).
            var queryObject = location == RestParameterLocation.Query && !isText ? withoutSource ?? QueryObjects.Read(param, registry) : null;
            var parameterType = isText ? new PrimitiveRef(PrimitiveKind.String) : QueryObjects.FlatTypeRef(param.Type, registry);

            // A query value the client has no rule for is not sent as its String() (#290): a
            // dictionary goes as numbered pairs, anything else a query can't carry is left out.
            if (location == RestParameterLocation.Query && queryObject is null && !isText && QueryObjects.WhyNotSent(param.Type, registry, inForm: false) is { } why)
            {
                var typeName = param.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                report?.Invoke(
                    DiagnosticCatalog.QueryMemberOmitted,
                    $"'{param.Name}' ({typeName}) {why}, so it is no parameter of the client method, and the client sends nothing for it. "
                    + "Bind its values as parameters of their own (values, collections of values, a dictionary of values, an object), or post JSON.");
                continue;
            }

            if (location == RestParameterLocation.Query)
                queryBindings.Add((parameters.Count, binderName, queryObject));

            canBeRefused |= ValidationArms.CanBeRefused(
                param,
                location.Value,
                location == RestParameterLocation.Path ? routeParts.FirstOrDefault(part => RouteTemplate.Names(part, binderName)) : null,
                isQueryObject: queryObject is not null,
                appResponses.InvalidModelState);

            parameters.Add(new RestParameter
            {
                Name = param.Name,
                BinderName = binderName == param.Name ? null : binderName,
                Type = parameterType,
                Location = location.Value,
                // [BindRequired] and [Required] ask for a value whatever the C# default (#242).
                // A null is not sent, so a value that must be sent has no null in the client.
                IsRequired = (NullabilityAnalyzer.IsRequired(param) || NullabilityAnalyzer.IsExplicitlyRequired(param)) && !forbiddenHeader,
                IsNullable = NullabilityAnalyzer.IsNullable(param) && !NullabilityAnalyzer.IsExplicitlyRequired(param),
                DefaultValue = param.HasExplicitDefaultValue ? param.ExplicitDefaultValue : null,
                XmlDoc = XmlDocReader.GetParameter(param),
                // A collection parameter is an empty one without its key, unless [BindRequired]
                // demands the key (#275): only then is an empty one, which is no key, refused.
                // A dictionary as well, also when its empty form is sent (#290).
                IsRefusedWithoutKey = location == RestParameterLocation.Query && queryObject is null
                    && parameterType is ArrayTypeRef or ListTypeRef or MapTypeRef
                    && NullabilityAnalyzer.HasBindRequired(param),
            });
        }

        // A registered type that could have been the body, in an operation that has none: the
        // injection is said, so that a registration that does not hold is seen (#229). Next to
        // a body it is no candidate: the framework does not start with two.
        if (body is null && form is null && injectedData is [var injected, ..])
        {
            report?.Invoke(
                DiagnosticCatalog.ServiceNotProven,
                $"'{injected.Name}' ({injected.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}) is registered as a service, "
                + "so the framework injects it and the operation has no request body. "
                + "The type could be read from a body as well (it has a constructor without parameters and members a request can set); "
                + "if a request supplies it, put [FromBody] on the parameter. With [FromServices] the injection is said in the source, and this warning goes.");
        }

        // A body on GET or HEAD (#172). The framework reads it, a browser cannot send it: fetch
        // refuses a body on these methods. The TypeScript family has no method that could work,
        // so the operation is left out there; the .NET client sends the body.
        if (bodyParameter is var (bodyOf, isInferred) && httpMethod.Value is RestMethod.Get or RestMethod.Head)
        {
            var verb = httpMethod.Value.ToString().ToUpperInvariant();
            var typeName = bodyOf.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var why = isInferred
                ? $"[ApiController] reads a parameter of a complex type ({typeName}) from the body, whatever the HTTP method"
                : "[FromBody] says so";
            var keepsIt = filter.Adapter == SignWeave.Config.Adapters.DotNet;
            report?.Invoke(
                DiagnosticCatalog.BodyOnGet,
                $"The action reads '{bodyOf.Name}' from the body of a {verb} request: {why}. "
                + (body is { IsOptional: true }
                    ? "The server accepts a request without that body, but a browser cannot send one: fetch refuses a body on GET and HEAD. "
                    : "The server answers a request without that body with an error, and a browser cannot send one: fetch refuses a body on GET and HEAD. ")
                + (keepsIt
                    ? "The .NET client sends the body; on .NET Framework HttpClient refuses it too, so there the method throws. "
                    : "The operation is left out of the client. ")
                + "Read the parameter from the query or the route ([FromQuery], [FromRoute]), or use another HTTP method.");
            if (!keepsIt && !isStreaming)
                return null;
        }
        foreach (var message in unfilled)
            report?.Invoke(DiagnosticCatalog.PlaceholderWithoutValue, message);

        // Parameters whose value cannot reach the action as their own are no parameters of the
        // client method, and a placeholder nothing fills gets a value where one is at hand (#209).
        var unreachable = ReachTheRoute(parameters, queryBindings, routeParamNames, report);
        queryBindings.RemoveAll(b => unreachable.Contains(b.Index));
        RequireWhatTheRouteNeeds(parameters, unreachable, FullRoute(routePrefix, path), reportedPlaceholders, report);

        // An object that names no source goes into a form where the request can have one (#230):
        // on POST, PUT and PATCH, unless a [FromBody] parameter is the body already. A form keeps
        // what a login or a long text holds out of the URL, and the binder asks it first.
        var formCarriesObjects = body is null && httpMethod.Value is RestMethod.Post or RestMethod.Put or RestMethod.Patch;
        if (formCarriesObjects)
        {
            for (var i = 0; i < queryBindings.Count; i++)
            {
                if (queryBindings[i].Object is { ReadsRoute: true } inForm)
                    queryBindings[i] = queryBindings[i] with { Object = inForm with { SentInForm = true } };
            }
        }

        // A query object's keys get the parameter's name as prefix only where model binding
        // would otherwise read them wrongly, which depends on the other query parameters.
        var prefixes = QueryObjects.Prefixes(
            queryBindings.Select(b => (parameters[b.Index].Name, b.BinderName, b.Object)).ToList(), [.. routeParamNames, .. routeValues]);
        for (var i = 0; i < queryBindings.Count; i++)
        {
            if (queryBindings[i].Object is not { } queryObject)
                continue;

            var index = queryBindings[i].Index;
            parameters[index] = parameters[index] with
            {
                QueryMembers = prefixes[i] is { } prefix ? QueryObjects.WithPrefix(queryObject.Members, prefix) : queryObject.Members,
                MembersInForm = queryObject.SentInForm,
            };
            foreach (var member in queryObject.Omitted)
            {
                // The same members a flat query cannot carry, a flat form cannot either (SW2005).
                if (queryObject.SentInForm)
                {
                    report?.Invoke(
                        DiagnosticCatalog.FormFieldOmitted,
                        $"'{member.Path}' {member.Reason.Replace("query", "form", StringComparison.Ordinal)}, so it is left out of the form. {member.Advice}");
                    continue;
                }

                report?.Invoke(
                    DiagnosticCatalog.QueryMemberOmitted,
                    $"'{member.Path}' {member.Reason}, so it is left out of the request. {member.Advice}");
            }
        }

        // A stream keeps what forms its URL and nothing else (#272): no client sends it, so its
        // body, form, headers and responses are none of a client's, and neither are their types.
        if (isStreaming)
        {
            var streaming = new RestOperation
            {
                Name = operationDecision.RenamedTo ?? method.Name,
                Method = httpMethod.Value,
                Kind = classifier.KindOf(controller, method) ?? OperationKinds.ByMethod(httpMethod.Value),
                Path = path,
                Parameters = parameters
                    .Where((p, index) => !unreachable.Contains(index) && (p.Location == RestParameterLocation.Path || p.FillsPlaceholder is not null
                        || (p.Location == RestParameterLocation.Query && !p.MembersInForm)))
                    .ToList(),
                Responses = [],
                XmlDoc = XmlDocReader.GetSummary(method),
                Obsolete = ObsoleteReader.Read(method),
                IsStreaming = true,
                Filter = filter.ToMetadata(operationDecision),
            };
            filter.Recorder?.Operation(method, streaming.Method, streaming.Path);
            return (streaming, false, operationDecision.RenamedTo is not null);
        }

        // Handler arms, where response annotations (ADR 0019) replace the arm of a status they
        // declare — as in MVC's ApiExplorer — then the arms the auth middleware adds (ADR 0018),
        // all merged by status (ADR 0017).
        // A file has no content type in its type; [Produces] can name one (ADR 0026).
        var binaryContentType = ResponseAnnotations.ProducedContentType(method, controller) ?? BinaryContentType;
        var (handlerArms, isPlaceholder) = BuildResponses(method.ReturnType, registry, binaryContentType, isApiController);
        // A result type that is none of the framework's HttpResults types and says its response
        // itself (#333): what its PopulateMetadata declares is read as an annotation, as ApiExplorer
        // lists it. It adds to the arms the action has without it and never takes one away.
        var ownResults = OwnResultMetadata.Of(method.ReturnType, models);
        var ofReturnType = ownResults.SelectMany(r => r.Annotations).ToList();
        // The success statuses whose annotation keeps the placeholder's untyped body (#321).
        var untypedBodyStatuses = isPlaceholder && handlerArms[0].BodyTypes.Count > 0
            ? ResponseAnnotations.UntypedSuccessStatuses(method, controller)
            : [];
        // An annotation without a type takes the success body the return type declares. On a
        // result that declares none, it keeps the placeholder's untyped body (#321): the server
        // writes what the action returns, and without the annotation the client read it.
        // An API convention declares the responses of an action that declares none itself (#307):
        // its statuses are read as annotations are. Not for a result that says nothing about its
        // success (IActionResult): its client takes any success status, with the body read by its
        // content type, and the convention's statuses would take that away. In .NET, its error
        // statuses would turn the method that returns the body into a result whose success is 200
        // only (ADR 0040), so a 204 the action answers would be unexpected.
        var validates = isApiController && canBeRefused && appResponses.InvalidModelState != SignWeave.Config.InvalidModelStateResponse.None;
        var convention = isPlaceholder ? null : ApiConventions.Of(method, controller, isApiController, appResponses.ResponseMetadataFilters);
        IReadOnlyList<RestResponse> annotatedArms;
        // What the action declares itself: its annotations and those of its controller, and what
        // its result types declare; not an API convention, whose 400 is model validation's (#367).
        IReadOnlyList<RestResponse> declaredArms;
        if (convention is not null)
        {
            var defaultError = ResponseAnnotations.DefaultErrorBody(method, controller, registry);
            annotatedArms = ApiConventions.Arms(
                convention,
                handlerArms.FirstOrDefault(a => a.StatusCode is >= 200 and < 300),
                defaultError,
                // The framework answers a request it refuses with this body, its errors included.
                validates && defaultError is NamedTypeRef { TypeArguments.Count: 0 } error && error.Target == WellKnownTypes.ProblemDetailsId
                    ? registry.Problem(new NamedTypeRef { Target = WellKnownTypes.ValidationProblemDetailsId })
                    : null,
                registry,
                binaryContentType);
            // The framework lists what the return type's own results declare next to the
            // convention's statuses (#333): endpoint metadata does not switch a convention off.
            var declaredSuccess = handlerArms.FirstOrDefault(a => a.StatusCode is >= 200 and < 300);
            declaredArms = [.. ofReturnType.Select(a => ResponseAnnotations.ToArm(a, declaredSuccess, defaultError, registry, binaryContentType))];
            annotatedArms = [.. annotatedArms, .. declaredArms];
        }
        else
        {
            annotatedArms = ResponseAnnotations.Read(
                method,
                controller,
                isPlaceholder ? null : handlerArms.FirstOrDefault(a => a.StatusCode is >= 200 and < 300),
                registry,
                binaryContentType,
                isPlaceholder ? handlerArms[0] : null,
                ofReturnType);
            declaredArms = annotatedArms;
        }
        var annotatedStatuses = annotatedArms.Select(a => a.StatusCode).ToHashSet();
        // The 200 arm of a return type that names no status is a placeholder: an untyped result,
        // or one whose statuses are only known at run time (#196). The action's body, which says
        // what it really writes, is not read (ADR 0019), so only an annotation can say it (#192).
        // Once one declares a success status, the placeholder goes: nothing declares it (#197).
        var successIsAnnotated = annotatedStatuses.Any(s => s is >= 200 and < 300);
        if (isPlaceholder && successIsAnnotated)
        {
            handlerArms = [];
        }
        else if (isPlaceholder && ResponseAnnotations.ProducedSuccessType(method, controller) is { } produced)
        {
            // [Produces(typeof(T))] says what the placeholder's success writes (#204). Only
            // there: a return type that declares its response is what the server writes,
            // whatever the attribute names. The status stays the placeholder's, which a result
            // class may have said (CreatedResult: 201).
            handlerArms = [FileResponses.IsFile(produced)
                ? handlerArms[0] with { Type = new BinaryRef(), IsBodyOptional = false, ContentType = binaryContentType }
                : handlerArms[0] with { Type = TypeRefBuilder.BuildJson(produced, registry), IsBodyOptional = false, ContentType = "application/json" }];
            successIsAnnotated = true;
        }
        else if (isPlaceholder && UntypedResult(method.ReturnType) is not { Status: not null })
        {
            // Nothing says which success status the action answers with, 200 no more than 204, so
            // a client takes every 2xx status as the placeholder, with the status that arrived
            // (ADR 0040). A result class that says its status (CreatedResult: 201) keeps it.
            handlerArms = [handlerArms[0] with { TakesAnySuccessStatus = true }];
        }
        // An annotation joins an arm the return type declares for its status, as the server may
        // write either (#273): Results<Ok<Item>, BadRequest<Error>> with an annotation of a text
        // for 400 has both bodies. An arm the return type does not declare, the placeholder and
        // the untyped body of a result class, is what the annotation says instead (ADR 0019).
        // The content type an annotation names (a file's "image/png") is the arm's.
        var declaredByReturnType = !isPlaceholder && UntypedResult(method.ReturnType) is null;
        // An annotation of object (the any-type) says nothing about a body the return type
        // declares for its status: the declared body is it (#273).
        if (declaredByReturnType)
        {
            var declaredBodies = handlerArms.Where(a => a.BodyTypes.Count > 0).Select(a => a.StatusCode).ToHashSet();
            var kept = new List<RestResponse>();
            foreach (var arm in annotatedArms)
            {
                if (!declaredBodies.Contains(arm.StatusCode) || !arm.BodyTypes.Any(IsAnyType))
                {
                    kept.Add(arm);
                    continue;
                }
                // Only object: the annotation adds nothing, and the declared arm stands alone.
                var typed = arm.BodyTypes.Where(b => !IsAnyType(b)).ToList();
                if (typed.Count > 0)
                    kept.Add(arm with { BodyTypes = typed });
            }
            annotatedArms = kept;
        }
        var annotatedContentTypes = annotatedArms.Where(a => a.ContentType is not null).GroupBy(a => a.StatusCode).ToDictionary(g => g.Key, g => g.First().ContentType);
        var ownArms = handlerArms
            .Where(a => !annotatedStatuses.Contains(a.StatusCode) || declaredByReturnType)
            .Select(a => annotatedStatuses.Contains(a.StatusCode) ? WithoutAnnotatedForms(a, annotatedArms, registry) : a)
            .OfType<RestResponse>()
            .Select(a => annotatedContentTypes.TryGetValue(a.StatusCode, out var contentType) ? a with { ContentType = contentType } : a)
            .Concat(annotatedArms)
            .ToList();
        // What is declared once for the whole API (ADR 0032) comes last: it types the derived
        // 401/403 arms, joins the action's own arms of its statuses (#261) and adds the others.
        // One decision gives the operation its authorization and its derived arms (#266).
        var authorization = AuthorizationArms.Of(method, controller, appResponses.Fallback, appResponses.Controllers, appResponses.Filters, appResponses.UnreadableAuthorization);
        var derivedArms = AuthorizationArms.Arms(authorization);
        // An entry with scope: answered applies to the statuses the operation answers without any
        // global entry (#358): its own arms, the derived ones, model validation's 400, what its
        // return statements visibly write. Judged before any is applied, so their order changes
        // nothing.
        var globals = GlobalArms.InScope(
            appResponses.Global, ownArms, derivedArms, validates,
            () => models is null ? new HashSet<int>() : AnsweredStatuses.ErrorStatusesWritten(method, models));
        var (arms, globallyDeclared, ownEmptyFilled) = GlobalArms.Apply(
            ownArms,
            isPlaceholder ? new HashSet<int>() : EmptyNextToBody(method.ReturnType, registry, binaryContentType),
            derivedArms,
            globals,
            () => ResponseAnnotations.DefaultErrorBody(method, controller, registry),
            registry);
        // A scoped entry reached the operation where its arm was applied: not a global 401 or 403
        // that no derived arm takes (ADR 0032, section 3), nor a file.
        foreach (var global in globals.Where(g => g.OnlyWhereAnswered && globallyDeclared.Contains(g.StatusCode)))
            reachedGlobals?.Add(global);
        // A framework validation problem the action declares for the status of model validation
        // itself, by an annotation or its return type (#367): the action may answer it as well.
        var declaresValidationProblem = validates
            && handlerArms.Concat(declaredArms).Any(a => a.StatusCode == 400 && a.BodyTypes.Any(IsFrameworkValidationProblem));
        // The automatic 400 of [ApiController] for a request model binding refuses (ADR 0035).
        if (validates)
        {
            // An empty 400 of the action shares the arm with it (section 4), and status code
            // pages fill that answer with a ProblemDetails without errors (#345): the arm's
            // ValidationProblemDetails has them optional, through its base.
            if (appResponses.EmptyErrorsAreProblemDetails
                && arms.Any(a => a.StatusCode == 400 && a.BodyTypes.Count == 0)
                && !arms.Any(a => a.StatusCode == 400 && a.BodyTypes.Count > 0))
            {
                registry.ValidationErrorsMayBeOmitted = true;
            }
            // A BadRequest() or a Problem(statusCode: 400) of MVC in the action's own return
            // statements is written without errors in every set-up (#351). It arrives in the arm
            // of the framework's validation problem: the derived one, or one an annotation, a
            // convention or a global declaration types so. Another body of the status has forms,
            // told apart by errors, and the problem arrives in none of them.
            if (!arms.Any(a => a.StatusCode == 400 && a.BodyTypes.Any(b => !IsFrameworkValidationProblem(b)))
                && models is not null
                && AnsweredStatuses.BadRequestWithoutErrorsWritten(method, models))
            {
                registry.ValidationErrorsMayBeOmitted = true;
            }
            arms = ValidationArms.Add(arms, registry);
        }
        var responses = ResponseMerger.MergeByStatus(arms);
        // The typed validation problem in a backend with the ProblemDetails service (#343): its
        // errors are optional, so it covers a problem without them (below, and further down).
        // Not where AddProblemDetails() is read to come before MVC: the errors arrive (#368).
        var returnsValidationProblemUnderService = appResponses.MvcMayWriteProblems
            && HttpResultVariants(method.ReturnType).Any(t => t.Name == "ValidationProblem");
        // Last, what status code pages write into an error response that is still empty.
        if (appResponses.EmptyErrorsAreProblemDetails)
        {
            // A body of the backend's own that the source says is written as problem JSON has the
            // content type of the pages' problem (#334): an annotation, a result type of the
            // backend or a convention that names it, a [Produces] that names it, a global
            // declaration that names it, or a return statement that writes it.
            var problemJsonDeclared = ResponseAnnotations.ProblemJsonStatuses(method, controller, ofReturnType, convention?.Statuses).ToHashSet();
            problemJsonDeclared.UnionWith(globals
                .Where(g => g.Type is { } type && !ResponseAnnotations.IsFrameworkProblem(type) && (g.ContentTypes ?? []).Any(ResponseAnnotations.IsProblemJson))
                .Select(g => g.StatusCode));
            var (written, anyStatus) = models is null ? (new HashSet<int>(), false) : AnsweredStatuses.ProblemJsonWritten(method, models);
            problemJsonDeclared.UnionWith(written);
            if (anyStatus || ResponseAnnotations.ProducesProblemJson(method, controller))
                problemJsonDeclared.UnionWith(responses.Select(r => r.StatusCode).Where(s => s is >= 400 and <= 599));
            responses = GlobalArms.WithProblemDetails(responses, globallyDeclared, ownEmptyFilled, problemJsonDeclared, registry,
                validationProblemCoversIt: returnsValidationProblemUnderService);
        }

        // A navigation as the return type gets SW2028, which says what it answers; SW2006's advice
        // to declare a success does not fit it (#335).
        var navigates = NavigationResults.IsReturnType(method.ReturnType);
        if (!navigates && UntypedResult(method.ReturnType) is not null && untypedBodyStatuses.Count > 0)
        {
            // A success annotation without a type names the status, not the body (#321): the
            // body is still the untyped one, and the warning still says so.
            var returnTypeName = method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var statuses = untypedBodyStatuses.Count == 1
                ? $"status {untypedBodyStatuses[0]}"
                : $"statuses {string.Join(", ", untypedBodyStatuses.Take(untypedBodyStatuses.Count - 1))} and {untypedBodyStatuses[^1]}";
            report?.Invoke(
                DiagnosticCatalog.UnknownSuccessResponse,
                $"The return type {returnTypeName} does not say what the action writes, and [ProducesResponseType] declares the {statuses} without a type, "
                + $"so the client hands out the body of {statuses} untyped (unknown in TypeScript, object in .NET), optional and read by its content type: "
                + "parsed JSON, text, or a file. "
                + $"Declare its type with [ProducesResponseType<T>({untypedBodyStatuses[0]})], "
                + $"or [ProducesResponseType(typeof(void), {untypedBodyStatuses[0]})] where the action writes no body.");
        }
        else if (!navigates && UntypedResult(method.ReturnType) is { } untyped && !(untyped.Status is >= 400 ? annotatedStatuses.Contains(untyped.Status.Value) : successIsAnnotated))
        {
            var returnTypeName = method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            report?.Invoke(
                DiagnosticCatalog.UnknownSuccessResponse,
                untyped.Status is { } status
                    // A result class with a status and a value that only the action's code knows (#205).
                    ? $"The return type {returnTypeName} says the status {status} but not what the action writes with it, "
                      + $"and no annotation declares it, so the client hands out the body of status {status} untyped (unknown in TypeScript, object in .NET), "
                      + "read by its content type: parsed JSON, text, or a file. "
                      + (status >= 400 ? "Return a type that says it, " : "Return a type that says it (ActionResult<T>, Results<…> with TypedResults), ")
                      + $"or declare the response with [ProducesResponseType<T>({status})]."
                    // Nothing says the status (ADR 0040 and its addendum): every client takes any
                    // 2xx status as the success.
                    : $"The return type {returnTypeName} does not say what the action answers on success, "
                      + (untyped.WritesNothing
                          ? "and no annotation declares it, so the clients take any 2xx status as the success, with the status that arrived and without a body. "
                          : "and no annotation declares it, so the clients take any 2xx status as the success, with the status that arrived, "
                            + "and hand out its body untyped (unknown in TypeScript, object in .NET), read by its content type: parsed JSON, text, or a file. ")
                      + "Return a type that says it (ActionResult<T>, a file result, Results<…> with TypedResults), "
                      // An annotation without a type keeps an untyped body untyped (#321): it
                      // declares the type, or that there is no body.
                      + (untyped.WritesNothing
                          ? "or declare the response with [ProducesResponseType]."
                          : "or declare the response: [ProducesResponseType<T>(200)] for a body, "
                            + "[ProducesResponseType(204)] or [ProducesResponseType(typeof(void), 200)] where the action writes none."));
        }

        ReportUnreadOwnResults(ownResults, annotatedStatuses, report);

        // Under AddProblemDetails() MVC writes the typed validation problem of a controller action
        // without its errors (#343, ValidationProblemErrorsTests): the member is optional in the
        // validation problems, and the operation is named. Where AddProblemDetails() is read to come
        // first, the service's own writer writes them (#368).
        if (returnsValidationProblemUnderService
            && responses.Any(r => r.BodyTypes.Any(b => b is NamedTypeRef named && named.Target == WellKnownTypes.HttpValidationProblemDetailsId)))
        {
            registry.ValidationErrorsMayBeOmitted = true;
            // The answer of its 400 may lack them: no evidence there to tell its forms apart. The
            // validation problem of that arm is one form, whichever source of the status names it.
            foreach (var problem in responses.Where(r => r.StatusCode == 400).SelectMany(r => r.BodyTypes))
            {
                if (problem is NamedTypeRef named && named.Target == WellKnownTypes.HttpValidationProblemDetailsId)
                    registry.ValidationErrorsMissing.Add(problem);
            }
            report?.Invoke(DiagnosticCatalog.ValidationErrorsNotWritten, ValidationErrorsMessage(isApiController, appResponses.ProblemWriter, appResponses.ProblemWriterUnread, appResponses.ProblemWriterDeclared));
        }

        // Under AddProblemDetails() MVC writes a problem the action hands to the problem writer as
        // a plain ProblemDetails: a subclass of the backend's own loses its members, a
        // polymorphic one its discriminator, a validation problem its errors (#352,
        // ProblemSubclassMembersTests). Its arm keeps the type, whose members are optional.
        // Where AddProblemDetails() is read to come first (#368), the service's own writer
        // writes the members and errors, but not the discriminator of a polymorphic problem:
        // that one stays as it is, warning included (#363 is about its discriminator).
        if (appResponses.ProblemWriter != ProblemWriterOrder.None
            && ProblemWriterArms(responses, method, models, registry, validates ? 400 : null, declaresValidationProblem) is [_, ..] candidates
            && (appResponses.MvcMayWriteProblems ? candidates : candidates.Where(p => IsPolymorphicProblem(p, registry)).ToList()) is [_, ..] dropped)
        {
            foreach (var problem in dropped)
            {
                var named = (NamedTypeRef)problem;
                if (!IsFrameworkValidationProblem(problem))
                {
                    registry.ProblemMembersDropped.Add(named.Target);
                    registry.ProblemMembersMissing.Add(problem);
                }
                // The errors of a validation problem, the framework's or one it derives from, are
                // lost the same way (#343).
                if (IsFrameworkValidationProblem(problem)
                    || (registry.SymbolFor(named.Target) is { } symbol && DerivesFrom(symbol, WellKnownTypes.HttpValidationProblemDetailsId.Value)))
                {
                    registry.ValidationErrorsMayBeOmitted = true;
                    registry.ValidationErrorsMissing.Add(problem);
                }
                // The problem writer writes it as application/problem+json in every set-up, so
                // the content type tells it from a body the action writes as JSON (ADR 0038),
                // where no other result of the return type writes the type.
                if (OnlyTheProblemWriterWrites(method.ReturnType, problem, registry))
                    registry.Problem(problem);
            }
            report?.Invoke(DiagnosticCatalog.ProblemMembersNotWritten, ProblemMembersMessage(
                dropped, responses.Where(r => r.BodyTypes.Any(b => dropped.Contains(b))).Select(r => r.StatusCode).Distinct().ToList(), registry, isApiController, appResponses.ProblemWriter, appResponses.ProblemWriterUnread, appResponses.ProblemWriterDeclared));
        }

        // A redirect, a challenge, a sign-in or a sign-out (#335): what arrives is the target's.
        if (NavigationResults.Of(method.ReturnType) is [_, ..] navigations)
        {
            report?.Invoke(DiagnosticCatalog.NavigationResult, NavigationMessage(navigations, responses, isApiController, classifier.IsNavigation(controller, method)));
        }

        if (ReturnsProblemHttpResult(method.ReturnType) && !annotatedStatuses.Any(s => s >= 400))
        {
            report?.Invoke(
                DiagnosticCatalog.RuntimeStatusResult,
                "ProblemHttpResult (TypedResults.Problem) has a status code that is only known at runtime, "
                + "so it is not part of the generated result type and its responses arrive in the catch-all arm. "
                + "For a fixed status, return a status-typed result such as NotFound<ProblemDetails> or Conflict<ProblemDetails>; "
                + "otherwise declare the statuses with [ProducesResponseType<ProblemDetails>(…)].");
        }

        // A JsonHttpResult<T> (TypedResults.Json) has a runtime status too (#196). Its type belongs
        // to the statuses an annotation names that type for; the constant statusCode argument at
        // the call site is not read (ADR 0019).
        var annotatedTypes = ResponseAnnotations.NamedTypes(method, controller).ToList();
        foreach (var jsonBody in JsonHttpResultBodies(method.ReturnType))
        {
            if (annotatedTypes.Contains(jsonBody, SymbolEqualityComparer.Default))
                continue;

            var bodyName = jsonBody.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            report?.Invoke(
                DiagnosticCatalog.RuntimeStatusResult,
                $"JsonHttpResult<{bodyName}> (TypedResults.Json) has a status code that is only known at runtime, "
                + "so it is not part of the generated result type and its responses arrive in the catch-all arm. "
                + $"For status 200 return Ok<{bodyName}>, for another fixed status its status-typed result; "
                + $"otherwise declare the statuses with [ProducesResponseType<{bodyName}>(…)].");
        }

        if (models is not null)
            ReportUndeclaredStatuses(method, responses, models, convention, report);

        var operation = new RestOperation
        {
            // [ClientRename] on the action names the client method (#58, #56), and such an action
            // is no overload of its method's name any more (ADR 0028, decision 9). A new name that
            // cannot be one was taken back by the filter, so the action is named like any other.
            Name = operationDecision.RenamedTo ?? method.Name,
            Method = httpMethod.Value,
            // A query or a mutation: the action's attribute or a pattern of operations, else the method (ADR 0039).
            Kind = classifier.KindOf(controller, method) ?? OperationKinds.ByMethod(httpMethod.Value),
            Path = path,
            Parameters = parameters.Where((_, index) => !unreachable.Contains(index)).ToList(),
            Body = body,
            Form = form is null ? null : new RestForm
            {
                IsRaw = form.IsRaw,
                Fields = form.Fields.Select(f =>
                {
                    var field = new RestFormField
                    {
                        Name = f.Name,
                        Key = f.Key,
                        ClientName = f.Property is null ? null : filter.ResolveFormMember(f.Property),
                        Type = f.Kind switch
                        {
                            FormFieldKind.File => new BinaryRef(),
                            FormFieldKind.Files => new ArrayTypeRef { Element = new BinaryRef() },
                            // An object sent member by member is its record (#294).
                            _ when f.Members is not null => TypeRefBuilder.Build(f.Type, registry),
                            // A dictionary, also a derived class, is the map of its keys and values (#290).
                            _ => QueryObjects.FlatTypeRef(f.Type, registry),
                        },
                        IsRequired = f.IsRequired,
                        IsNullable = f.IsNullable,
                        IsRefusedWithoutKey = f.IsRefusedWithoutKey,
                        Members = f.Members,
                    };
                    // Required after all where the DTO is a JSON body as well (#262).
                    if (f.DefaultsIn is { } dto)
                        registry.FormFieldDefaults[field] = registry.GetOrCreateId(dto);
                    return field;
                }).ToList(),
            },
            Responses = responses,
            XmlDoc = XmlDocReader.GetSummary(method),
            Obsolete = ObsoleteReader.Read(method),
            Authorization = authorization,
            Filter = filter.ToMetadata(operationDecision),
        };
        filter.Recorder?.Operation(method, operation.Method, operation.Path);
        // A body of a type nobody declares (#267) is handed out as it arrives, whatever options wrote it.
        return (operation, ownArms.Any(a => a.BodyTypes is [_, ..] and not [PrimitiveRef { Kind: PrimitiveKind.Object }]), operationDecision.RenamedTo is not null);
    }

    private const string BinaryContentType = "application/octet-stream";

    /// <summary>
    /// Warns about a result type that is none of the framework's <c>HttpResults</c> types and whose
    /// response SignWeave cannot read (#333, SW2027): a member of <c>Results&lt;…&gt;</c>, also of a
    /// nested one, which is otherwise dropped, and a return type
    /// that declares its response through <c>IEndpointMetadataProvider</c>, which ApiExplorer lists
    /// and the client does not have. A return type without that interface keeps <c>SW2006</c> alone.
    /// </summary>
    /// <remarks>
    /// The warning stays where an annotation of the action declares a status: the type's own status
    /// is what cannot be read, so whether an annotation covers it cannot be known either.
    /// </remarks>
    private static void ReportUnreadOwnResults(
        IReadOnlyList<OwnResultMetadata.Reading> ownResults, IReadOnlySet<int> annotatedStatuses, Action<SignWeaveDescriptor, string>? report)
    {
        foreach (var reading in ownResults)
        {
            if (reading.Unread.Count == 0 || !(reading.InResults || reading.IsProvider))
                continue;

            var name = reading.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
            var read = reading.Annotations.Select(a => a.StatusCode).Distinct().Order().ToList();
            var others = annotatedStatuses.Except(read).Order().ToList();
            var where = reading.InResults
                ? $"The result type {name} is a member of Results<…>"
                : $"The return type {name} declares its response through IEndpointMetadataProvider, which ApiExplorer lists";
            var consequence = read.Count > 0
                ? $"SignWeave reads its status{(read.Count == 1 ? "" : "es")} {string.Join(", ", read)}, but cannot read all it declares: "
                : "but SignWeave cannot read what it answers: ";
            var lost = (reading.InResults, read.Count) switch
            {
                (true, 0) => "Its responses are not part of the generated result type: they arrive in the catch-all arm (Unexpected in .NET). ",
                (true, _) => "A response of it that is not read is not part of the generated result type: it arrives in the catch-all arm (Unexpected in .NET). ",
                _ => "ApiExplorer, and an OpenAPI document built from it, lists what the type declares; the generated client does not have what is not read. ",
            };
            // The type's PopulateMetadata is a remedy only where the backend's source declares it:
            // not for a type of a referenced assembly or of the framework.
            report?.Invoke(
                DiagnosticCatalog.OwnResultUnread,
                $"{where}, {consequence}{string.Join("; ", reading.Unread)}. "
                + lost
                + "Declare its response on the action with [ProducesResponseType<T>(status)], the type it writes and its status"
                + (others.Count > 0
                    ? $". The operation declares {string.Join(", ", others)} already; SignWeave cannot tell which status the type writes, "
                      + "so it cannot tell whether that covers it: once it does, accept this warning in a baseline."
                    : reading.InSource
                        ? ", or say it in the type's PopulateMetadata as builder.Metadata.Add(new ProducesResponseTypeMetadata(status, typeof(T), contentTypes)) with a constant status."
                        : "."));
        }
    }

    /// <summary>
    /// Warns once per status that a return statement of the action answers for certain and the
    /// operation has no arm for (#298, SW2024). An arm from any source counts: the return type, an
    /// annotation, an API convention, a global or an authorization arm. So does the 204 that a 200
    /// arm whose body may be null takes (#246). The success of an action that says nothing about
    /// it takes every 2xx (ADR 0040), so no 2xx is reported for it.
    /// </summary>
    /// <remarks>
    /// Where an API convention applies (#307) that SignWeave cannot read in full, it may declare
    /// the status, and the message says so.
    /// </remarks>
    private static void ReportUndeclaredStatuses(
        IMethodSymbol method, IReadOnlyList<RestResponse> responses, SemanticModels models, ApiConventions.Convention? convention, Action<SignWeaveDescriptor, string>? report)
    {
        const string clientsText = "The generated clients take it as a response they do not expect: TypeScript as the catch-all arm, for which ok() throws; "
            + ".NET as Unexpected, for which EnsureSuccess() throws. ";
        var anySuccess = responses.Any(r => r.TakesAnySuccessStatus);
        var nullTakes204 = responses.Any(r => r.StatusCode == 200 && r.IsBodyNullable && r.BodyTypes.Count > 0);
        var reported = new HashSet<int>();
        foreach (var answer in AnsweredStatuses.Of(method, models))
        {
            var declared = responses.Any(r => r.StatusCode == answer.Status)
                || (anySuccess && answer.Status is >= 200 and < 300)
                || (nullTakes204 && answer.Status == 204);
            if (declared || !reported.Add(answer.Status))
                continue;

            // The form without a type argument works on every target framework of a backend.
            var annotation = answer.ValueType is { } type && AnsweredStatuses.TypeOfText(type) is { } name
                ? $"[ProducesResponseType(typeof({name}), {answer.Status})]"
                : $"[ProducesResponseType({answer.Status})]";
            var answers = $"The action returns {answer.Call}, which answers status {answer.Status}";
            report?.Invoke(
                DiagnosticCatalog.UndeclaredStatusAnswered,
                convention switch
                {
                    // A convention SignWeave cannot read in full may declare the status.
                    { Unreadable: { } why } =>
                        $"{answers}, but the generated client has no {answer.Status} for it. "
                        + $"An API convention applies to the action and may declare the status, but SignWeave cannot read all of it: {why}. "
                        + clientsText
                        + "Declare the status on the action, together with its other statuses, since an annotation there replaces the convention: "
                        + $"{annotation}.",
                    // The convention is read, and it does not declare the status.
                    { Method: { } conventionMethod } =>
                        $"{answers}, but the operation declares no {answer.Status}: the API convention {conventionMethod} that applies to the action "
                        + (convention.Statuses.Count == 0
                            ? "declares no status. "
                            : $"declares {string.Join(", ", convention.Statuses.Select(s => s.StatusCode).Distinct())}. ")
                        + clientsText
                        + "Declare the status with a return type that has it (Results<…> with TypedResults), "
                        + $"or on the action with {annotation} together with the convention's statuses, since an annotation there replaces the convention.",
                    _ =>
                        $"{answers}, but the operation declares no {answer.Status}. "
                        + clientsText
                        + $"Declare the status with a return type that has it (Results<…> with TypedResults), or with {annotation}.",
                });
        }
    }

    /// <summary>
    /// The arms the return type declares. <c>IsPlaceholder</c> is true when it declares none
    /// (an untyped result, or results whose status is only known at run time): the one arm is
    /// then 200 with a body of a type nobody declares, standing in for a success nothing
    /// describes. That body is optional and untyped (<c>object</c>): the clients hand out what
    /// arrives, read by its content type (#267).
    /// </summary>
    private static (IReadOnlyList<RestResponse> Arms, bool IsPlaceholder) BuildResponses(
        ITypeSymbol returnType, TypeRegistry registry, string binaryContentType, bool isApiController)
    {
        // A result class with a status and a value only the action's code knows (#205): the
        // status is the class's, the body is of a type only that code knows (#241, #267). For a
        // success status that arm is the placeholder, with the status the class says.
        if (UntypedResult(returnType) is { Status: { } status } result)
        {
            return result.HasValue
                ? ([UnknownBody(status)], status is >= 200 and < 300)
                : ([new RestResponse { StatusCode = status }], status is >= 200 and < 300);
        }

        // A status only the action knows that never writes a body (StatusCodeResult): the
        // placeholder without a body.
        if (UntypedResult(returnType) is { WritesNothing: true })
            return ([new RestResponse { StatusCode = 200 }], true);

        var arms = DeclaredResponses(returnType, registry, binaryContentType, isApiController);
        return arms.Count > 0 ? (arms, false) : ([UnknownBody(200)], true);
    }

    /// <summary>
    /// The arm the return type declares for a status an annotation declares too, without what the
    /// annotation says already (#273, ADR 0019, addendum): null where nothing is left, so that the
    /// annotation is the arm as it would be alone.
    /// <list type="bullet">
    ///   <item>A body of the any-type (<c>object</c>, <c>dynamic</c>, also <c>JsonElement</c> and
    ///   <c>JsonNode</c>, which the model types the same) says nothing about what is written: the
    ///   annotation says it.</item>
    ///   <item>A body that is one form on the wire with a body of the annotation
    ///   (<see cref="WireForms"/>: a collection of another shape, a structurally identical type) is
    ///   that body: the annotation's type names it. What is left of it is a null of its type
    ///   arguments that the annotation does not have (#320), for the merge by status.</item>
    ///   <item>An arm without a body stays, and makes the annotation's body optional: the server
    ///   answers without one as well.</item>
    /// </list>
    /// </summary>
    private static RestResponse? WithoutAnnotatedForms(RestResponse declared, IReadOnlyList<RestResponse> annotatedArms, TypeRegistry registry)
    {
        if (declared.BodyTypes.Count == 0)
            return declared;
        var annotated = annotatedArms.Where(a => a.StatusCode == declared.StatusCode).SelectMany(a => a.BodyTypes).ToList();
        var left = new List<TypeRef>();
        foreach (var body in declared.BodyTypes.Where(body => !IsAnyType(body)))
        {
            if (annotated.FirstOrDefault(a => WireForms.Same(body, a, registry.DefinitionFor, registry.RestPropertyNaming)) is not { } same)
                left.Add(body);
            else if (ResponseMerger.WithNullsOf(same, body, out var added) is var merged && added)
                left.Add(merged);
        }
        return left.Count == 0 ? null : declared with { BodyTypes = left };
    }

    /// <summary>The any-type (<c>object</c>, <c>dynamic</c>, <c>JsonElement</c>), which says nothing about a body.</summary>
    private static bool IsAnyType(TypeRef type) => type is PrimitiveRef { Kind: PrimitiveKind.Object };

    /// <summary>An arm whose body nobody declares: optional, of no known type (#241, #267).</summary>
    private static RestResponse UnknownBody(int status)
        => new() { StatusCode = status, Type = new PrimitiveRef(PrimitiveKind.Object), IsBodyOptional = true };

    /// <summary>
    /// The error statuses a <c>Results&lt;…&gt;</c> return type answers both without a body and
    /// with one (<c>NotFound</c> and <c>NotFound&lt;T&gt;</c>, <c>BadRequest</c> and
    /// <c>ValidationProblem</c>), which the merge by status makes one arm with an optional body
    /// (#334). Status code pages fill the empty one, so the arm needs their problem as well.
    /// </summary>
    private static IReadOnlySet<int> EmptyNextToBody(ITypeSymbol returnType, TypeRegistry registry, string binaryContentType)
    {
        if (UnwrapTaskLike(returnType) is not INamedTypeSymbol named || !IsResultsUnion(named))
            return new HashSet<int>();
        return OwnResultMetadata.Members(named)
            .Select(t => MapHttpResult(t, registry, binaryContentType))
            .OfType<RestResponse>()
            .Where(r => r.StatusCode is >= 400 and <= 599)
            .GroupBy(r => r.StatusCode)
            .Where(g => g.Any(r => r.BodyTypes.Count == 0) && g.Any(r => r.BodyTypes.Count > 0))
            .Select(g => g.Key)
            .ToHashSet();
    }

    /// <summary>The arms the return type declares; none for a type that names no status.</summary>
    private static IReadOnlyList<RestResponse> DeclaredResponses(
        ITypeSymbol returnType, TypeRegistry registry, string binaryContentType, bool isApiController)
    {
        var unwrapped = UnwrapTaskLike(returnType);

        // void / Task / ValueTask → 200 without a body. That is what MVC answers for a controller
        // action without a result; 204 is what NoContent() answers (#213).
        if (unwrapped is null
            || (unwrapped is INamedTypeSymbol { SpecialType: SpecialType.System_Void }))
        {
            return [new RestResponse { StatusCode = 200, Type = null, ContentType = null }];
        }

        if (unwrapped is not INamedTypeSymbol named)
        {
            return [new RestResponse
            {
                StatusCode = 200,
                Type = TypeRefBuilder.BuildJson(unwrapped, registry),
                IsBodyNullable = NullabilityAnalyzer.MayBeNull(unwrapped),
                ContentType = "application/json",
            }];
        }

        // Results<T1,...,Tn> → multi-status
        if (IsResultsUnion(named))
        {
            // Two type-args mapping to the same status (e.g. Ok<T1> + Ok<T2>, NotFound +
            // NotFound<T>) merge into one arm (ADR 0017) instead of the first silently winning.
            // A Results<…> nested in it adds its members (#333), as ApiExplorer lists them.
            return ResponseMerger.MergeByStatus(
                OwnResultMetadata.Members(named)
                    .Select(t => MapHttpResult(t, registry, binaryContentType))
                    .Where(r => r is not null)
                    .Select(r => r!));
        }

        // Bare HttpResults type (Ok<T>, NotFound, etc.)
        if (named.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Http.HttpResults")
            return MapHttpResult(named, registry, binaryContentType) is { } mapped ? [mapped] : [];

        // A file (an MVC FileResult, a Stream), also as ActionResult<T>'s T → 200/binary (ADR 0026).
        var value = named.OriginalDefinition.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ActionResult<TValue>"
            && named.TypeArguments.Length == 1 ? named.TypeArguments[0] : named;
        if (FileResponses.IsFile(value))
            return [new RestResponse { StatusCode = 200, Type = new BinaryRef(), ContentType = binaryContentType }];

        // ActionResult<T> → 200/T.
        if (named.OriginalDefinition.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ActionResult<TValue>"
            && named.TypeArguments.Length == 1)
        {
            return [new RestResponse
            {
                StatusCode = 200,
                Type = TypeRefBuilder.BuildJson(named.TypeArguments[0], registry),
                IsBodyNullable = NullabilityAnalyzer.MayBeNull(named.TypeArguments[0]),
                ContentType = "application/json",
            }];
        }

        // A result class of MVC with a fixed status that writes nothing itself (#205):
        // NoContentResult, OkResult, NotFoundResult, … Under [ApiController] the framework
        // writes a ProblemDetails into such a result with an error status (its client error
        // mapping), unless the backend turns that off: an optional body.
        if (MvcResultClasses.Describe(named) is { IsKnown: true, Status: { } fixedStatus })
        {
            return [fixedStatus >= 400 && isApiController
                ? new RestResponse
                {
                    StatusCode = fixedStatus,
                    Type = registry.Problem(new NamedTypeRef { Target = WellKnownTypes.ProblemDetailsId }),
                    IsBodyOptional = true,
                    ContentType = "application/problem+json",
                }
                : new RestResponse { StatusCode = fixedStatus }];
        }

        // IActionResult / ActionResult / IResult (bare, untyped), and every result class whose
        // status is only known at run time: no status at all.
        if (UntypedResult(named) is not null)
            return [];

        // Plain T → 200/T.
        return [new RestResponse
        {
            StatusCode = 200,
            Type = TypeRefBuilder.BuildJson(unwrapped, registry),
            IsBodyNullable = NullabilityAnalyzer.MayBeNull(unwrapped),
            ContentType = "application/json",
        }];
    }

    /// <summary>The framework's <c>HttpValidationProblemDetails</c> or <c>ValidationProblemDetails</c> itself, whose <c>errors</c> the flag of #343 makes optional.</summary>
    private static bool IsFrameworkValidationProblem(TypeRef body)
        => body is NamedTypeRef { TypeArguments.Count: 0 } named
            && (named.Target == WellKnownTypes.HttpValidationProblemDetailsId || named.Target == WellKnownTypes.ValidationProblemDetailsId);

    // Returns true when named is Microsoft.AspNetCore.Http.HttpResults.Results<T1,...,Tn>
    private static bool IsResultsUnion(INamedTypeSymbol named) =>
        named.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Http.HttpResults"
        && named.OriginalDefinition.Name == "Results"
        && named.TypeArguments.Length >= 1;

    // Returns the mapped RestResponse for a bare HttpResults type (Ok, NotFound, etc.)
    // Returns null for unrecognised non-HttpResults types.
    private static RestResponse? MapHttpResult(INamedTypeSymbol named, TypeRegistry registry, string binaryContentType)
    {
        if (named.ContainingNamespace?.ToDisplayString() != "Microsoft.AspNetCore.Http.HttpResults")
            return null;
        var typeName = named.OriginalDefinition.Name;
        var bodyType = named.TypeArguments.Length == 1
            ? TypeRefBuilder.BuildJson(named.TypeArguments[0], registry)
            : null;
        var contentType = bodyType is null ? null : "application/json";
        var arm = MapHttpResult(typeName, bodyType, contentType, binaryContentType);
        // TypedResults.ValidationProblem writes application/problem+json (#269).
        if (typeName == "ValidationProblem" && arm?.Type is { } validationProblem)
            registry.Problem(validationProblem);
        // The value of a typed result may be null where its type argument says so (#246).
        return arm is { Type: not (null or BinaryRef) } && named.TypeArguments.Length == 1 && NullabilityAnalyzer.MayBeNull(named.TypeArguments[0])
            ? arm with { IsBodyNullable = true }
            : arm;
    }

    private static RestResponse? MapHttpResult(string typeName, TypeRef? bodyType, string? contentType, string binaryContentType)
    {
        return typeName switch
        {
            "Ok" => new RestResponse { StatusCode = 200, Type = bodyType, ContentType = contentType },
            "Created" => new RestResponse { StatusCode = 201, Type = bodyType, ContentType = contentType },
            "CreatedAtRoute" => new RestResponse { StatusCode = 201, Type = bodyType, ContentType = contentType },
            "Accepted" => new RestResponse { StatusCode = 202, Type = bodyType, ContentType = contentType },
            "AcceptedAtRoute" => new RestResponse { StatusCode = 202, Type = bodyType, ContentType = contentType },
            "NoContent" => new RestResponse { StatusCode = 204, Type = null, ContentType = null },
            "EmptyHttpResult" => new RestResponse { StatusCode = 200, Type = null, ContentType = null },
            // JsonHttpResult<T> has a dynamic status as well (TypedResults.Json(value, statusCode: 401)):
            // no arm of its own; an annotation that names T says which status carries it (#196).
            "JsonHttpResult" => null,
            "BadRequest" => new RestResponse { StatusCode = 400, Type = bodyType, ContentType = contentType },
            // ProblemHttpResult has a dynamic status code (e.g. TypedResults.Problem() can return 400, 404, 500…);
            // it cannot be mapped to a static code, so drop it like StatusCodeHttpResult — but say so.
            // (TryBuildOperation warns about it unless an annotation describes its statuses.)
            "ProblemHttpResult" => null,
            // ValidationProblem always signals 400 (renamed from ValidationProblemHttpResult in ASP.NET Core 8+)
            // and carries an HttpValidationProblemDetails body (a well-known type, ADR 0016).
            "ValidationProblem" => new RestResponse
            {
                StatusCode = 400,
                Type = new NamedTypeRef { Target = WellKnownTypes.HttpValidationProblemDetailsId },
                ContentType = "application/problem+json",
            },
            "UnauthorizedHttpResult" => new RestResponse { StatusCode = 401, Type = null, ContentType = null },
            "ForbidHttpResult" => new RestResponse { StatusCode = 403, Type = null, ContentType = null },
            "NotFound" => new RestResponse { StatusCode = 404, Type = bodyType, ContentType = contentType },
            "Conflict" => new RestResponse { StatusCode = 409, Type = bodyType, ContentType = contentType },
            "UnprocessableEntity" => new RestResponse { StatusCode = 422, Type = bodyType, ContentType = contentType },
            "InternalServerError" => new RestResponse { StatusCode = 500, Type = bodyType, ContentType = contentType },
            // StatusCodeHttpResult has no static status (e.g. TypedResults.StatusCode(429)); drop it.
            // File/redirect/auth result types are dropped too — the Unexpected arm handles them at runtime.
            "StatusCodeHttpResult" => null,
            // TypedResults.File/Stream: a binary 200 arm (ADR 0026).
            "FileContentHttpResult" or "FileStreamHttpResult" or "PhysicalFileHttpResult" or "VirtualFileHttpResult" or "PushStreamHttpResult"
                => new RestResponse { StatusCode = 200, Type = new BinaryRef(), ContentType = binaryContentType },
            _ => null, // unrecognised IResult — drop rather than emit status:0
        };
    }

    private const string EventStream = "text/event-stream";

    /// <summary>
    /// The streaming media type of an action whose signature or attributes say that it streams
    /// its response (#268), else null: a <c>ServerSentEventsResult&lt;T&gt;</c> return type, also
    /// in a <c>Task</c> or a <c>Results&lt;…&gt;</c>, or <c>text/event-stream</c> named by
    /// <c>[Produces]</c> or <c>[ProducesResponseType]</c> on the action or its controller.
    /// ASP.NET Core defines no other streaming media type for a response.
    /// </summary>
    private static string? StreamsItsResponse(IMethodSymbol method, INamedTypeSymbol controller)
    {
        if (HttpResultVariants(method.ReturnType).Any(t => t.Name == "ServerSentEventsResult"))
            return EventStream;
        return ResponseAnnotations.DeclaredContentTypes(method, controller)
            .Any(c => string.Equals(c.Split(';')[0].Trim(), EventStream, StringComparison.OrdinalIgnoreCase))
            ? EventStream
            : null;
    }

    private static bool ReturnsProblemHttpResult(ITypeSymbol returnType)
        => HttpResultVariants(returnType).Any(t => t.Name == "ProblemHttpResult");

    /// <summary>The <c>T</c> of every <c>JsonHttpResult&lt;T&gt;</c> the action returns, once each.</summary>
    private static IEnumerable<ITypeSymbol> JsonHttpResultBodies(ITypeSymbol returnType)
        => HttpResultVariants(returnType)
            .Where(t => t.Name == "JsonHttpResult" && t.TypeArguments.Length == 1)
            .Select(t => t.TypeArguments[0])
            .Distinct<ITypeSymbol>(SymbolEqualityComparer.Default);

    /// <summary>The <c>HttpResults</c> types the action returns: the one type, or the variants of <c>Results&lt;…&gt;</c>.</summary>
    private static IEnumerable<INamedTypeSymbol> HttpResultVariants(ITypeSymbol returnType)
    {
        if (UnwrapTaskLike(returnType) is not INamedTypeSymbol named)
            return [];
        var candidates = IsResultsUnion(named) ? OwnResultMetadata.Members(named) : [named];
        return candidates.Where(t => t.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Http.HttpResults");
    }

    /// <summary>
    /// The message of <c>SW2036</c> (ADR 0041): why the operation has no TanStack Query entry,
    /// and what to use instead. A stream has no method to call, only its URL (as <c>SW2019</c> says).
    /// </summary>
    private static string NoCacheEntryMessage(RestOperation operation)
    {
        if (operation.IsStreaming)
        {
            return "The action is classified as a query, but it streams its response, so queries.ts has no query and no key for it. "
                + "The client has its URL but cannot call it: open an EventSource or a fetch on the URL that the member's url gives.";
        }

        var reason = operation.Responses.Any(r => r.StatusCode is >= 200 and < 300 && r.BodyTypes.Any(t => t is BinaryRef))
            ? "answers with a file"
            : "takes a file";
        return $"The action is classified as a query, but it {reason}, so queries.ts has no query and no key for it. "
            + "Call its client method (client.rest) directly: a file is not kept in a query cache.";
    }

    /// <summary>
    /// The bodies of <paramref name="responses"/> that lose members when the action hands them to
    /// the problem writer (#352), each instance once: a <c>ProblemDetails</c> subclass of the
    /// backend's own, and the framework's validation problem, but not one the typed validation
    /// problem already made optional (#343). Every such body where the return type has
    /// <c>ProblemHttpResult</c> (itself, a member of <c>Results&lt;…&gt;</c>, in a <c>Task</c>),
    /// whose status and object only the action's code knows; otherwise those whose type is the
    /// type of a problem a return statement hands to <c>TypedResults.Problem</c> or
    /// <c>Results.Problem</c>, a base of it or derived from it. The status of such a call is the
    /// object's, which the call does not show, so it is not matched to the arm's.
    /// <para>
    /// The framework's validation problem of the status of model validation
    /// (<paramref name="modelValidationStatus"/>) is that arm's (ADR 0035), which MVC writes with
    /// its <c>errors</c>. It counts only where the action may hand one to the problem writer
    /// itself (#367): it declares one for that status (<paramref name="declaresValidationProblem"/>),
    /// or a return statement hands the problem writer a validation problem, the framework's or
    /// one derived from it. A problem of a base type (<c>ProblemDetails</c>) does not make it
    /// count there: an arm that only model validation answers stays as it is.
    /// </para>
    /// </summary>
    private static List<TypeRef> ProblemWriterArms(
        IReadOnlyList<RestResponse> responses, IMethodSymbol method, SemanticModels? models, TypeRegistry registry, int? modelValidationStatus, bool declaresValidationProblem)
    {
        IReadOnlyList<ITypeSymbol> written = models is null ? [] : AnsweredStatuses.ProblemsWritten(method, models);
        var ownValidationProblem = declaresValidationProblem
            || written.Any(w => DerivesFrom(w, WellKnownTypes.HttpValidationProblemDetailsId.Value));
        var candidates = responses
            .SelectMany(r => r.BodyTypes
                .Where(b => IsFrameworkValidationProblem(b)
                    ? (r.StatusCode != modelValidationStatus || ownValidationProblem) && !registry.ValidationErrorsMissing.Contains(b)
                    : b is NamedTypeRef named && registry.SymbolFor(named.Target) is { } symbol && IsProblemSubclass(symbol)))
            .Distinct<TypeRef>(ReferenceEqualityComparer.Instance)
            .ToList();
        if (candidates.Count == 0)
            return [];
        if (ReturnsProblemHttpResult(method.ReturnType))
            return candidates;
        if (written is not [_, ..])
            return [];
        return candidates
            .Where(b => written.Any(w => IsRelated(b, w, registry)))
            .ToList();
    }

    /// <summary>Whether the type of <paramref name="body"/> is <paramref name="other"/>, a base of it, or derived from it.</summary>
    private static bool IsRelated(TypeRef body, ITypeSymbol other, TypeRegistry registry)
    {
        var target = ((NamedTypeRef)body).Target;
        if (registry.SymbolFor(target) is { } symbol)
            return DerivesFrom(symbol, other) || DerivesFrom(other, symbol);
        // A framework type without a symbol of the run: by its name, either way; its own bases are
        // the framework's (ValidationProblemDetails derives from HttpValidationProblemDetails, #367).
        return DerivesFrom(other, target.Value)
            || FrameworkProblemBases(target.Value).Any(b => other.OriginalDefinition.ToDisplayString() == b);
    }

    /// <summary>The bases of a problem type of the framework, by name.</summary>
    private static IEnumerable<string> FrameworkProblemBases(string fullName)
    {
        if (fullName == WellKnownTypes.ValidationProblemDetailsId.Value)
            yield return WellKnownTypes.HttpValidationProblemDetailsId.Value;
        if (fullName == WellKnownTypes.ValidationProblemDetailsId.Value || fullName == WellKnownTypes.HttpValidationProblemDetailsId.Value)
            yield return WellKnownTypes.ProblemDetailsId.Value;
    }

    /// <summary>
    /// Whether the problem writer is the only result of the return type that may write
    /// <paramref name="problem"/> (#352): the return type has <c>ProblemHttpResult</c>, and no
    /// other member of it has the type, a base of it or a type derived from it as its value
    /// (<c>Conflict&lt;FlavorProblem&gt;</c> writes it as <c>application/json</c>). A result of
    /// the backend's own may write anything, and a return type that the action's code fills
    /// (<c>IResult</c>) shows nothing.
    /// </summary>
    private static bool OnlyTheProblemWriterWrites(ITypeSymbol returnType, TypeRef problem, TypeRegistry registry)
    {
        if (!ReturnsProblemHttpResult(returnType) || UnwrapTaskLike(returnType) is not INamedTypeSymbol named)
            return false;
        var members = IsResultsUnion(named) ? OwnResultMetadata.Members(named) : [named];
        return members.All(m => m.ContainingNamespace?.ToDisplayString() == "Microsoft.AspNetCore.Http.HttpResults"
            && m.TypeArguments.All(t => !IsRelated(problem, t, registry)));
    }

    /// <summary>A class derived from the framework's <c>ProblemDetails</c> that is none of the framework's problem types.</summary>
    private static bool IsProblemSubclass(INamedTypeSymbol symbol)
        => !WellKnownTypes.Contains(symbol) && DerivesFrom(symbol, WellKnownTypes.ProblemDetailsId.Value);

    /// <summary>Whether <paramref name="type"/> is the type of <paramref name="fullName"/> or derives from it.</summary>
    private static bool DerivesFrom(ITypeSymbol type, string fullName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.OriginalDefinition.ToDisplayString() == fullName)
                return true;
        }
        return false;
    }

    /// <summary>Whether <paramref name="type"/> is <paramref name="other"/> or derives from it.</summary>
    private static bool DerivesFrom(ITypeSymbol type, ITypeSymbol other)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, other.OriginalDefinition))
                return true;
        }
        return false;
    }

    /// <summary>
    /// The message of <c>SW2037</c> (#352): what arrives under <c>AddProblemDetails()</c> for a
    /// problem the problem writer writes, a subclass of the backend's own (a polymorphic one) or
    /// a validation problem, with <c>[ApiController]</c> and without it
    /// (<c>ProblemSubclassMembersTests</c> of the .NET adapter), what the client has for it, what
    /// the order of the calls says (#368), and the ways out that need no generator: the
    /// extensions only where an answer has a body. Where <c>AddProblemDetails()</c> is read to come
    /// first, only a polymorphic problem is reported, for its discriminator.
    /// </summary>
    private static string ProblemMembersMessage(
        IReadOnlyList<TypeRef> problems, IReadOnlyCollection<int> statuses, TypeRegistry registry, bool isApiController, ProblemWriterOrder order, string? unread, bool declared)
    {
        // The types as the arms have them: a generic one constructed (GenericProblem<Lamp>).
        static string Names(IEnumerable<TypeRef> types)
        {
            var names = types.Select(BodyForms.ClientName).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        }
        INamedTypeSymbol? SymbolOf(TypeRef problem) => registry.SymbolFor(((NamedTypeRef)problem).Target);

        var subclasses = problems.Where(p => !IsFrameworkValidationProblem(p)).ToList();
        var polymorphic = subclasses.Where(p => IsPolymorphicProblem(p, registry)).ToList();
        var losesErrors = problems.Any(p => IsFrameworkValidationProblem(p)
            || (SymbolOf(p) is { } symbol && DerivesFrom(symbol, WellKnownTypes.HttpValidationProblemDetailsId.Value)));

        var lost = new List<string>();
        if (subclasses.Count > 0)
            lost.Add(subclasses.Count == 1 ? "the members of the subclass" : "the members of the subclasses");
        if (polymorphic.Count > 0)
            lost.Add("the discriminator");
        if (losesErrors)
            lost.Add("errors");
        static string Joined(List<string> parts) => parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
        var lostText = Joined(lost);
        var arrivesText = Joined(lost.Where(l => l != "the discriminator").ToList());

        var optional = new List<string>();
        if (subclasses.Count > 0)
        {
            optional.Add($"the members {Names(subclasses)} {(subclasses.Select(BodyForms.ClientName).Distinct().Count() == 1 ? "declares" : "declare")} beyond ProblemDetails"
                + (polymorphic.Count > 0 ? $", and those of every type {Names(polymorphic)} lists" : ""));
        }
        if (losesErrors)
            optional.Add("errors of the validation problems, HttpValidationProblemDetails and ValidationProblemDetails, which derives from it");
        var optionalText = string.Join(", and ", optional);
        var asItIs = AsItIs(statuses);

        // The service's own writer, first where AddProblemDetails() comes first, writes the
        // variant's members but no discriminator (ProblemDetailsOrderTests): only a polymorphic
        // problem is reported there, and its members stay as they were.
        if (order == ProblemWriterOrder.ServiceFirst)
        {
            return $"The action may answer {Names(problems)} through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), "
                + (declared ? "and responses.problemDetailsOrder says the backend calls AddProblemDetails() before AddControllers(). " : "and the backend calls AddProblemDetails() before AddControllers(). ")
                + "That makes ASP.NET Core write such a problem of a controller action as its own type: the members of the variant arrive, the discriminator does not. "
                + $"{Names(polymorphic)} arrives without its discriminator: a TypeScript client that narrows on it finds no branch, and the .NET client reads the answer as the base type. "
                + $"The client has {optionalText} as optional, for every use of the type: undefined in TypeScript, null in .NET, as in the other order of the calls. "
                + $"The client works either way. To have the discriminator on the wire, {asItIs}.";
        }

        return $"The action may answer {Names(problems)} through the problem writer (ProblemHttpResult, TypedResults.Problem or Results.Problem), "
            + Calls(order, declared)
            + "ASP.NET Core write such a problem of a controller action "
            + (isApiController
                ? $"as a plain ProblemDetails: type, title, status, detail, instance and the extensions arrive, {lostText} do not. "
                : "without a body: outside [ApiController] the answer arrives empty. ")
            + $"So the client has {optionalText} as optional, for every use of the type: undefined in TypeScript, null in .NET. "
            + (polymorphic.Count > 0
                ? $"{Names(polymorphic)} arrives without its discriminator in either order of the calls: a TypeScript client that narrows on it finds no branch, "
                  + "and the .NET client reads the answer as the base type. "
                : "")
            + "The client works either way. "
            + OrderMessage(order, unread, declared, isApiController ? $"{arrivesText} arrive" : "the problem arrives")
            + "To have " + (isApiController ? "them" : "it") + $" on the wire, {asItIs}"
            + (isApiController && subclasses.Count > 0
                ? ", or put the values into its Extensions, which arrive in every set-up; "
                  + "where an arm still declares the type next to the problem writer, as for a helper that writes the values into the Extensions of a plain ProblemDetails, "
                  + "the warning stays: accept it in a baseline."
                : ".");
    }

    /// <summary>
    /// What <c>SW2029</c> and <c>SW2037</c> say about the order of <c>AddProblemDetails()</c> and
    /// <c>AddControllers()</c> (#368): where it is read, what the other order gives; where it is
    /// not, when it is read, and that the warning stays where the members arrive.
    /// </summary>
    private static string OrderMessage(ProblemWriterOrder order, string? unread, bool declared, string arrives)
        => order == ProblemWriterOrder.MvcFirst
            ? declared
                ? $"Where AddProblemDetails() comes first, {arrives}; then set responses.problemDetailsOrder to beforeControllers, and the client keeps the types as declared. "
                : $"Where AddProblemDetails() comes first, {arrives}, and the client keeps the types as declared where SignWeave reads that order: {OrderRule}. "
            : $"{char.ToUpperInvariant(OrderRule[0])}{OrderRule[1..]}; here it is not: {unread ?? "it could not be read"}. "
              + $"Where AddProblemDetails() comes first, {arrives}, and the warning stays: set responses.problemDetailsOrder: beforeControllers in signweave.yaml, which SignWeave then believes, "
              + "or accept the warning in a baseline. ";

    /// <summary>What the messages say of the order (#368, #383): read, declared by the key, or not read.</summary>
    private static string Calls(ProblemWriterOrder order, bool declared)
        => order != ProblemWriterOrder.MvcFirst
            ? "and the backend calls AddProblemDetails(). Registered after AddControllers(), that makes "
            : declared
                ? "and responses.problemDetailsOrder says the backend calls AddProblemDetails() after AddControllers(). That makes "
                : "and the backend calls AddProblemDetails() after AddControllers(). That makes ";

    /// <summary>Where SignWeave reads that <c>AddProblemDetails()</c> comes first (#368, #383, <c>ProblemWriterOrderDetector</c>).</summary>
    private const string OrderRule =
        "the order is read where the first call of AddProblemDetails() or AddControllers() (or AddControllersWithViews(), AddMvc(), AddMvcCore(), AddRazorPages()) "
        + "is made on Services of the builder that WebApplication.CreateBuilder() (or CreateSlimBuilder(), CreateEmptyBuilder()) creates, "
        + "in the method that creates it or in an extension method of the source that this method calls on that collection, "
        + "with only calls on the builder and its services before it, of the shared framework, and the source registers and implements no problem writer";

    /// <summary>
    /// The results that write a problem as it is, for the statuses of its arms: the result of the
    /// status where there is one, otherwise one that takes the status (#368, L4).
    /// </summary>
    private static string AsItIs(IReadOnlyCollection<int> statuses)
    {
        var named = statuses.Count == 1 ? statuses.Single() switch
        {
            400 => "BadRequest",
            404 => "NotFound",
            409 => "Conflict",
            422 => "UnprocessableEntity",
            _ => null,
        } : null;
        return named is not null
            ? $"return the problem with a result that writes it as it is (TypedResults.{named}(problem), an ObjectResult, {named}(problem) of ControllerBase)"
            : statuses.Count == 1
                ? $"return the problem with a result that writes it as it is (TypedResults.Json(problem, statusCode: {statuses.Single()}), an ObjectResult, StatusCode({statuses.Single()}, problem) of ControllerBase)"
                : "return the problem with a result that writes it as it is (an ObjectResult, StatusCode(status, problem) of ControllerBase, TypedResults.Json(problem, statusCode: status))";
    }

    /// <summary>Whether <paramref name="problem"/> is a polymorphic subclass of the backend's own.</summary>
    private static bool IsPolymorphicProblem(TypeRef problem, TypeRegistry registry)
        => !IsFrameworkValidationProblem(problem)
            && registry.SymbolFor(((NamedTypeRef)problem).Target) is { } symbol
            && PolymorphismAnalyzer.IsPolymorphic(symbol);

    /// <summary>
    /// The message of <c>SW2029</c> (#343): what arrives under <c>AddProblemDetails()</c> for the
    /// typed validation problem, with <c>[ApiController]</c> and without it
    /// (<c>ValidationProblemErrorsTests</c> of the .NET adapter), what the client has for it, what
    /// the order of the calls says (#368), and how to have the errors on the wire.
    /// </summary>
    private static string ValidationErrorsMessage(bool isApiController, ProblemWriterOrder order, string? unread, bool declared)
        => "The action returns TypedResults.ValidationProblem, "
            + Calls(order, declared)
            + "ASP.NET Core write this result of a controller action "
            + (isApiController
                ? "as a plain ProblemDetails, without errors (its other members and its extensions arrive). "
                : "without a body: outside [ApiController] the 400 arrives empty. ")
            + "So the client has errors as optional on HttpValidationProblemDetails and on ValidationProblemDetails, which derives from it: "
            + "undefined in TypeScript, null in .NET. The client works either way. "
            + OrderMessage(order, unread, declared, "the errors arrive")
            + (isApiController
                ? "An action that returns ValidationProblem(ModelState) of ControllerBase, or the automatic 400 of [ApiController], has its errors on the wire."
                : "An action that returns ValidationProblem(ModelState) of ControllerBase has its errors on the wire.");

    /// <summary>
    /// The message of <c>SW2028</c> (#335): what a client gets for a redirect, a challenge, a sign-in
    /// or a sign-out, that the call still works, how to navigate instead, what a 3xx arm means,
    /// and, for a safe method's action that answers with nothing else, why it gets no query.
    /// </summary>
    private static string NavigationMessage(IReadOnlyList<INamedTypeSymbol> navigations, IReadOnlyList<RestResponse> responses, bool isApiController, bool madeMutation)
    {
        var kinds = navigations.Select(NavigationResults.Describe).Distinct().ToList();
        var types = string.Join(", ", navigations.Select(t => t.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)));
        var redirects = responses.Where(r => r.StatusCode is >= 300 and < 400).Select(r => r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToList();
        var challenges = kinds.Contains("a challenge");
        var signs = kinds.Where(k => k is "a sign-in" or "a sign-out").ToList();

        // What each kind sends, as measured with the cookie scheme of ASP.NET Core 10.
        var what = new List<string>();
        if (kinds.Contains("a redirect"))
            what.Add("a redirect is a 302 with Location");
        if (challenges)
        {
            what.Add(isApiController
                ? "a challenge of a cookie scheme answers 401 with Location to its login page under [ApiController]"
                : "a challenge of a cookie scheme redirects to its login page");
        }
        if (signs.Count > 0)
            what.Add($"{Joined(signs)} without a redirect URI is a 200 with Set-Cookie, with one a 302 with Set-Cookie");

        var cookie = signs.Count == 0 ? ""
            : signs.Count == 2 ? ", and a sign-in or a sign-out by it still sets or clears its cookie where the client keeps cookies"
            : signs[0] == "a sign-in" ? ", and a sign-in by it still sets its cookie where the client keeps cookies"
            : ", and a sign-out by it still clears its cookie where the client keeps cookies";
        var arms = string.Join(" and ", redirects);
        var redirectArm = redirects.Count == 0
            ? ""
            : challenges && isApiController
                // Measured: under [ApiController] a cookie scheme answers a challenge with 401, not with a redirect.
                ? $" The {arms} arm that an annotation declares is not what a challenge answers here: a challenge arrives as 401, and the {arms} arm only from a redirect, through an HttpAdapter or an HttpClient that does not follow redirects."
                : $" The {arms} arm that an annotation declares arrives only through an HttpAdapter or an HttpClient that does not follow redirects.";

        return $"The action answers with {Joined(kinds)} ({types}): a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + $"({string.Join("; ", what)}). "
            + "A client that follows redirects, as fetch and HttpClient do by default, gets what the target answers, which the generated client cannot type. "
            + $"The method still sends the request{cookie}. To navigate to the operation, open its URL: url on the TypeScript member, the …Url method in .NET."
            + redirectArm
            + (madeMutation
                ? " It answers with nothing else on success, so it is a mutation, not a query: the TanStack Query building blocks give it no query, which would send it again on every mount, "
                  + "focus and retry. To keep it a query, list it in operations.queries of signweave.yaml, or put [ClientQuery] on the action."
                : "");

        static string Joined(IReadOnlyList<string> parts)
            => parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " or " + parts[^1];
    }

    /// <summary>Whether the action returns an <c>IResult</c> (TypedResults, Results&lt;…&gt;, Ok&lt;T&gt;, …), possibly in a Task.</summary>
    private static bool ReturnsHttpResult(ITypeSymbol returnType)
    {
        const string HttpResult = "Microsoft.AspNetCore.Http.IResult";
        return UnwrapTaskLike(returnType) is INamedTypeSymbol named
            && (named.ToDisplayString() == HttpResult || named.AllInterfaces.Any(i => i.ToDisplayString() == HttpResult));
    }

    /// <summary>
    /// What the action's return type leaves unsaid, possibly in a Task; null when it says the
    /// whole response.
    /// <list type="bullet">
    ///   <item><c>IActionResult</c>, <c>ActionResult</c>, <c>IResult</c> and a result class whose
    ///   status is only known at run time (<c>ObjectResult</c>, <c>JsonResult</c>, a class of
    ///   the backend's own): nothing is known, and <c>Status</c> is null.</item>
    ///   <item>A result class with a fixed status and a value (<c>OkObjectResult</c>,
    ///   <c>CreatedResult</c>): the status is known, the body is not.</item>
    /// </list>
    /// <see cref="BuildResponses"/> can only answer these with an arm without a body.
    /// </summary>
    private static MvcResultClasses.Result? UntypedResult(ITypeSymbol returnType)
        => UnwrapTaskLike(returnType) is { } unwrapped && MvcResultClasses.Describe(unwrapped) is { IsKnown: false } result ? result : null;

    private static ITypeSymbol? UnwrapTaskLike(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            var openName = named.OriginalDefinition.ToDisplayString();
            if (openName is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
                && named.TypeArguments.Length == 1)
            {
                return named.TypeArguments[0];
            }

            if (openName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
                return null;   // void-equivalent
        }

        return type;
    }

    /// <summary>
    /// Whether the parameter, or its type, names a model binder of its own:
    /// <c>[ModelBinder(typeof(X))]</c> or <c>[ModelBinder(BinderType = typeof(X))]</c>. The
    /// framework's source for such a parameter is the binder, never the body (#172).
    /// </summary>
    private static bool HasOwnModelBinder(IParameterSymbol param) => OwnModelBinder(param) is not null;

    /// <summary>
    /// The model binder of its own that reads the parameter, as C# writes its name, or null: one
    /// a <c>[ModelBinder]</c> names on the parameter, or on its type or a base of the type.
    /// </summary>
    private static string? OwnModelBinder(IParameterSymbol param) => Extraction.OwnModelBinder.Of(param, param.Type);


    /// <summary>Whether the controller, or a base class, has an <c>[Area]</c>: its actions then have the route value <c>area</c>.</summary>
    private static bool HasArea(INamedTypeSymbol controller)
    {
        for (INamedTypeSymbol? type = controller; type is not null; type = type.BaseType)
        {
            foreach (var attribute in type.GetAttributes())
            {
                for (var current = attribute.AttributeClass; current is not null; current = current.BaseType)
                {
                    if (current.ToDisplayString() == "Microsoft.AspNetCore.Mvc.AreaAttribute")
                        return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Whether <c>[ApiController]</c> applies to the controller: on the class, on a base class
    /// or on its assembly. It makes the framework infer where a parameter is read from.
    /// </summary>
    internal static bool IsApiController(INamedTypeSymbol controller)
    {
        const string ApiControllerAttribute = "Microsoft.AspNetCore.Mvc.ApiControllerAttribute";
        // What the framework asks for is the interface (#230): an attribute of the application's
        // own that implements it is an [ApiController] without deriving from it.
        const string ApiBehaviorMetadata = "Microsoft.AspNetCore.Mvc.Infrastructure.IApiBehaviorMetadata";
        static bool Has(ISymbol symbol) => symbol.GetAttributes().Any(a =>
        {
            if (a.AttributeClass?.AllInterfaces.Any(i => i.ToDisplayString() == ApiBehaviorMetadata) == true)
                return true;
            for (var type = a.AttributeClass; type is not null; type = type.BaseType)
            {
                if (type.ToDisplayString() == ApiControllerAttribute)
                    return true;
            }
            return false;
        });

        for (INamedTypeSymbol? type = controller; type is not null; type = type.BaseType)
        {
            if (Has(type))
                return true;
        }
        return Has(controller.ContainingAssembly);
    }

    /// <summary>
    /// Settles the parameters whose name or source does not fit the route (#209), as a real
    /// model binder treats them, and returns the indexes of those that are no parameters of the
    /// client method.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    ///   <item>A value read from the route under a name no placeholder has never reaches the
    ///   action. Such a parameter is left out, unless a placeholder of its own name is free:
    ///   then it fills that one, because the request has to reach the route.</item>
    ///   <item>Of two parameters that read one route value, or one query key, model binding
    ///   gives both the same value. The first one is sent, the other is left out.</item>
    ///   <item>A placeholder no path parameter fills takes the value of a query parameter that
    ///   has its name (<see cref="RestParameter.FillsPlaceholder"/>): a client never sends a
    ///   placeholder as written where it has a value for it.</item>
    /// </list>
    /// Each parameter that is left out, or sent without reaching the action, is reported.
    /// </remarks>
    private static HashSet<int> ReachTheRoute(
        List<RestParameter> parameters,
        IReadOnlyList<(int Index, string BinderName, QueryObject? Object)> queryBindings,
        HashSet<string> placeholders,
        Action<SignWeaveDescriptor, string>? report)
    {
        const string NotAParameter = "It is not a parameter of the client method.";
        const string NameAPlaceholder = "Give the parameter the name of a placeholder, or read it from the query.";
        var unreachable = new HashSet<int>();
        void Report(string message) => report?.Invoke(DiagnosticCatalog.ParameterUnreachable, message);
        string NeverBound(RestParameter p)
            => $"'{p.Name}' is read from the route under the name '{p.BinderName ?? p.Name}', which no placeholder of the route has, so the action never gets its value.";
        string ReadTwice(RestParameter p, string what, string first)
            => $"'{p.Name}' reads the {what} '{p.BinderName ?? p.Name}', which the parameter '{first}' sends already: model binding gives both the same value. "
               + $"{NotAParameter} Give the two parameters different names.";

        // Path parameters: the placeholder each fills, the first one winning.
        var filledBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var neverBound = new List<int>();
        for (var i = 0; i < parameters.Count; i++)
        {
            var p = parameters[i];
            if (p.Location != RestParameterLocation.Path)
                continue;

            var key = p.BinderName ?? p.Name;
            if (!placeholders.Contains(key))
            {
                neverBound.Add(i);
            }
            else if (!filledBy.TryAdd(key, p.Name))
            {
                unreachable.Add(i);
                Report(ReadTwice(p, "route value", filledBy[key]));
            }
        }

        foreach (var i in neverBound)
        {
            var p = parameters[i];
            if (placeholders.TryGetValue(p.Name, out var own) && filledBy.TryAdd(own, p.Name))
            {
                // Matched by its own name from here on, like any path parameter.
                parameters[i] = p with { BinderName = null };
                Report($"{NeverBound(p)} The value still fills the placeholder '{{{own}}}', which nothing else does. {NameAPlaceholder}");
            }
            else
            {
                unreachable.Add(i);
                Report($"{NeverBound(p)} {NotAParameter} {NameAPlaceholder}");
            }
        }

        // Plain query parameters: one per key. A query object's keys are settled by its prefix.
        var sentBy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (index, key, queryObject) in queryBindings)
        {
            if (queryObject is null && !sentBy.TryAdd(key, parameters[index].Name))
            {
                unreachable.Add(index);
                Report(ReadTwice(parameters[index], "query key", sentBy[key]));
            }
        }

        // A placeholder that is still free takes the value of a plain query parameter of its name.
        foreach (var placeholder in placeholders.Where(name => !filledBy.ContainsKey(name)))
        {
            foreach (var (index, key, queryObject) in queryBindings)
            {
                var named = string.Equals(key, placeholder, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(parameters[index].Name, placeholder, StringComparison.OrdinalIgnoreCase);
                if (queryObject is null && named && !unreachable.Contains(index) && parameters[index].FillsPlaceholder is null)
                {
                    parameters[index] = parameters[index] with { FillsPlaceholder = placeholder };
                    break;
                }
            }
        }

        return unreachable;
    }

    /// <summary>
    /// Makes a parameter required whose value the route cannot do without (#177): one that fills
    /// a placeholder the route does not match without, wherever the action lets the caller pass
    /// none. <c>mid/{x?}/tail</c> is another route than <c>mid/tail</c>, so <c>string? x = null</c>
    /// there is no optional parameter of the client method. Which placeholders those are is
    /// decided by <see cref="RouteTemplate.Slots"/>, as in the emitters, which refuse a missing
    /// value for them at run time (ADR 0030).
    /// </summary>
    private static void RequireWhatTheRouteNeeds(
        List<RestParameter> parameters, HashSet<int> unreachable, string route, HashSet<string> reportedPlaceholders, Action<SignWeaveDescriptor, string>? report)
    {
        var parts = RouteTemplate.Parse(route);
        // The parameter whose value is written into the placeholder; -1 for none.
        int IndexOf(RoutePart part)
        {
            for (var i = 0; i < parameters.Count; i++)
            {
                var p = parameters[i];
                var fills = p.Location == RestParameterLocation.Path
                    ? RouteTemplate.Names(part, p.BinderName ?? p.Name)
                    : p.FillsPlaceholder is { } filled && RouteTemplate.Names(part, filled);
                if (fills && !unreachable.Contains(i))
                    return i;
            }
            return -1;
        }

        var slots = RouteTemplate.Slots(
            parts,
            takesValue: part => IndexOf(part) >= 0,
            mayHaveNoValue: part => (part.IsOptional || part.HasDefault || part.IsCatchAll)
                && parameters[IndexOf(part)] is var p && (p.IsNullable || !p.IsRequired));
        foreach (var slot in slots)
        {
            if (slot is { CanBeLeftOut: false } && IndexOf(slot.Part) is var index && !parameters[index].IsRequired)
                parameters[index] = parameters[index] with { IsRequired = true };
        }

        // A placeholder nothing fills. Where the route matches without it, the clients leave it
        // out. Where it does not, it is sent as written (ADR 0028), which reaches the route
        // with a value nobody chose: that is reported, once per placeholder.
        for (var i = 0; i < parts.Count; i++)
        {
            if (parts[i].ParameterName is { } name && slots[i] is null && reportedPlaceholders.Add(name))
            {
                report?.Invoke(
                    DiagnosticCatalog.PlaceholderWithoutValue,
                    $"Nothing fills the placeholder '{{{name}}}' of the route '{route}': the action has no parameter for it, and the route does not match without it. "
                    + "It is sent as written. Give the action a parameter of that name, or take the placeholder out of the template.");
            }
        }
    }

    /// <summary>
    /// The names of the template's placeholders, whatever their form: plain, constrained,
    /// optional, default-valued or catch-all (#153). ASP.NET Core matches them to parameters
    /// without regard to case.
    /// </summary>
    private static HashSet<string> ExtractRouteParamNames(string path)
        => RouteTemplate.Parse(path)
            .Where(part => part.ParameterName is not null)
            .Select(part => part.ParameterName!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The JSON body the parameter is read from.</summary>
    private static RestBody JsonBody(IParameterSymbol parameter, TypeRegistry registry) => new()
    {
        Type = TypeRefBuilder.BuildJson(parameter.Type, registry),
        ContentType = "application/json",
        IsOptional = NullabilityAnalyzer.IsOptionalBody(parameter),
    };

    private static bool HasAttribute(ISymbol symbol, string fullName)
    {
        // A parameter of an override has the attributes of the parameter it overrides (#47).
        foreach (var attr in InheritedAttributes.Of(symbol))
        {
            if (attr.AttributeClass?.ToDisplayString() == fullName)
                return true;
        }
        return false;
    }
}
