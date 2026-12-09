using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Which problem writer writes a problem that a controller action hands to the problem writer
/// (#352, #368, ADR 0035): the backend calls <c>AddProblemDetails()</c>, and the order of that call
/// and the registration of MVC puts MVC's writer first or the service's own.
/// </summary>
internal enum ProblemWriterOrder
{
    /// <summary>The backend does not call <c>AddProblemDetails()</c>.</summary>
    None,

    /// <summary>
    /// <c>AddProblemDetails()</c> comes after MVC (<c>AddControllers()</c> or one of its siblings),
    /// as read: MVC's writer writes the problem, without the members of a subclass.
    /// </summary>
    MvcFirst,

    /// <summary>The order of the calls could not be read: MVC's writer may come first.</summary>
    Unread,

    /// <summary>
    /// <c>AddProblemDetails()</c> comes before MVC, as read: the service's own writer writes the
    /// problem as its own type, with its members (but without the discriminator of a polymorphic one).
    /// </summary>
    ServiceFirst,
}

/// <summary>What the order of the calls was read as, and for <see cref="ProblemWriterOrder.Unread"/> why.</summary>
internal sealed record ProblemWriterReading(ProblemWriterOrder Order, string? Why = null)
{
    public static ProblemWriterReading None { get; } = new(ProblemWriterOrder.None);
}

/// <summary>
/// Reads the order in which the backend registers <c>AddProblemDetails()</c> and MVC (#368, ADR
/// 0035, addendum of 2026-12-09). Each call registers its problem writer once
/// (<c>TryAddEnumerable</c>), and the first registered writes (measured with ASP.NET Core 10,
/// <c>ProblemDetailsOrderTests</c>). A wrong "service first" would make the client require members
/// the server drops, so it is read only where everything that comes before is seen and understood;
/// a wrong "MVC first" keeps what the client did before #368.
/// <list type="bullet">
/// <item>Every call of <c>AddProblemDetails()</c> and of the calls that register MVC
/// (<c>AddControllers</c>, <c>AddControllersWithViews</c>, <c>AddMvc</c>, <c>AddMvcCore</c>,
/// <c>AddRazorPages</c>, the framework's own) in the source is a statement of one method body, or of
/// the top-level statements, itself or in a chain of calls; all are made on one service collection;
/// the source names no <c>IProblemDetailsWriter</c> and no <c>IProblemDetailsService</c>; no
/// <c>#if</c>, <c>#elif</c>, <c>#else</c> or <c>#endif</c> is among the calls. Then a call that
/// registers MVC before the first <c>AddProblemDetails()</c> is "MVC first".</item>
/// <item>"Service first" needs in addition that the collection is <c>Services</c> of a builder that
/// a local of the same body gets from <c>WebApplication.CreateBuilder</c>,
/// <c>CreateSlimBuilder</c> or <c>CreateEmptyBuilder</c> and that is never assigned again, and that
/// every statement between that and the first <c>AddProblemDetails()</c> is understood: see
/// <see cref="Understood"/>.</item>
/// </list>
/// Otherwise <see cref="ProblemWriterOrder.Unread"/>, with the reason.
/// </summary>
internal static class ProblemWriterOrderDetector
{
    private const string ProblemDetailsExtensions = "Microsoft.Extensions.DependencyInjection.ProblemDetailsServiceCollectionExtensions";
    private const string MvcExtensions = "Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions";
    private const string MvcCoreExtensions = "Microsoft.Extensions.DependencyInjection.MvcCoreServiceCollectionExtensions";
    private const string WriterInterface = "Microsoft.AspNetCore.Http.IProblemDetailsWriter";
    private const string ServiceInterface = "Microsoft.AspNetCore.Http.IProblemDetailsService";

    private static readonly HashSet<string> MvcCalls = new(StringComparer.Ordinal)
    {
        "AddControllers", "AddControllersWithViews", "AddMvc", "AddMvcCore", "AddRazorPages",
    };

    /// <summary>The builders whose collection registers no problem writer (measured, <c>ProblemDetailsOrderTests</c>).</summary>
    private static readonly HashSet<string> Births = new(StringComparer.Ordinal) { "CreateBuilder", "CreateSlimBuilder", "CreateEmptyBuilder" };

