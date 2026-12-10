using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// An error response declared once for the whole API (ADR 0032): an error status (4xx, 5xx) and
/// the body written for it. <see cref="Type"/> is null for a declaration without a type;
/// <see cref="HasNoBody"/> is set for an explicit <c>typeof(void)</c>. <see cref="ContentTypes"/>
/// are the constant content types a global filter names (#334); none for a declaration of the
/// configuration, which names none. <see cref="OnlyWhereAnswered"/> is set for an entry of the
/// configuration with <c>scope: answered</c> (#358), whose index in <c>responses.global</c> is
/// <see cref="Entry"/>: its arm goes only to an operation that has an arm for the status already.
/// </summary>
internal sealed record GlobalResponse(
    int StatusCode, ITypeSymbol? Type, bool HasNoBody, IReadOnlyList<string>? ContentTypes = null, bool OnlyWhereAnswered = false, int? Entry = null);

/// <summary>What the backend answers app-wide, outside its actions (ADR 0032).</summary>
/// <param name="Global">The responses declared once for the whole API.</param>
/// <param name="EmptyErrorsAreProblemDetails">
/// Status code pages write a ProblemDetails body into an error response that has none.
/// </param>
/// <param name="Fallback">
/// What the fallback policy requires. It guards the operations without authorization metadata
/// of their own, and only while <paramref name="Controllers"/> requires nothing.
/// </param>
/// <param name="Controllers">
/// What <c>MapControllers().RequireAuthorization(…)</c> requires, of every operation and next
/// to its own metadata.
/// </param>
/// <param name="Filters">
/// What the <c>AuthorizeFilter</c>s among MVC's global filters require (#266), of every operation
/// without <c>[AllowAnonymous]</c>, next to its own metadata. Unlike <paramref name="Controllers"/>
/// it is no endpoint metadata, so the fallback policy still applies next to it.
/// </param>
/// <param name="InvalidModelState">
/// Which operations of a controller with <c>[ApiController]</c> get the 400 arm of the
/// framework's automatic model validation, with a <c>ValidationProblemDetails</c> (ADR 0035).
/// </param>
/// <param name="UnreadableAuthorization">
/// The authorization settings that are set but cannot be read (<c>SW2009</c>, #266), each a
/// policy of unknown content where it applies.
/// </param>
/// <param name="ResponseMetadataFilters">
/// MVC's global filters hold response metadata (#307): a response type, or another attribute
/// that implements <c>IApiResponseMetadataProvider</c>, except a <c>[Produces]</c> without a type.
/// ApiExplorer then applies no API convention to any action. Read from the source also where
/// <c>responses.global</c> replaces the detection of the global arms.
/// </param>
/// <param name="ProblemWriter">
/// Whether the backend calls <c>AddProblemDetails()</c> (#343), with or without status code pages,
/// and which problem writer comes first (#368). Where MVC's does, or the order is not read, MVC
/// writes a <c>TypedResults.ValidationProblem</c> of a controller action without its
/// <c>errors</c>, and a problem handed to the problem writer as a plain <c>ProblemDetails</c>
/// (<see cref="MvcMayWriteProblems"/>). Read from the source, whatever
/// <c>responses.emptyErrorBody</c> says; <c>responses.problemDetailsOrder</c> replaces it (#383),
/// also where the source calls no <c>AddProblemDetails()</c>.
/// </param>
/// <param name="ProblemWriterUnread">Why the order of the calls is not read, for the messages (#368).</param>
/// <param name="ProblemWriterDeclared">The order is the one <c>responses.problemDetailsOrder</c> says (#383), not read from the source.</param>
internal sealed record AppResponses(
    IReadOnlyList<GlobalResponse> Global,
    bool EmptyErrorsAreProblemDetails = false,
    RequiredAuthorization Fallback = RequiredAuthorization.None,
    RequiredAuthorization Controllers = RequiredAuthorization.None,
    InvalidModelStateResponse InvalidModelState = InvalidModelStateResponse.None,
    RequiredAuthorization Filters = RequiredAuthorization.None,
    UnreadableAuthorization UnreadableAuthorization = UnreadableAuthorization.None,
    bool ResponseMetadataFilters = false,
    ProblemWriterOrder ProblemWriter = ProblemWriterOrder.None,
    string? ProblemWriterUnread = null,
    bool ProblemWriterDeclared = false)
{
    public static AppResponses None { get; } = new([]);

    /// <summary>
    /// The backend calls <c>AddProblemDetails()</c>, and MVC's problem writer may come first: it
    /// does, or the order of the calls is not read (#368).
    /// </summary>
    public bool MvcMayWriteProblems => ProblemWriter is ProblemWriterOrder.MvcFirst or ProblemWriterOrder.Unread;
}

