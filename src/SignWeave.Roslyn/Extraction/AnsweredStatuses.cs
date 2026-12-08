using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// What an action answers, as far as its own return statements show it for certain. Only a
/// framework call or a framework result written directly in a return statement of the action
/// counts: <c>return Created(…)</c>, <c>return TypedResults.NoContent()</c>,
/// <c>return new AcceptedResult()</c>, <c>return StatusCode(202)</c>. What a helper method, a base
/// class, a filter, a local function or a lambda returns is not read, and neither is a status that
/// is no constant. The success statuses (#298) only feed a warning (<c>SW2024</c>). The arms never
/// come from here: the content type a body is written with (#334), a 400 written without
/// <c>errors</c> (#351) and a problem handed to the problem writer (#352) only say how a client
/// reads the arms the return type and the annotations declare, and the error statuses written
/// (#358) only say where an entry of <c>responses.global</c> with <c>scope: answered</c> applies.
/// </summary>
internal static class AnsweredStatuses
{
    /// <summary>One call a return statement makes, with the status it answers.</summary>
    /// <param name="Status">The status the call answers with.</param>
    /// <param name="Call">The call as the source writes it, without its arguments: <c>Created(…)</c>.</param>
    /// <param name="ValueType">The static type of the value the call writes, where it has one that is not <c>object</c>.</param>
    internal sealed record Answer(int Status, string Call, ITypeSymbol? ValueType);

    private const string ControllerBase = "Microsoft.AspNetCore.Mvc.ControllerBase";
    private const string TypedResults = "Microsoft.AspNetCore.Http.TypedResults";
    private const string Results = "Microsoft.AspNetCore.Http.Results";
    private const string MvcNamespace = "Microsoft.AspNetCore.Mvc";

    /// <summary>The statuses of the calls of <c>ControllerBase</c>, <c>TypedResults</c> and <c>Results</c>, by method name.</summary>
    private static readonly Dictionary<string, int> Calls = new(StringComparer.Ordinal)
    {
        ["Created"] = 201,
        ["CreatedAtAction"] = 201,
        ["CreatedAtRoute"] = 201,
        ["Accepted"] = 202,
        ["AcceptedAtAction"] = 202,
        ["AcceptedAtRoute"] = 202,
        ["NoContent"] = 204,
    };

    /// <summary>The framework's result classes of a fixed success status, by name, in <c>Microsoft.AspNetCore.Mvc</c>.</summary>
    private static readonly Dictionary<string, int> ResultClasses = new(StringComparer.Ordinal)
    {
        ["CreatedResult"] = 201,
        ["CreatedAtActionResult"] = 201,
        ["CreatedAtRouteResult"] = 201,
        ["AcceptedResult"] = 202,
        ["AcceptedAtActionResult"] = 202,
        ["AcceptedAtRouteResult"] = 202,
        ["NoContentResult"] = 204,
    };

    /// <summary>What the return statements of <paramref name="method"/> answer, in the order of the source.</summary>
    /// <param name="method">The action.</param>
    /// <param name="models">The semantic models of the backend's source.</param>
    public static IReadOnlyList<Answer> Of(IMethodSymbol method, SemanticModels models)
    {
        var answers = new List<Answer>();
        // A partial method has its body in the implementing part (#298).
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax declaration || models.Of(declaration.SyntaxTree) is not { } model)
                continue;