    /// <summary>
    /// The folders of the shared framework, as a runtime (<c>shared/Microsoft.AspNetCore.App/…</c>)
    /// or as a targeting pack (<c>packs/Microsoft.AspNetCore.App.Ref/…</c>, or the package of that
    /// name in a NuGet cache).
    /// </summary>
    private static readonly HashSet<string> SharedFrameworkFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.NETCore.App", "Microsoft.AspNetCore.App", "Microsoft.NETCore.App.Ref", "Microsoft.AspNetCore.App.Ref",
    };

    public static ProblemWriterReading Read(Compilation compilation, bool addsProblemDetails)
    {
        if (!addsProblemDetails)
            return ProblemWriterReading.None;

        var calls = new List<(InvocationExpressionSyntax Call, bool IsProblemDetails, SemanticModel Model)>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            SemanticModel? model = null;
            foreach (var node in root.DescendantNodes())
            {
                // A writer or a service of the backend's own decides itself what is written.
                if (node is SimpleNameSyntax { Identifier.ValueText: "IProblemDetailsWriter" or "IProblemDetailsService" } named)
                    return Unread($"the source names {named.Identifier.ValueText}");
                if (node is not InvocationExpressionSyntax invocation || Name(invocation) is not { } name)
                    continue;
                var isProblemDetails = name == "AddProblemDetails";
                if (!isProblemDetails && !MvcCalls.Contains(name))
                    continue;
                model ??= compilation.GetSemanticModel(tree);
                calls.Add((invocation, isProblemDetails, model));
            }
        }

        if (!calls.Any(c => c.IsProblemDetails))
            return Unread("AddProblemDetails() is no call the order could be read of");
        if (!calls.Any(c => !c.IsProblemDetails))
            return Unread("the source calls none of AddControllers(), AddControllersWithViews(), AddMvc(), AddMvcCore() and AddRazorPages()");

        // One body, one service collection, the framework's own methods.
        SyntaxNode? body = null;
        (ISymbol Symbol, ISymbol? Instance)? collection = null;
        foreach (var (call, _, model) in calls)
        {
            var text = Describe(call);
            if (model.GetOperation(call) is not IInvocationOperation operation
                || operation.TargetMethod.ContainingType?.ToDisplayString() is not (ProblemDetailsExtensions or MvcExtensions or MvcCoreExtensions)
                || operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is not { } first)
            {
                return Unread($"{text} is not the framework's method");
            }
            if (BodyOf(call) is not { } callBody)
                return Unread($"{text} is not a statement of a method body (it is in a branch, a loop, a lambda, a local function or a helper's expression)");
            if (body is not null && body != callBody)
                return Unread("AddProblemDetails() and AddControllers() are not all called in one method");
            if (Key(first.Value) is not { } key)
                return Unread($"{text} is not made on a parameter, a local, or Services of one");
            if (collection is { } known && (!SymbolEqualityComparer.Default.Equals(known.Symbol, key.Symbol) || !SymbolEqualityComparer.Default.Equals(known.Instance, key.Instance)))
                return Unread("the calls are made on more than one service collection");
            body = callBody;
            collection = key;
        }

        // A chain is evaluated from its receiver on, so a call that ends earlier came first.
        var problemDetails = calls.Where(c => c.IsProblemDetails).MinBy(c => c.Call.Span.End);
        var mvc = calls.Where(c => !c.IsProblemDetails).MinBy(c => c.Call.Span.End);
        var last = calls.Max(c => c.Call.Span.End);
        var start = calls.Min(c => c.Call.SpanStart);
        if (HasConditionalDirective(body!, TextSpan(start, last)))
            return Unread("a preprocessor directive (#if, #elif, #else, #endif) is among the calls");
        if (mvc.Call.Span.End < problemDetails.Call.Span.End)
            return new ProblemWriterReading(ProblemWriterOrder.MvcFirst);

        var model0 = problemDetails.Model;
        if (Birth(collection!.Value, body!, model0) is not { } birth)
        {
            return Unread(collection.Value.Instance is null && collection.Value.Symbol is IParameterSymbol
                ? "the service collection comes from outside this method (a parameter)"
                : "the service collection is not Services of a builder this method creates with WebApplication.CreateBuilder(), CreateSlimBuilder() or CreateEmptyBuilder() and never assigns again");
        }
        if (HasConditionalDirective(body!, TextSpan(birth.SpanStart, last)))
            return Unread("a preprocessor directive (#if, #elif, #else, #endif) is among the calls");

        var why = WhatIsNotUnderstood(birth, problemDetails.Call, body!, model0, compilation);
        return why is null ? new ProblemWriterReading(ProblemWriterOrder.ServiceFirst) : Unread(why);
    }

    private static ProblemWriterReading Unread(string why) => new(ProblemWriterOrder.Unread, why);

    private static Microsoft.CodeAnalysis.Text.TextSpan TextSpan(int start, int end) => Microsoft.CodeAnalysis.Text.TextSpan.FromBounds(start, end);

    /// <summary>The call as the source has it, shortened.</summary>
    private static string Describe(SyntaxNode node)
    {
        var text = string.Join(" ", node.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(l => l.Trim()));
        return text.Length <= 80 ? text : text[..77] + "...";
    }

    /// <summary>The name of the called method: <c>x.Name(…)</c>, <c>Name(…)</c>, <c>x?.Name(…)</c>, also generic.</summary>
    private static string? Name(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => null,
    };

    /// <summary>
    /// The body whose statement the call is, itself or in its chain of calls: the block of a
    /// method or a constructor, its expression body, or the compilation unit of the top-level
    /// statements; null where it is anywhere else.
    /// </summary>
    private static SyntaxNode? BodyOf(InvocationExpressionSyntax call)
    {
        var statement = StatementOf(call);
        if (statement is null)
            return ChainTop(call).Parent is ArrowExpressionClauseSyntax { Parent: BaseMethodDeclarationSyntax } arrow ? arrow : null;
        return statement.Parent switch
        {
            BlockSyntax { Parent: BaseMethodDeclarationSyntax } block => block,
            GlobalStatementSyntax { Parent: CompilationUnitSyntax unit } => unit,
            _ => null,
        };
    }

    /// <summary>The top of the chain the call is the receiver of: a call (<c>.AddJsonOptions(…)</c>) or a property (<c>.Services</c>) of it.</summary>
    private static SyntaxNode ChainTop(SyntaxNode call)
    {
        var node = call;
        while (node.Parent is MemberAccessExpressionSyntax member && member.Expression == node)
            node = member.Parent is InvocationExpressionSyntax outer && outer.Expression == member ? outer : member;
        return node;
    }

    /// <summary>The expression statement or local declaration the call's chain is, or null.</summary>
    private static StatementSyntax? StatementOf(SyntaxNode call) => ChainTop(call).Parent switch
    {
        ExpressionStatementSyntax expression => expression,
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax local } } } => local,
        _ => null,
    };

    /// <summary>
    /// The service collection a call is made on, as a symbol and the symbol it is a member of: a
    /// parameter or a local, or <c>Services</c> of one; through calls that return the collection or
    /// MVC's builder, and <c>Services</c> of that builder. Null for anything else.
    /// </summary>
    private static (ISymbol Symbol, ISymbol? Instance)? Key(IOperation operation)
    {
        while (true)
        {
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;
            switch (operation)
            {
                case IInvocationOperation { TargetMethod.IsExtensionMethod: true } invocation
                    when IsCollectionOrMvcBuilder(invocation.Type) && invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is { } receiver:
                    operation = receiver.Value;
                    continue;
                case IPropertyReferenceOperation { Property.Name: "Services", Instance: { } builder } when IsMvcBuilder(builder.Type):
                    operation = builder;
                    continue;
                case ILocalReferenceOperation local:
                    return (local.Local, null);
                case IParameterReferenceOperation parameter:
                    return (parameter.Parameter, null);
                case IPropertyReferenceOperation { Instance: ILocalReferenceOperation local } property:
                    return (property.Property, local.Local);
                case IPropertyReferenceOperation { Instance: IParameterReferenceOperation parameter } property:
                    return (property.Property, parameter.Parameter);
                default:
                    return null;
            }
        }
    }

    private static bool IsCollectionOrMvcBuilder(ITypeSymbol? type)
        => type?.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.IServiceCollection" || IsMvcBuilder(type);

    private static bool IsMvcBuilder(ITypeSymbol? type)
        => type?.ToDisplayString() is "Microsoft.Extensions.DependencyInjection.IMvcBuilder" or "Microsoft.Extensions.DependencyInjection.IMvcCoreBuilder";

    private static bool HasConditionalDirective(SyntaxNode body, Microsoft.CodeAnalysis.Text.TextSpan span)
        => body.DescendantTrivia(span, descendIntoTrivia: true).Any(t => t.Kind() is SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia or SyntaxKind.ElseDirectiveTrivia or SyntaxKind.EndIfDirectiveTrivia);

    /// <summary>
    /// The statement of <paramref name="body"/> in which the builder is created whose
    /// <c>Services</c> the collection is: <c>var builder = WebApplication.CreateBuilder(…);</c>, a
    /// statement of the body itself, the local never assigned again. Null for anything else.
    /// </summary>
    private static StatementSyntax? Birth((ISymbol Symbol, ISymbol? Instance) collection, SyntaxNode body, SemanticModel model)
    {
        if (collection is not { Symbol: IPropertySymbol { Name: "Services" } services, Instance: ILocalSymbol local }
            || services.ContainingType?.ToDisplayString() != "Microsoft.AspNetCore.Builder.WebApplicationBuilder")
        {
            return null;
        }
        var statements = Statements(body);
        var birth = statements.OfType<LocalDeclarationStatementSyntax>()
            .FirstOrDefault(s => s.Declaration.Variables.Any(v => SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(v), local)));
        if (birth?.Declaration.Variables.Single(v => SymbolEqualityComparer.Default.Equals(model.GetDeclaredSymbol(v), local)).Initializer?.Value is not { } value
            || model.GetOperation(value) is not IInvocationOperation create
            || !create.TargetMethod.IsStatic
            || create.TargetMethod.ContainingType?.ToDisplayString() != "Microsoft.AspNetCore.Builder.WebApplication"
            || !Births.Contains(create.TargetMethod.Name))
        {
            return null;
        }
        // Assigned again, or handed out by reference.
        foreach (var node in body.DescendantNodes())
        {
            var target = node switch
            {
                AssignmentExpressionSyntax assignment => assignment.Left,
                ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => argument.Expression,
                _ => null,
            };
            if (target is not null && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(target).Symbol, local))
                return null;
        }
        return birth;
    }

    private static List<StatementSyntax> Statements(SyntaxNode body) => body switch
    {
        BlockSyntax block => [.. block.Statements],
        CompilationUnitSyntax unit => [.. unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement)],
        _ => [],
    };

    /// <summary>
    /// What, from the creation of the builder to <paramref name="problemDetails"/>, is not
    /// understood (<see cref="Understood"/>), as said in a message; null where everything is.
    /// </summary>
    private static string? WhatIsNotUnderstood(StatementSyntax birth, InvocationExpressionSyntax problemDetails, SyntaxNode body, SemanticModel model, Compilation compilation)
    {
        var shared = new Dictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        var statements = Statements(body);
        var from = statements.IndexOf(birth);
        var to = statements.IndexOf(StatementOf(problemDetails)!);

        // The creation of the builder, with its arguments, and the rest of its statement.
        if (model.GetOperation(birth) is not { } created)
            return $"{Describe(birth)} is not understood";
        if (Understood(created, compilation, shared, inLambda: false) is { } whyBirth)
            return whyBirth;
        for (var i = from + 1; i < to; i++)
        {
            if (model.GetOperation(statements[i]) is not { } operation)
                return $"{Describe(statements[i])} before AddProblemDetails() is not understood";
            if (Understood(operation, compilation, shared, inLambda: false) is { } why)
                return why;
        }
        // In the statement of AddProblemDetails(), its receiver (builder.Services.AddCors().AddProblemDetails()).
        if (model.GetOperation(problemDetails) is IInvocationOperation call && call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is { } receiver)
            return Understood(receiver.Value, compilation, shared, inLambda: false);
        return "AddProblemDetails() is not understood";
    }

    /// <summary>
    /// Whether everything an operation does is understood, as said in a message where it is not:
    /// every method it calls, constructor it calls and member it reads belongs to the shared
    /// framework (<see cref="IsSharedFramework"/>), and is none that can register a problem writer:
    /// the calls that register MVC or the problem details service, and the primitives of
    /// dependency injection that register any service (<c>Add</c> and <c>Insert</c> of the
    /// collection, <c>ServiceCollectionDescriptorExtensions</c>, the overloads of
    /// <c>AddSingleton</c>, <c>AddScoped</c> and <c>AddTransient</c> that take a <c>Type</c>, and
    /// their generic forms for <c>IProblemDetailsWriter</c> and <c>IProblemDetailsService</c>). A
    /// delegate, a local function, <c>dynamic</c> and code that does not compile are not understood.
    /// In a lambda (options of a framework call, a factory), creating an object and reading a
    /// member of any assembly is understood, since it registers nothing; a call must still be
    /// understood.
    /// </summary>
    private static string? Understood(IOperation root, Compilation compilation, Dictionary<IAssemblySymbol, bool> shared, bool inLambda)
    {
        foreach (var operation in root.DescendantsAndSelf())
        {
            var lambda = inLambda || InLambda(operation, root);
            string? why = operation switch
            {
                IInvalidOperation or IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicObjectCreationOperation or IDynamicIndexerAccessOperation
                    => $"{Describe(operation.Syntax)} before AddProblemDetails() is not understood",
                IInvocationOperation invocation => Call(invocation.TargetMethod, invocation),
                IObjectCreationOperation { Constructor: { } constructor } when !lambda => Member(constructor),
                IMethodReferenceOperation reference => Call(reference.Method, null),
                IPropertyReferenceOperation property when !lambda => Member(property.Property),
                IFieldReferenceOperation field when !lambda && !field.Field.IsConst => Member(field.Field),
                IEventReferenceOperation @event when !lambda => Member(@event.Event),
                IConversionOperation { OperatorMethod: { } conversion } => Call(conversion, null),
                IBinaryOperation { OperatorMethod: { } binary } => Call(binary, null),
                IUnaryOperation { OperatorMethod: { } unary } => Call(unary, null),
                _ => null,
            };
            if (why is not null)
                return why;

            string? Member(ISymbol symbol)
                => IsSharedFramework(symbol.ContainingAssembly, compilation, shared)
                    ? null
                    : $"{Describe(operation.Syntax)} before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework";

            string? Call(IMethodSymbol method, IInvocationOperation? invocation)
            {
                if (method.MethodKind is MethodKind.DelegateInvoke or MethodKind.LocalFunction or MethodKind.AnonymousFunction)
                    return $"{Describe(operation.Syntax)} before AddProblemDetails() calls a delegate or a local function";
                if (!IsSharedFramework(method.ContainingAssembly, compilation, shared))
                    return $"{Describe(operation.Syntax)} before AddProblemDetails() is code of the backend's own or of a package, not of the shared framework";
                return RegistersAnyService(method) ? $"{Describe(operation.Syntax)} before AddProblemDetails() can register any service" : null;
            }
        }
        return null;
    }

    /// <summary>Whether <paramref name="operation"/> is in a lambda inside <paramref name="root"/>.</summary>
    private static bool InLambda(IOperation operation, IOperation root)
    {
        for (var current = operation.Parent; current is not null && current != root.Parent; current = current.Parent)
        {
            if (current is IAnonymousFunctionOperation)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Whether a method of the shared framework can register a problem writer: one of the calls that
    /// register MVC or the problem details service (#368, the scan of <c>ProblemDetailsOrderTests</c>),
    /// or a primitive of dependency injection whose service type the call does not fix to another.
    /// </summary>
    private static bool RegistersAnyService(IMethodSymbol method)
    {
        var type = method.ContainingType?.OriginalDefinition.ToDisplayString();
        if (type is ProblemDetailsExtensions or MvcExtensions or MvcCoreExtensions)
            return true;
        if (type == "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions")
            return true;
        // ICollection<ServiceDescriptor>.Add, IList<ServiceDescriptor>.Insert, of the collection or its implementation.
        if (method.Name is "Add" or "Insert" or "set_Item"
            && (method.ContainingType is { TypeArguments: [{ } item] } && item.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
                || type is "Microsoft.Extensions.DependencyInjection.IServiceCollection" or "Microsoft.Extensions.DependencyInjection.ServiceCollection"))
        {
            return true;
        }
        if (type is "Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions"
            or "Microsoft.Extensions.DependencyInjection.ServiceCollectionHostedServiceExtensions")
        {
            // A Type as an argument says nothing; a generic service type is seen.
            if (method.Parameters.Any(p => p.Type.ToDisplayString() == "System.Type"))
                return true;
            return method.TypeArguments is [var service, ..]
                && (service is ITypeParameterSymbol || service.ToDisplayString() is WriterInterface or ServiceInterface);
        }
        return false;
    }

    /// <summary>
    /// Whether <paramref name="assembly"/> is one of the shared framework, <c>Microsoft.NETCore.App</c>
    /// or <c>Microsoft.AspNetCore.App</c>: the file it is read from is in a folder of that name, as a
    /// runtime or as a targeting pack (<see cref="SharedFrameworkFolders"/>). An assembly without a
    /// file (the source, a project compiled in memory) is none.
    /// </summary>
    private static bool IsSharedFramework(IAssemblySymbol? assembly, Compilation compilation, Dictionary<IAssemblySymbol, bool> known)
    {
        if (assembly is null)
            return false;
        if (known.TryGetValue(assembly, out var shared))
            return shared;
        shared = compilation.GetMetadataReference(assembly) is PortableExecutableReference { FilePath: { } path }
            && path.Split('/', '\\').Any(SharedFrameworkFolders.Contains);
        known[assembly] = shared;
        return shared;
    }
}