/// <summary>
/// Finds the app-wide response settings of a backend (ADR 0032) in its source, the way
/// <see cref="JsonOptionsDetector"/> finds its JSON options: by the standard registration calls,
/// following an options lambda as far as <see cref="ConfigurationLambda"/> does. A key of the
/// <c>responses</c> block in <c>signweave.yaml</c> replaces the detection of its setting.
/// </summary>
internal static class AppResponsesDetector
{
    private const string ProducesResponseType = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute";
    private const string ProducesResponseTypeOfT = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute<T>";
    private const string MvcOptions = "Microsoft.AspNetCore.Mvc.MvcOptions";
    private const string FilterCollection = "Microsoft.AspNetCore.Mvc.Filters.FilterCollection";
    private const string ResponseMetadataProvider = "Microsoft.AspNetCore.Mvc.ApiExplorer.IApiResponseMetadataProvider";
    private const string Produces = "Microsoft.AspNetCore.Mvc.ProducesAttribute";
    private const string ProducesOfT = "Microsoft.AspNetCore.Mvc.ProducesAttribute<T>";

    public static AppResponses Detect(Compilation compilation, ResponsesConfig? config, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var global = config?.Global is { } declared
            ? DeclaredGlobal(declared, compilation, diagnostics)
            : DetectGlobal(compilation, diagnostics);

        // Each key replaces the detection of its own setting, and with it the warning about
        // what detection found but could not read.
        var emptyErrors = config?.ResolveEmptyErrorBody() is { } body
            ? body == EmptyErrorBody.ProblemDetails
            : StatusCodePagesDetector.WritesProblemDetails(compilation, diagnostics);
        var authorization = AppAuthorizationDetector.Detect(
            compilation, diagnostics, config?.ResolveFallbackAuthorization(), config?.ResolveControllerAuthorization());

        // The key says which operations get the arm, and so that the response is there or not;
        // without it the source says whether it is there, for the default set of operations.
        var invalidRequests = config?.ResolveInvalidModelState()
            ?? (ApiBehaviorDetector.AnswersWithValidationProblem(compilation, diagnostics) ? InvalidModelStateResponse.Validation : InvalidModelStateResponse.None);

        // The key says the order, also where AddProblemDetails() is called in a package (#383).
        var (problemWriter, orderDeclared) = ProblemWriterOrderDetector.WithKey(
            ProblemWriterOrderDetector.Read(compilation, StatusCodePagesDetector.AddsProblemDetails(compilation)), config?.ResolveProblemDetailsOrder(), diagnostics);
        return new AppResponses(
            global, emptyErrors, authorization.Fallback, authorization.Controllers, invalidRequests, authorization.Filters, authorization.Unreadable,
            HasResponseMetadataFilter(compilation), problemWriter.Order, problemWriter.Why, orderDeclared);
    }

    // ── responses.global ──

    private static IReadOnlyList<GlobalResponse> DeclaredGlobal(
        IReadOnlyList<GlobalResponseConfig> declared, Compilation compilation, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var responses = new List<GlobalResponse>();
        for (var i = 0; i < declared.Count; i++)
        {
            var name = declared[i].Type!;
            var candidates = compilation.GetTypesByMetadataName(name);
            // The backend's own type first, should a referenced assembly have one of the same name.
            var type = candidates.FirstOrDefault(t => SymbolEqualityComparer.Default.Equals(t.ContainingAssembly, compilation.Assembly))
                ?? candidates.FirstOrDefault();
            if (type is null)
            {
                var suggestion = Spelling.Suggest(name, TypeNames(compilation.Assembly.GlobalNamespace));
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.UnknownConfigType,
                    $"responses.global[{i}].type",
                    $"the backend has no type '{name}', so the entry declares nothing. Write the type's full name, with its namespace."
                    + (suggestion is null ? string.Empty : $" Did you mean '{suggestion}'?")));
                continue;
            }