            foreach (var operand in Returned(declaration).SelectMany(Operands))
            {
                if (Read(operand, model) is { } answer)
                    answers.Add(answer);
            }
        }
        return answers;
    }

    /// <summary>The calls of <c>TypedResults</c> and <c>Results</c> that answer a fixed error status, by name.</summary>
    private static readonly Dictionary<string, int> ErrorCalls = new(StringComparer.Ordinal)
    {
        ["BadRequest"] = 400,
        ["ValidationProblem"] = 400,
        ["Unauthorized"] = 401,
        ["NotFound"] = 404,
        ["Conflict"] = 409,
        ["UnprocessableEntity"] = 422,
        ["InternalServerError"] = 500,
    };

    /// <summary>
    /// The error statuses (400 to 599) a return statement of <paramref name="method"/> visibly
    /// answers with (#358), for <c>responses.global</c> with <c>scope: answered</c>:
    /// <list type="bullet">
    ///   <item>a call of <c>ControllerBase</c> or a <c>new</c> MVC result whose class fixes the
    ///   status (<c>BadRequest()</c>, <c>BadRequest(value)</c>, <c>Unauthorized()</c>,
    ///   <c>NotFound()</c>, <c>Conflict()</c>, <c>UnprocessableEntity()</c>, also with a value;
    ///   <c>new BadRequestResult()</c>, <c>new NotFoundObjectResult(value)</c>, …);</item>
    ///   <item><c>StatusCode(n)</c>, <c>StatusCode(n, value)</c>, <c>new StatusCodeResult(n)</c>,
    ///   <c>Problem(statusCode: n)</c> and <c>ValidationProblem</c>'s 400 of <c>TypedResults</c>
    ///   and <c>Results</c>, with a constant status;</item>
    ///   <item>the calls of <c>TypedResults</c> and <c>Results</c> of a fixed error status
    ///   (<c>BadRequest</c>, <c>Unauthorized</c>, <c>NotFound</c>, <c>Conflict</c>,
    ///   <c>UnprocessableEntity</c>, <c>InternalServerError</c>).</item>
    /// </list>
    /// As for <see cref="Of"/>, what a helper method, a base class, a filter, a local function or a
    /// lambda returns is not read, and neither is a status that is no constant, a
    /// <c>Problem()</c> without a status, <c>ValidationProblem()</c> of <c>ControllerBase</c> (its
    /// factory says the status) or <c>Forbid()</c> and <c>Challenge()</c> (the authentication
    /// handler says it).
    /// </summary>
    public static IReadOnlySet<int> ErrorStatusesWritten(IMethodSymbol method, SemanticModels models)
    {
        var statuses = new HashSet<int>();
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax declaration || models.Of(declaration.SyntaxTree) is not { } model)
                continue;

            foreach (var operand in Returned(declaration).SelectMany(Operands))
            {
                if (ErrorStatus(model.GetOperation(operand)) is { } status and >= 400 and <= 599)
                    statuses.Add(status);
            }
        }
        return statuses;
    }

    private static int? ErrorStatus(IOperation? operation)
    {
        switch (operation)
        {
            case IInvocationOperation { TargetMethod: var called } invocation:
                var owner = called.ContainingType?.OriginalDefinition.ToDisplayString();
                if (owner == ControllerBase)
                {
                    if (called.Name is "StatusCode" or "Problem")
                        return ConstantStatus(invocation.Arguments);
                    if (called.Name is "ValidationProblem" or "Forbid" or "Challenge")
                        return null;
                    return invocation.Type is { } type && MvcResultClasses.Describe(type) is { Status: { } fixedStatus } ? fixedStatus : null;
                }
                if (owner is TypedResults or Results)
                {
                    if (called.Name is "StatusCode" or "Problem")
                        return ConstantStatus(invocation.Arguments);
                    return ErrorCalls.TryGetValue(called.Name, out var known) ? known : null;
                }
                return null;
            case IObjectCreationOperation { Type: INamedTypeSymbol type } creation when type.ContainingNamespace?.ToDisplayString() == MvcNamespace:
                if (type.Name == "StatusCodeResult")
                    return ConstantStatus(creation.Arguments);
                return MvcResultClasses.Describe(type) is { Status: { } classStatus } ? classStatus : null;
            default:
                return null;
        }
    }

    /// <summary>The status argument where it is a constant; null otherwise.</summary>
    private static int? ConstantStatus(IEnumerable<IArgumentOperation> arguments)
        => Argument(arguments, "statusCode") is { ConstantValue: { HasValue: true, Value: int status } } ? status : null;

    /// <summary>
    /// The error statuses for which a return statement of <paramref name="method"/> visibly writes
    /// a body as <c>application/problem+json</c> (#334): <c>TypedResults.Json</c> or
    /// <c>Results.Json</c> with that content type as a constant, or an MVC <c>ObjectResult</c>
    /// whose initializer adds it to <c>ContentTypes</c>. <c>AnyStatus</c> is set where such a call
    /// names its status with no constant: it may be any error status. As for <see cref="Of"/>,
    /// what a helper, a filter, a local function or a lambda writes is not read.
    /// </summary>
    public static (IReadOnlySet<int> Statuses, bool AnyStatus) ProblemJsonWritten(IMethodSymbol method, SemanticModels models)
    {
        var statuses = new HashSet<int>();
        var anyStatus = false;
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax declaration || models.Of(declaration.SyntaxTree) is not { } model)
                continue;

            foreach (var operand in Returned(declaration).SelectMany(Operands))
            {
                var (isProblemJson, status) = model.GetOperation(operand) switch
                {
                    IInvocationOperation invocation => JsonCall(invocation),
                    IObjectCreationOperation creation => ObjectResult(creation),
                    _ => (false, null),
                };
                if (!isProblemJson)
                    continue;
                if (status is { } known)
                    statuses.Add(known);
                else
                    anyStatus = true;
            }
        }
        return (statuses, anyStatus);
    }

    /// <summary>
    /// Whether a return statement of <paramref name="method"/> answers a 400 that MVC writes as a
    /// <c>ProblemDetails</c> without <c>errors</c> (#351): <c>BadRequest()</c> or
    /// <c>StatusCode(400)</c> of <c>ControllerBase</c> without a value, <c>new BadRequestResult()</c>
    /// or <c>new StatusCodeResult(400)</c>, which the client error mapping of
    /// <c>[ApiController]</c> writes, and <c>Problem(…)</c> of <c>ControllerBase</c> with the
    /// constant status 400. As for <see cref="Of"/>, what a helper, a filter, a local function or
    /// a lambda returns is not read, and neither is a status that is no constant.
    /// </summary>
    public static bool BadRequestWithoutErrorsWritten(IMethodSymbol method, SemanticModels models)
    {
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax declaration || models.Of(declaration.SyntaxTree) is not { } model)
                continue;

            foreach (var operand in Returned(declaration).SelectMany(Operands))
            {
                var empty = model.GetOperation(operand) switch
                {
                    IInvocationOperation { TargetMethod: var called } invocation
                        when called.ContainingType?.OriginalDefinition.ToDisplayString() == ControllerBase
                        => called.Name switch
                        {
                            "BadRequest" => called.Parameters.IsEmpty,
                            "StatusCode" => called.Parameters.Length == 1 && IsBadRequest(invocation.Arguments),
                            // Without a status it answers 500.
                            "Problem" => IsBadRequest(invocation.Arguments),
                            _ => false,
                        },
                    IObjectCreationOperation { Type: INamedTypeSymbol type } creation when type.ContainingNamespace?.ToDisplayString() == MvcNamespace
                        => type.Name == "BadRequestResult" || (type.Name == "StatusCodeResult" && IsBadRequest(creation.Arguments)),
                    _ => false,
                };
                if (empty)
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// The static types of the problems that a return statement of <paramref name="method"/>
    /// hands to the problem writer (#352): the argument of <c>TypedResults.Problem(problemDetails)</c>
    /// or <c>Results.Problem(problemDetails)</c>, the overload that takes the object. The other
    /// overloads build a plain <c>ProblemDetails</c>, which has no members of a subclass to lose.
    /// The status is the object's own <c>Status</c>, not an argument of the call, so it is not
    /// read. As for <see cref="Of"/>, what a helper, a filter, a local function or a lambda
    /// returns is not read.
    /// </summary>
    public static IReadOnlyList<ITypeSymbol> ProblemsWritten(IMethodSymbol method, SemanticModels models)
    {
        var problems = new List<ITypeSymbol>();
        foreach (var reference in (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is not MethodDeclarationSyntax declaration || models.Of(declaration.SyntaxTree) is not { } model)
                continue;

            foreach (var operand in Returned(declaration).SelectMany(Operands))
            {
                if (model.GetOperation(operand) is IInvocationOperation { TargetMethod: { Name: "Problem", Parameters: [{ Name: "problemDetails" }] } called } invocation
                    && called.ContainingType?.OriginalDefinition.ToDisplayString() is TypedResults or Results
                    && Argument(invocation.Arguments, "problemDetails")?.Type is { } type)
                {
                    problems.Add(type);
                }
            }
        }
        return problems;
    }

    private static bool IsBadRequest(IEnumerable<IArgumentOperation> arguments)
        => Argument(arguments, "statusCode") is { ConstantValue: { HasValue: true, Value: 400 } };

    /// <summary><c>TypedResults.Json(value, contentType: "application/problem+json", statusCode: n)</c>.</summary>
    private static (bool IsProblemJson, int? Status) JsonCall(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (method.Name != "Json" || method.ContainingType?.OriginalDefinition.ToDisplayString() is not (TypedResults or Results))
            return (false, null);
        if (Argument(invocation.Arguments, "contentType") is not { ConstantValue: { HasValue: true, Value: string contentType } }
            || !ResponseAnnotations.IsProblemJson(contentType))
        {
            return (false, null);
        }
        // Without a status the call answers 200, which is no error.
        return Argument(invocation.Arguments, "statusCode") switch
        {
            null or { ConstantValue: { HasValue: true, Value: null } } => (false, null),
            { ConstantValue: { HasValue: true, Value: int status } } => (status is >= 400 and <= 599, status),
            _ => (true, null),
        };
    }

    /// <summary><c>new ObjectResult(value) { StatusCode = n, ContentTypes = { "application/problem+json" } }</c>.</summary>
    private static (bool IsProblemJson, int? Status) ObjectResult(IObjectCreationOperation creation)
    {
        if (creation.Type is not INamedTypeSymbol type || type.ContainingNamespace?.ToDisplayString() != MvcNamespace)
            return (false, null);
        var isProblemJson = false;
        int? status = null;
        var statusIsConstant = true;
        foreach (var initializer in creation.Initializer?.Initializers ?? [])
        {
            switch (initializer)
            {
                case ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.Name: "StatusCode" } } assignment:
                    status = WithoutConversion(assignment.Value).ConstantValue is { HasValue: true, Value: int code } ? code : null;
                    statusIsConstant = status is not null;
                    break;
                case IMemberInitializerOperation { InitializedMember: IPropertyReferenceOperation { Property.Name: "ContentTypes" } } member:
                    isProblemJson |= member.Initializer is IObjectOrCollectionInitializerOperation collection
                        && collection.Initializers.OfType<IInvocationOperation>()
                            .SelectMany(add => add.Arguments)
                            .Any(a => WithoutConversion(a.Value).ConstantValue is { HasValue: true, Value: string text } && ResponseAnnotations.IsProblemJson(text));
                    break;
            }
        }
        if (!isProblemJson)
            return (false, null);
        if (!statusIsConstant)
            return (true, null);
        // Without an assigned status, the class's own (NotFoundObjectResult: 404).
        status ??= MvcResultClasses.Describe(type) is { IsKnown: true, Status: { } fixedStatus } ? fixedStatus : null;
        return status is >= 400 and <= 599 ? (true, status) : (false, null);
    }

    /// <summary>
    /// The expressions the method's own return statements return: an expression body, and the
    /// return statements of a block body, also inside if, switch, try and loops, but not those of a
    /// local function or a lambda.
    /// </summary>
    private static IEnumerable<ExpressionSyntax> Returned(MethodDeclarationSyntax declaration)
    {
        if (declaration.ExpressionBody is { } arrow)
            return [arrow.Expression];
        if (declaration.Body is not { } body)
            return [];
        return body
            .DescendantNodes(node => node is not (LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax))
            .OfType<ReturnStatementSyntax>()
            .Select(r => r.Expression)
            .OfType<ExpressionSyntax>();
    }

    /// <summary>The values a returned expression may be: the branches of a conditional or a switch expression, behind parentheses, a cast and an await.</summary>
    private static IEnumerable<ExpressionSyntax> Operands(ExpressionSyntax expression) => expression switch
    {
        ParenthesizedExpressionSyntax parenthesized => Operands(parenthesized.Expression),
        CastExpressionSyntax cast => Operands(cast.Expression),
        AwaitExpressionSyntax awaited => Operands(awaited.Expression),
        ConditionalExpressionSyntax conditional => Operands(conditional.WhenTrue).Concat(Operands(conditional.WhenFalse)),
        SwitchExpressionSyntax switched => switched.Arms.SelectMany(a => Operands(a.Expression)),
        _ => [expression],
    };

    private static Answer? Read(ExpressionSyntax expression, SemanticModel model) => model.GetOperation(expression) switch
    {
        IInvocationOperation invocation => FromCall(invocation),
        IObjectCreationOperation { Type: INamedTypeSymbol type } creation when type.ContainingNamespace?.ToDisplayString() == MvcNamespace
            => FromResultClass(creation, type),
        _ => null,
    };

    private static Answer? FromCall(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        var owner = method.ContainingType?.OriginalDefinition.ToDisplayString();
        if (owner is not (ControllerBase or TypedResults or Results))
            return null;

        var call = (owner == ControllerBase ? "" : method.ContainingType!.Name + ".") + method.Name + "(…)";
        // StatusCode(n) and StatusCode(n, value): only a constant 2xx is certain.
        if (method.Name == "StatusCode")
            return ConstantSuccess(invocation.Arguments) is { } status ? new Answer(status, call, ValueType(invocation.Arguments)) : null;
        return Calls.TryGetValue(method.Name, out var known) ? new Answer(known, call, ValueType(invocation.Arguments)) : null;
    }

    private static Answer? FromResultClass(IObjectCreationOperation creation, INamedTypeSymbol type)
    {
        var call = "new " + type.Name + "(…)";
        if (type.Name == "StatusCodeResult")
            return ConstantSuccess(creation.Arguments) is { } status ? new Answer(status, call, null) : null;
        return ResultClasses.TryGetValue(type.Name, out var known) ? new Answer(known, call, ValueType(creation.Arguments)) : null;
    }

    /// <summary>The status argument where it is a constant 2xx; null otherwise.</summary>
    private static int? ConstantSuccess(IEnumerable<IArgumentOperation> arguments)
        => Argument(arguments, "statusCode") is { ConstantValue: { HasValue: true, Value: int status } } && status is >= 200 and < 300 ? status : null;

    private static IOperation? Argument(IEnumerable<IArgumentOperation> arguments, string parameter)
        => arguments.FirstOrDefault(a => a.Parameter?.Name == parameter)?.Value is { } value ? WithoutConversion(value) : null;

    /// <summary>The static type of the value argument, where it has one that is not <c>object</c>.</summary>
    private static ITypeSymbol? ValueType(IEnumerable<IArgumentOperation> arguments)
        => Argument(arguments, "value")?.Type is { SpecialType: not SpecialType.System_Object } type ? type : null;

    /// <summary>
    /// How <c>typeof</c> names a type in an annotation: with its enclosing types (<c>Outer.Inner</c>),
    /// keywords for the special types, <c>int?</c> for a nullable value type, and no <c>?</c> for a
    /// reference type, which <c>typeof</c> refuses.
    /// </summary>
    private static readonly SymbolDisplayFormat TypeOfFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypes,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>
    /// The text of <c>typeof(…)</c> for <paramref name="type"/>, or null where an annotation
    /// cannot name it: a type parameter, an anonymous type, <c>dynamic</c>, a pointer, a type with
    /// errors, or a type that contains one of these.
    /// </summary>
    public static string? TypeOfText(ITypeSymbol type) => Nameable(type) ? type.ToDisplayString(TypeOfFormat) : null;

    private static bool Nameable(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => Nameable(array.ElementType),
        INamedTypeSymbol named => !named.IsAnonymousType
            && named.TypeKind != TypeKind.Error
            && named.TypeArguments.All(Nameable)
            && (named.ContainingType is null || Nameable(named.ContainingType)),
        _ => false,
    };

    private static IOperation WithoutConversion(IOperation operation)
        => operation is IConversionOperation { IsImplicit: true } conversion ? WithoutConversion(conversion.Operand) : operation;
}
