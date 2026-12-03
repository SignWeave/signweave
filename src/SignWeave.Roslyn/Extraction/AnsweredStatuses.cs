using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// The success statuses an action answers with, as far as its own return statements show them
/// for certain (#298). Only a framework call or a framework result written directly in a return
/// statement of the action counts: <c>return Created(…)</c>, <c>return TypedResults.NoContent()</c>,
/// <c>return new AcceptedResult()</c>, <c>return StatusCode(202)</c>. What a helper method, a base
/// class, a filter, a local function or a lambda returns is not read, and neither is a status that
/// is no constant. The model gains nothing from this: it only feeds a warning.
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