            // The name of a generic type names its definition. Without type arguments it is no
            // body: the arm would be typed with an unbound type parameter.
            if (type.IsGenericType)
            {
                diagnostics.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.UnknownConfigType,
                    $"responses.global[{i}].type",
                    $"'{name}' is a generic type, which cannot be named here because its type arguments cannot be given, so the entry declares nothing. "
                    + "Name a type without type parameters, for example a class of the backend that derives from the generic one."));
                continue;
            }

            // A status that is no error status was reported when the file was loaded (SW5002).
            var onlyWhereAnswered = declared[i].ResolveScope(i) == GlobalResponseScope.Answered;
            var entry = i;
            responses.AddRange(declared[i].Statuses
                .Where(GlobalResponseConfig.IsErrorStatus)
                .Select(status => new GlobalResponse(status, type, HasNoBody: false, OnlyWhereAnswered: onlyWhereAnswered, Entry: entry)));
        }
        return responses;
    }

    private static IEnumerable<string> TypeNames(INamespaceSymbol ns)
        => ns.GetTypeMembers().Select(t => t.ToDisplayString())
            .Concat(ns.GetNamespaceMembers().SelectMany(TypeNames));

    // ── Response types among MVC's global filters ──

    /// <summary>What reading the filters found.</summary>
    private sealed class Findings
    {
        public Dictionary<int, GlobalResponse> Responses { get; } = [];

        /// <summary>A response type was added whose status or type could not be read.</summary>
        public bool Unreadable { get; set; }

        /// <summary>The statuses of response types that are no error statuses.</summary>
        public SortedSet<int> NotErrors { get; } = [];
    }

    /// <summary>
    /// <c>options.Filters.Add(new ProducesResponseTypeAttribute(typeof(T), status))</c> (also
    /// <c>Insert</c>, the generic attribute and a subclass) in the options lambda of
    /// <c>AddControllers</c>, <c>AddControllersWithViews</c>, <c>AddMvc</c>, <c>AddMvcCore</c>,
    /// <c>AddMvcOptions</c> or <c>Configure&lt;MvcOptions&gt;</c>. A later declaration of a status
    /// replaces an earlier one. A condition around the call is not evaluated.
    /// </summary>
    private static IReadOnlyList<GlobalResponse> DetectGlobal(Compilation compilation, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        var findings = new Findings();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member || !ConfiguresMvcOptions(member, invocation, semanticModel))
                    continue;

                foreach (var body in invocation.ArgumentList.Arguments.SelectMany(a => ConfigurationLambda.Bodies(a.Expression, semanticModel)))
                    ReadFilters(body, compilation, findings);
            }
        }

        var problems = new List<string>();
        if (findings.Unreadable)
        {
            problems.Add(
                "A response type is added to MVC's global filters, but its status code or its type could not be read from that call, "
                + "so no operation gets an arm from it. Write the filter as new ProducesResponseTypeAttribute(typeof(T), status) with a constant status "
                + "where it is added.");
        }
        if (findings.NotErrors.Count > 0)
        {
            problems.Add(
                $"A response type is added to MVC's global filters for status {string.Join(", ", findings.NotErrors)}, which is no error status, "
                + "so no operation gets an arm from it: a global arm is declared for 400 to 599 only, and what an operation answers on success is declared by its action.");
        }
        if (problems.Count > 0)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.AppResponseSettingUnreadable,
                "responses.global",
                string.Join(" ", problems) + " Or declare the type and its statuses under responses.global in signweave.yaml, which replaces what is read from the source."));
        }

        return findings.Responses.Values.OrderBy(r => r.StatusCode).ToList();
    }

    /// <summary>
    /// Whether an options lambda adds response metadata to MVC's global filters (#307): the same
    /// calls <see cref="DetectGlobal"/> reads, with any filter whose type implements
    /// <c>IApiResponseMetadataProvider</c>. A <c>[Produces]</c> counts only with a type, as in
    /// ApiExplorer. Where the type of a filter cannot be bound, its written name decides.
    /// </summary>
    private static bool HasResponseMetadataFilter(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            var semanticModel = compilation.GetSemanticModel(tree);
            foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member || !ConfiguresMvcOptions(member, invocation, semanticModel))
                    continue;

                foreach (var body in invocation.ArgumentList.Arguments.SelectMany(a => ConfigurationLambda.Bodies(a.Expression, semanticModel)))
                {
                    if (AddsResponseMetadata(body, compilation))
                        return true;
                }
            }
        }
        return false;
    }

    private static bool AddsResponseMetadata(SyntaxNode body, Compilation compilation)
    {
        var model = ConfigurationLambda.ModelFor(body, compilation);
        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var method and ("Add" or "Insert"), Expression: var collection }
                || call.ArgumentList.Arguments.ElementAtOrDefault(method == "Insert" ? 1 : 0)?.Expression is not { } filter)
            {
                continue;
            }

            // Without a model, or without a bound type, the written name decides.
            if (model is null || model.GetTypeInfo(filter).Type is not INamedTypeSymbol { TypeKind: not TypeKind.Error } type)
            {
                if (collection.ToString().EndsWith("Filters", StringComparison.Ordinal)
                    && filter is ObjectCreationExpressionSyntax { Type: var written }
                    && written.ToString().Contains("Produces", StringComparison.Ordinal))
                {
                    return true;
                }
                continue;
            }

            if (!IsFilterCollection(collection, model) || !type.AllInterfaces.Any(i => i.ToDisplayString() == ResponseMetadataProvider))
                continue;
            if (!BaseTypes(type).Any(t => t.OriginalDefinition.ToDisplayString() is Produces or ProducesOfT))
                return true;
            // [Produces] is response metadata only with a type: Produces<T>, typeof(T) or Type = typeof(T).
            if (BaseTypes(type).Any(t => t.OriginalDefinition.ToDisplayString() == ProducesOfT)
                || (model.GetOperation(filter) is IObjectCreationOperation creation
                    && (creation.Arguments.Any(a => TypeOf(a.Value) is not null)
                        || creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>()
                            .Any(a => (a.Target as IPropertyReferenceOperation)?.Property.Name == "Type") == true)))
            {
                return true;
            }
        }
        return false;
    }

    internal static bool ConfiguresMvcOptions(MemberAccessExpressionSyntax member, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (member.Name.Identifier.ValueText is "AddControllers" or "AddControllersWithViews" or "AddMvc" or "AddMvcCore" or "AddMvcOptions")
            return true;

        // Configure<T> / PostConfigure<T> with T = MvcOptions, resolved semantically, with the
        // written name as a fallback when the model can't bind it.
        if (member.Name is not GenericNameSyntax { Identifier.ValueText: "Configure" or "PostConfigure", TypeArgumentList.Arguments: [var typeArgument] })
            return false;
        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { TypeArguments: [var resolved] })
            return resolved.ToDisplayString() == MvcOptions;
        return typeArgument.ToString().EndsWith("MvcOptions", StringComparison.Ordinal);
    }

    /// <summary>Reads the response types added to a filter collection in <paramref name="body"/>.</summary>
    private static void ReadFilters(SyntaxNode body, Compilation compilation, Findings findings)
    {
        // A helper of a referenced project is read with that project's model; the backend's
        // compilation does not own its syntax tree. Without a model a response type that is
        // written there counts as found and not read.
        if (ConfigurationLambda.ModelFor(body, compilation) is not { } semanticModel)
        {
            findings.Unreadable |= body.ToString().Contains("ProducesResponseType", StringComparison.Ordinal);
            return;
        }

        foreach (var call in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            // filters.Add(filter[, order]) and filters.Insert(index, filter).
            if (call.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: var method and ("Add" or "Insert"), Expression: var collection }
                || !IsFilterCollection(collection, semanticModel)
                || call.ArgumentList.Arguments.ElementAtOrDefault(method == "Insert" ? 1 : 0)?.Expression is not { } filter)
            {
                continue;
            }

            // Any other filter (an exception filter, an action filter) is none of our business.
            if (!IsResponseType(semanticModel.GetTypeInfo(filter).Type, filter))
                continue;

            if (semanticModel.GetOperation(filter) is not IObjectCreationOperation creation || Read(creation) is not { } response)
                findings.Unreadable = true;
            else if (!GlobalResponseConfig.IsErrorStatus(response.StatusCode))
                findings.NotErrors.Add(response.StatusCode);
            else
                findings.Responses[response.StatusCode] = response;
        }
    }

    /// <summary>
    /// MVC's filter collection, whatever it is called here: <c>options.Filters</c>, a variable it
    /// was assigned to, or a helper's parameter. Without a bound type, the name <c>Filters</c>.
    /// </summary>
    internal static bool IsFilterCollection(ExpressionSyntax collection, SemanticModel semanticModel)
        => semanticModel.GetTypeInfo(collection).Type is { TypeKind: not TypeKind.Error } type
            ? type.ToDisplayString() == FilterCollection
            : collection is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Filters" };

    private static bool IsResponseType(ITypeSymbol? type, ExpressionSyntax expression)
    {
        if (type is INamedTypeSymbol { TypeKind: not TypeKind.Error } named)
            return BaseTypes(named).Any(IsFrameworkAttribute);

        // An incomplete reference set: go by the written type name.
        return expression is ObjectCreationExpressionSyntax { Type: var written }
            && written.ToString().Contains("ProducesResponseTypeAttribute", StringComparison.Ordinal);
    }

    private static bool IsFrameworkAttribute(INamedTypeSymbol type)
        => type.OriginalDefinition.ToDisplayString() is ProducesResponseType or ProducesResponseTypeOfT;

    private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.BaseType)
            yield return current;
    }

    private static GlobalResponse? Read(IObjectCreationOperation creation)
    {
        if (creation.Type is not INamedTypeSymbol attribute)
            return null;

        int? status = null;
        ITypeSymbol? type = null;
        var explicitArguments = creation.Arguments.Where(a => a.ArgumentKind == ArgumentKind.Explicit).ToList();
        var contentTypes = new List<string>();

        if (IsFrameworkAttribute(attribute))
        {
            type = attribute is { IsGenericType: true, TypeArguments: [var generic] } ? generic : null;
            foreach (var argument in explicitArguments)
            {
                switch (argument.Parameter?.Name)
                {
                    case "statusCode":
                        if (Constant(argument.Value) is not { } code)
                            return null;
                        status = code;
                        break;
                    case "type":
                        if (TypeOf(argument.Value) is not { } named)
                            return null;
                        type = named;
                        break;
                    case "contentType" or "additionalContentTypes":
                        contentTypes.AddRange(Texts(argument.Value));
                        break;
                }
            }
        }
        else
        {
            // A subclass: what its constructor passes on is not read. It is understood only when
            // its arguments visibly are the two things a response type consists of, one type
            // and one status, and nothing else.
            if (explicitArguments.Count != 2
                || explicitArguments.Select(a => TypeOf(a.Value)).SingleOrDefault(t => t is not null) is not { } named
                || explicitArguments.Select(a => Constant(a.Value)).SingleOrDefault(c => c is not null) is not { } code)
            {
                return null;
            }
            (type, status) = (named, code);
        }

        foreach (var assignment in creation.Initializer?.Initializers.OfType<ISimpleAssignmentOperation>() ?? [])
        {
            switch ((assignment.Target as IPropertyReferenceOperation)?.Property.Name)
            {
                case "StatusCode":
                    if (Constant(assignment.Value) is not { } code)
                        return null;
                    status = code;
                    break;
                case "Type":
                    if (TypeOf(assignment.Value) is not { } named)
                        return null;
                    type = named;
                    break;
            }
        }

        if (status is not { } statusCode)
            return null;
        var isVoid = type?.SpecialType == SpecialType.System_Void;
        return new GlobalResponse(statusCode, isVoid ? null : type, isVoid, contentTypes);
    }

    /// <summary>The constant texts of a content type argument, a params array included.</summary>
    private static IEnumerable<string> Texts(IOperation value)
    {
        while (value is IConversionOperation conversion)
            value = conversion.Operand;
        IEnumerable<IOperation> elements = value switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
            ICollectionExpressionOperation collection => collection.Elements,
            _ => [value],
        };
        return elements.Select(e => e.ConstantValue).Where(c => c.HasValue).Select(c => c.Value).OfType<string>();
    }

    private static int? Constant(IOperation value)
        => value.ConstantValue is { HasValue: true, Value: int constant } ? constant : null;

    private static ITypeSymbol? TypeOf(IOperation value)
    {
        while (value is IConversionOperation conversion)
            value = conversion.Operand;
        return value is ITypeOfOperation { TypeOperand: { TypeKind: not TypeKind.Error } operand } ? operand : null;
    }
}
