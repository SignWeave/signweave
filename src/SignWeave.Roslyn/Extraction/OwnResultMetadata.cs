using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// What a result type that is none of the framework's <c>HttpResults</c> types says about its
/// response through <c>IEndpointMetadataProvider.PopulateMetadata</c> (#333, ADR 0019, addendum).
/// ASP.NET Core calls it for a controller action's return type: the type itself, also in a
/// <c>Task</c> or a <c>ValueTask</c>, and every member of <c>Results&lt;…&gt;</c>, also of one nested
/// in it; ApiExplorer, and every OpenAPI document, lists the <c>ProducesResponseTypeMetadata</c> it
/// adds. A status read here is an annotation (<see cref="ResponseAnnotations.Annotation"/>) that
/// adds to the arms the action has without it.
/// </summary>
/// <remarks>
/// Only the unambiguous form is read: a body (block or expression) made of statements that each
/// are <c>builder.Metadata.Add(new ProducesResponseTypeMetadata(status, typeof(T), contentTypes))</c>,
/// next to <c>ArgumentNullException.ThrowIfNull</c> of a parameter, as the framework's own result
/// types write it; the implementation may be in a base class, or the implementing part of a
/// partial method. The status is a constant, or a static property, of a type or reached through a
/// type parameter (<c>TCode.Value</c>), whose getter returns a constant for the type argument of
/// the use site. The type is <c>typeof(X)</c> of a concrete type or of the type parameters of the
/// type that declares the implementation, substituted; <c>typeof(void)</c> says there is no body.
/// Of the content types, the first counts, as of an annotation. Everything else is not read, with
/// the reason the warning <c>SW2027</c> gives; so is whatever makes the reading fail.
/// </remarks>
internal static class OwnResultMetadata
{
    private const string Provider = "Microsoft.AspNetCore.Http.Metadata.IEndpointMetadataProvider";
    private const string Metadata = "Microsoft.AspNetCore.Http.ProducesResponseTypeMetadata";
    private const string EndpointBuilder = "Microsoft.AspNetCore.Builder.EndpointBuilder";
    private const string ResponseTypeAttribute = "Microsoft.AspNetCore.Mvc.ProducesResponseTypeAttribute";
    private const string HttpResultsNamespace = "Microsoft.AspNetCore.Http.HttpResults";
    private const string HttpResult = "Microsoft.AspNetCore.Http.IResult";
    private const string ActionResult = "Microsoft.AspNetCore.Mvc.IActionResult";

    /// <summary>
    /// A result type of the return type whose metadata the framework reads, and what was read of it.
    /// </summary>
    /// <param name="Type">The type, with the type arguments of the use site.</param>
    /// <param name="InResults">Whether it is a member of <c>Results&lt;…&gt;</c>; otherwise the return type itself.</param>
    /// <param name="IsProvider">Whether it implements <c>IEndpointMetadataProvider</c>.</param>
    /// <param name="Annotations">The responses read from it.</param>
    /// <param name="Unread">What could not be read, each with its reason; empty where all was read.</param>
    /// <param name="InSource">
    /// Whether the backend's source declares what says the response (its <c>PopulateMetadata</c>,
    /// or the type where it has none), so that the backend can change it: not for a type of a
    /// referenced assembly or of the framework.
    /// </param>
    internal sealed record Reading(
        INamedTypeSymbol Type,
        bool InResults,
        bool IsProvider,
        IReadOnlyList<ResponseAnnotations.Annotation> Annotations,
        IReadOnlyList<string> Unread,
        bool InSource);

    /// <summary>
    /// The result types in <paramref name="returnType"/> that are none of the framework's
    /// <c>HttpResults</c> types, where the framework reads their metadata, each read: a member of
    /// <c>Results&lt;…&gt;</c>, also of one nested in it, and a return type that implements
    /// <c>IEndpointMetadataProvider</c> and is a result (<c>IResult</c>, <c>IActionResult</c>), each
    /// also in a <c>Task</c> or a <c>ValueTask</c>. Not <c>ActionResult&lt;T&gt;</c>, whose <c>T</c>
    /// the framework takes as a value, and not a type the action returns behind <c>IActionResult</c>.
    /// </summary>
    public static IReadOnlyList<Reading> Of(ITypeSymbol returnType, SemanticModels? models)
    {
        if (Unwrap(returnType) is not INamedTypeSymbol named)
            return [];

        if (IsResults(named))
        {
            return Members(named)
                .Where(t => t.ContainingNamespace?.ToDisplayString() != HttpResultsNamespace)
                .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
                .Select(t => Read(t, inResults: true, models))
                .ToList();
        }

        if (named.TypeKind is TypeKind.Class or TypeKind.Struct
            && named.ContainingNamespace?.ToDisplayString() != HttpResultsNamespace
            && ProviderOf(named) is not null
            && named.AllInterfaces.Any(i => i.ToDisplayString() is HttpResult or ActionResult))
        {
            return [Read(named, inResults: false, models)];
        }
        return [];
    }

    /// <summary>The types the responses of the return type's own results name, for the type graph.</summary>
    public static IEnumerable<ITypeSymbol> ReferencedTypes(ITypeSymbol returnType, SemanticModels? models)
        => Of(returnType, models).SelectMany(r => r.Annotations).Where(a => a.Type is not null).Select(a => a.Type!);

    private static ITypeSymbol? Unwrap(ITypeSymbol type)
        => type is INamedTypeSymbol { TypeArguments.Length: 1 } named
           && named.OriginalDefinition.ToDisplayString() is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
            ? named.TypeArguments[0]
            : type;

    private static bool IsResults(INamedTypeSymbol named)
        => named.ContainingNamespace?.ToDisplayString() == HttpResultsNamespace && named.OriginalDefinition.Name == "Results"
           && named.TypeArguments.Length >= 1;

    /// <summary>
    /// The members of a <c>Results&lt;…&gt;</c>, with those of a <c>Results&lt;…&gt;</c> nested in
    /// it at any depth in its place: the framework reads a nested one's members as its own
    /// (ApiExplorer lists them, and the server answers with them).
    /// </summary>
    internal static IEnumerable<INamedTypeSymbol> Members(INamedTypeSymbol results)
        => results.TypeArguments.OfType<INamedTypeSymbol>().SelectMany(t => IsResults(t) ? Members(t) : [t]);

    private static INamedTypeSymbol? ProviderOf(INamedTypeSymbol type)
        => type.AllInterfaces.FirstOrDefault(i => i.ToDisplayString() == Provider);

    /// <summary>Whether a syntax reference is part of the backend's compilations.</summary>
    private static bool InCompilations(SyntaxReference reference, SemanticModels? models)
        => models?.Of(reference.SyntaxTree) is not null;

    /// <summary>
    /// The reading of one type. Whatever this code does not expect (a symbol it cannot build, an
    /// exception of Roslyn) is a reason for not reading the type, never a failed run.
    /// </summary>
    private static Reading Read(INamedTypeSymbol type, bool inResults, SemanticModels? models)
        => Guarded(type, inResults, () => ReadCore(type, inResults, models));

    /// <summary>The reading <paramref name="read"/> gives; where it throws, the type not read, with the exception as the reason.</summary>
    internal static Reading Guarded(INamedTypeSymbol type, bool inResults, Func<Reading> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new(type, inResults, IsProvider: true, [], [$"reading its PopulateMetadata failed ({exception.GetType().Name}: {Shorten(exception.Message)})"], InSource: false);
        }
    }

    private static Reading ReadCore(INamedTypeSymbol type, bool inResults, SemanticModels? models)
    {
        var typeInSource = type.OriginalDefinition.DeclaringSyntaxReferences.Any(r => InCompilations(r, models));
        Reading Unread(string reason, bool isProvider = true, bool? inSource = null) => new(type, inResults, isProvider, [], [reason], inSource ?? typeInSource);

        if (ProviderOf(type) is not { } provider)
            return Unread("it does not implement IEndpointMetadataProvider, so nothing declares its status or its body", isProvider: false);

        if (provider.GetMembers("PopulateMetadata").OfType<IMethodSymbol>().FirstOrDefault() is not { } member
            || type.FindImplementationForInterfaceMember(member) is not IMethodSymbol implementation)
        {
            return Unread("its PopulateMetadata cannot be found");
        }

        // A partial method has its body in its implementing part.
        var source = implementation.OriginalDefinition.PartialImplementationPart ?? implementation.OriginalDefinition;
        var references = source.DeclaringSyntaxReferences;
        if (references.Length == 0)
            return Unread($"its PopulateMetadata is declared in {implementation.ContainingAssembly?.Name ?? "an assembly"}, whose source is not read", inSource: false);

        var declaration = references.Select(r => r.GetSyntax()).OfType<MethodDeclarationSyntax>().FirstOrDefault(d => d.Body is not null || d.ExpressionBody is not null);
        if (declaration is null)
            return Unread("its PopulateMetadata has no body");

        if (models is null || models.Of(declaration.SyntaxTree) is not { } model)
            return Unread("the source of its PopulateMetadata is not part of the backend's compilations", inSource: false);

        Reading UnreadInSource(string reason) => Unread(reason, inSource: true);
        IReadOnlyList<ExpressionSyntax> expressions;
        if (declaration.ExpressionBody is { } arrow)
        {
            expressions = [arrow.Expression];
        }
        else if (declaration.Body is { } block)
        {
            if (block.Statements.FirstOrDefault(s => s is not ExpressionStatementSyntax) is { } other)
                return UnreadInSource($"its PopulateMetadata has a statement that is not read ({Kind(other)}), so what it adds depends on code SignWeave does not follow");
            expressions = block.Statements.Cast<ExpressionStatementSyntax>().Select(s => s.Expression).ToList();
        }
        else
        {
            return UnreadInSource("its PopulateMetadata has no body");
        }

        // The type arguments as the type that declares the implementation sees them: a base class
        // (ProblemBase<Code422, ShortageProblem>) has its own type parameters.
        var substitution = Substitution(implementation.ContainingType);
        var annotations = new List<ResponseAnnotations.Annotation>();
        var unread = new List<string>();
        foreach (var expression in expressions)
        {
            switch (Statement(expression, model, substitution, models))
            {
                case { Annotation: { } annotation }:
                    annotations.Add(annotation);
                    break;
                case { Reason: { } reason }:
                    unread.Add(reason);
                    break;
            }
        }

        if (annotations.Count == 0 && unread.Count == 0)
            unread.Add("its PopulateMetadata adds no response metadata");
        return new Reading(type, inResults, true, annotations, unread, InSource: true);
    }

    private static string Kind(StatementSyntax statement) => statement switch
    {
        IfStatementSyntax => "an if",
        LocalDeclarationStatementSyntax => "a local declaration",
        ForStatementSyntax or ForEachStatementSyntax or WhileStatementSyntax or DoStatementSyntax => "a loop",
        SwitchStatementSyntax => "a switch",
        ReturnStatementSyntax => "a return",
        TryStatementSyntax => "a try",
        _ => statement.Kind().ToString(),
    };

    /// <summary>One statement: its annotation, its reason for not being read, or neither (a guard).</summary>
    private readonly record struct Outcome(ResponseAnnotations.Annotation? Annotation, string? Reason);

    private static Outcome Statement(ExpressionSyntax expression, SemanticModel model, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution, SemanticModels models)
    {
        var text = Shorten(expression.ToString());
        if (model.GetOperation(expression) is not IInvocationOperation invocation)
            return new(null, $"its PopulateMetadata has {text}, which is not read");

        var target = invocation.TargetMethod;
        // ArgumentNullException.ThrowIfNull(builder): the guard the framework's own result types write.
        if (target.Name == "ThrowIfNull" && target.ContainingType?.ToDisplayString() == "System.ArgumentNullException"
            && invocation.Arguments.Length > 0 && Strip(invocation.Arguments[0].Value) is IParameterReferenceOperation)
        {
            return default;
        }

        var isMetadataAdd = target.Name == "Add" && invocation.Arguments.Length == 1
            && invocation.Instance is IPropertyReferenceOperation { Property.Name: "Metadata" } metadata
            && metadata.Property.ContainingType?.ToDisplayString() == EndpointBuilder
            && metadata.Instance is IParameterReferenceOperation;
        if (!isMetadataAdd)
            return new(null, $"its PopulateMetadata calls {Shorten(target.ContainingType?.Name + "." + target.Name)}, which is not read");

        var added = Strip(invocation.Arguments[0].Value);
        if (added is IObjectCreationOperation { Type: INamedTypeSymbol attribute } && Derives(attribute, ResponseTypeAttribute))
            return new(null, $"it adds a {attribute.Name}, which is no response metadata of an endpoint: ApiExplorer does not list it");
        if (added is not IObjectCreationOperation { Type: INamedTypeSymbol created } creation || created.ToDisplayString() != Metadata)
            return new(null, $"its PopulateMetadata adds {text}; only a new ProducesResponseTypeMetadata(…) is read");
        if (creation.Initializer is not null)
            return new(null, $"its PopulateMetadata adds {text} with an object initializer, which is not read");

        int? status = null;
        ITypeSymbol? body = null;
        var hasType = false;
        string? contentType = null;
        IReadOnlyList<string> additionalContentTypes = [];
        foreach (var argument in creation.Arguments)
        {
            if (argument.ArgumentKind == ArgumentKind.DefaultValue)
                continue;
            var value = Strip(argument.Value);
            switch (argument.Parameter?.Name)
            {
                case "statusCode":
                    if (Status(value, substitution, models) is not { } read)
                        return new(null, $"the status {Shorten(argument.Value.Syntax.ToString())} in {text} is no constant, and no static property of a type argument that returns one");
                    status = read;
                    break;
                case "type":
                    if (value.ConstantValue is { HasValue: true, Value: null })
                        break;
                    if (value is ITypeOfOperation { TypeOperand: var operand } && HasArrayOverTypeParameter(operand))
                        return new(null, $"the type {Shorten(argument.Value.Syntax.ToString())} in {text} is an array over a type parameter, which is not read");
                    if (value is not ITypeOfOperation typeOf || Substitute(typeOf.TypeOperand, substitution) is not { } substituted)
                        return new(null, $"the type {Shorten(argument.Value.Syntax.ToString())} in {text} is no typeof of a concrete type or of a type parameter of the result type");
                    body = substituted;
                    hasType = true;
                    break;
                case "contentTypes":
                    if (ContentTypes(value) is not { } contentTypes)
                        return new(null, $"the content types in {text} are no constants");
                    contentType = contentTypes.FirstOrDefault();
                    additionalContentTypes = [.. contentTypes.Skip(1)];
                    break;
                default:
                    if (!value.ConstantValue.HasValue)
                        return new(null, $"the argument {Shorten(argument.Value.Syntax.ToString())} in {text} is no constant");
                    break;
            }
        }

        if (status is not { } statusCode)
            return new(null, $"{text} names no status");
        // Measured on .NET 10: ApiExplorer does not list metadata without a type, for any status.
        if (!hasType)
            return new(null, $"it declares the status {statusCode} without a type, which ApiExplorer does not list either");

        var isVoid = body!.SpecialType == SpecialType.System_Void;
        return new(new ResponseAnnotations.Annotation(statusCode, isVoid ? null : body, isVoid, contentType, additionalContentTypes), null);
    }

    private static IOperation Strip(IOperation operation)
    {
        while (operation is IConversionOperation { IsImplicit: true } conversion)
            operation = conversion.Operand;
        return operation;
    }

    private static bool Derives(INamedTypeSymbol type, string name)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.OriginalDefinition.ToDisplayString() is var display && (display == name || display == name + "<T>"))
                return true;
        }
        return false;
    }

    private static string Shorten(string text)
    {
        var flat = string.Join(" ", text.Split((char[])['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return flat.Length <= 120 ? flat : flat[..117] + "…";
    }

    /// <summary>The type arguments of the use site, by the type parameters of the definition (and of the types it is nested in).</summary>
    private static Dictionary<ITypeParameterSymbol, ITypeSymbol> Substitution(INamedTypeSymbol type)
    {
        var map = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(SymbolEqualityComparer.Default);
        for (var current = type; current is not null; current = current.ContainingType)
        {
            var parameters = current.OriginalDefinition.TypeParameters;
            for (var i = 0; i < parameters.Length && i < current.TypeArguments.Length; i++)
                map[parameters[i]] = current.TypeArguments[i];
        }
        return map;
    }

    /// <summary>
    /// The type with the use site's type arguments; null where it keeps a type parameter that is
    /// not the result type's, or is unbound. A type nested in a generic type
    /// (<c>Box&lt;T&gt;.Item</c>) is the member of its substituted containing type.
    /// </summary>
    private static ITypeSymbol? Substitute(ITypeSymbol type, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution)
    {
        if (!HasTypeParameter(type))
            return type is INamedTypeSymbol { IsUnboundGenericType: true } ? null : type;

        switch (type)
        {
            case ITypeParameterSymbol parameter:
                return substitution.TryGetValue(parameter, out var argument) && !HasTypeParameter(argument) ? argument : null;
            case INamedTypeSymbol { IsUnboundGenericType: true }:
                return null;
            case INamedTypeSymbol named:
                var arguments = new List<ITypeSymbol>();
                foreach (var a in named.TypeArguments)
                {
                    if (Substitute(a, substitution) is not { } s)
                        return null;
                    arguments.Add(s);
                }

                INamedTypeSymbol definition;
                if (named.ContainingType is { } containing)
                {
                    if (Substitute(containing, substitution) is not INamedTypeSymbol container
                        || container.GetTypeMembers(named.Name, named.Arity).FirstOrDefault() is not { } member)
                    {
                        return null;
                    }
                    definition = member;
                }
                else
                {
                    definition = named.OriginalDefinition;
                }
                return named.Arity == 0 ? definition : definition.Construct([.. arguments]);
            // An array over a type parameter would need the compilation to build it; not read.
            default:
                return null;
        }
    }

    /// <summary>Whether a type parameter is part of the type: an argument, an element, or one of the types it is nested in.</summary>
    private static bool HasTypeParameter(ITypeSymbol type) => type switch
    {
        ITypeParameterSymbol => true,
        IArrayTypeSymbol array => HasTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(HasTypeParameter) || (named.ContainingType is { } containing && HasTypeParameter(containing)),
        _ => false,
    };

    /// <summary>Whether the type is, or has as a type argument, an array over a type parameter (<c>T[]</c>, <c>List&lt;T[]&gt;</c>).</summary>
    private static bool HasArrayOverTypeParameter(ITypeSymbol type) => type switch
    {
        IArrayTypeSymbol array => HasTypeParameter(array.ElementType) || HasArrayOverTypeParameter(array.ElementType),
        INamedTypeSymbol named => named.TypeArguments.Any(HasArrayOverTypeParameter) || (named.ContainingType is { } containing && HasArrayOverTypeParameter(containing)),
        _ => false,
    };

    private static IReadOnlyList<string>? ContentTypes(IOperation value)
    {
        if (value.ConstantValue is { HasValue: true, Value: null })
            return [];
        IEnumerable<IOperation> elements = value switch
        {
            IArrayCreationOperation { Initializer: { } initializer } => initializer.ElementValues,
            ICollectionExpressionOperation collection => collection.Elements,
            _ => [value],
        };
        var texts = new List<string>();
        foreach (var element in elements)
        {
            if (Strip(element).ConstantValue is not { HasValue: true, Value: string text })
                return null;
            texts.Add(text);
        }
        return texts;
    }

    /// <summary>
    /// A constant status; or a static property, reached through a type parameter (<c>TCode.Value</c>)
    /// or named on a type, whose getter returns a constant for the type argument of the use site.
    /// </summary>
    private static int? Status(IOperation value, Dictionary<ITypeParameterSymbol, ITypeSymbol> substitution, SemanticModels models)
    {
        if (value.ConstantValue is { HasValue: true, Value: int constant })
            return constant;
        if (value is not IPropertyReferenceOperation { Instance: null, Property: var property } reference)
            return null;

        // TCode.Value: the member the type argument of the use site implements.
        if (reference.ConstrainedToType is ITypeParameterSymbol parameter)
        {
            if (!substitution.TryGetValue(parameter, out var argument) || argument is not INamedTypeSymbol concrete)
                return null;
            if (concrete.FindImplementationForInterfaceMember(property) is not IPropertySymbol implemented)
                return null;
            property = implemented;
        }
        else if (property.IsAbstract || property.IsVirtual)
        {
            return null;
        }

        return ConstantGetter(property, models);
    }

    /// <summary>The constant a property's getter returns: <c>=> 422</c>, <c>{ get => 422; }</c>, <c>{ get { return 422; } }</c>.</summary>
    private static int? ConstantGetter(IPropertySymbol property, SemanticModels models)
    {
        // A partial property has its getter in its implementing part.
        var source = property.OriginalDefinition.PartialImplementationPart ?? property.OriginalDefinition;
        if (source.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<PropertyDeclarationSyntax>()
                .FirstOrDefault(d => d.ExpressionBody is not null || d.AccessorList?.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null) == true)
                is not { } declaration
            || models.Of(declaration.SyntaxTree) is not { } model)
        {
            return null;
        }

        ExpressionSyntax? returned = declaration.ExpressionBody?.Expression;
        if (returned is null && declaration.AccessorList?.Accessors is [{ RawKind: (int)SyntaxKind.GetAccessorDeclaration } getter])
        {
            returned = getter.ExpressionBody?.Expression
                ?? (getter.Body?.Statements is [ReturnStatementSyntax { Expression: { } expression }] ? expression : null);
        }
        return returned is not null && model.GetConstantValue(returned) is { HasValue: true, Value: int status } ? status : null;
    }
}
