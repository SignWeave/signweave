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
/// the source registers and implements no <c>IProblemDetailsWriter</c> and no
/// <c>IProblemDetailsService</c> (<see cref="WhatChangesTheWriter"/>; using them is fine); no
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

        // A writer or a service registered or implemented by the backend decides itself what is
        // written (#382); one that is only used does not.
        if (WhatChangesTheWriter(compilation) is { } changes)
            return Unread(changes);

        var calls = new List<(InvocationExpressionSyntax Call, bool IsProblemDetails, SemanticModel Model)>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            SemanticModel? model = null;
            foreach (var node in root.DescendantNodes())
            {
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

    /// <summary>
    /// The resolutions of a service, which use one and register none: a parameter, a field or a
    /// constructor dependency of the type is no registration either (#382).
    /// </summary>
    private static readonly HashSet<string> Resolutions = new(StringComparer.Ordinal)
    {
        "System.IServiceProvider",
        "Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.ServiceProviderKeyedServiceExtensions",
        "Microsoft.Extensions.DependencyInjection.IKeyedServiceProvider",
        "Microsoft.Extensions.DependencyInjection.ISupportRequiredService",
        "Microsoft.Extensions.DependencyInjection.ActivatorUtilities",
    };

    /// <summary>
    /// What in the source can change which problem writer writes, as said in a message; null
    /// where nothing can (#382). That is a type of the source that implements
    /// <c>IProblemDetailsWriter</c> or <c>IProblemDetailsService</c> (by symbol, also through a
    /// base), and either interface named as a type where it can be registered: in <c>typeof(…)</c>
    /// or as a type argument of a call or of an object that is created
    /// (<c>AddSingleton&lt;IProblemDetailsWriter, X&gt;()</c>, <c>TryAddEnumerable(…)</c>,
    /// <c>Replace(…)</c>, <c>ServiceDescriptor.Singleton(typeof(IProblemDetailsWriter), …)</c>,
    /// <c>new ServiceDescriptor(typeof(…), …)</c>, also under an alias of the type), wherever such a
    /// call stands. Not a resolution (<c>GetRequiredService&lt;IProblemDetailsService&gt;()</c>,
    /// <c>GetService(typeof(…))</c>), nor the type of a parameter, a field, a property, a local, a
    /// constructor dependency, a cast or a pattern (<c>IEnumerable&lt;IProblemDetailsWriter&gt;</c>
    /// included): using the service does not change which writer it asks.
    /// </summary>
    private static string? WhatChangesTheWriter(Compilation compilation)
    {
        var interfaces = new[] { compilation.GetTypeByMetadataName(WriterInterface), compilation.GetTypeByMetadataName(ServiceInterface) }.OfType<INamedTypeSymbol>().ToList();
        var names = new HashSet<string>(StringComparer.Ordinal) { "IProblemDetailsWriter", "IProblemDetailsService" };
        // An alias of one of them (using Writer = Microsoft.AspNetCore.Http.IProblemDetailsWriter;), in any file.
        foreach (var alias in compilation.SyntaxTrees.SelectMany(t => t.GetRoot().DescendantNodes(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax).OfType<UsingDirectiveSyntax>()))
        {
            if (alias.Alias is { } a && alias.NamespaceOrType is { } target && Rightmost(target) is { } right && names.Contains(right))
                names.Add(a.Name.Identifier.ValueText);
        }

        foreach (var tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                // A descriptor put before the framework's writers, or one taken away, whose type
                // the source does not show (#382): services.Insert(0, Library.Descriptor()).
                if (node is InvocationExpressionSyntax or AssignmentExpressionSyntax { Left: ElementAccessExpressionSyntax })
                {
                    model ??= compilation.GetSemanticModel(tree);
                    if (Reorders(node, model) is { } reorders)
                        return reorders;
                }
                switch (node)
                {
                    case BaseTypeDeclarationSyntax declaration:
                        model ??= compilation.GetSemanticModel(tree);
                        if (model.GetDeclaredSymbol(declaration) is INamedTypeSymbol type
                            && (type.AllInterfaces.FirstOrDefault(i => interfaces.Contains(i, SymbolEqualityComparer.Default)) is { } implemented
                                ? implemented.Name
                                : interfaces.Count == 0 ? declaration.BaseList?.Types.Select(b => Rightmost(b.Type)).FirstOrDefault(n => n is not null && names.Contains(n)) : null) is { } name)
                        {
                            return $"the source declares {type.Name}, which implements {name}";
                        }
                        break;
                    case TypeOfExpressionSyntax typeOf when Names(typeOf.Type):
                        model ??= compilation.GetSemanticModel(tree);
                        if (Registers(typeOf, typeOf.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax call } } ? call : null) is { } what)
                            return what;
                        break;
                    case GenericNameSyntax generic when generic.TypeArgumentList.Arguments.Any(Names):
                        model ??= compilation.GetSemanticModel(tree);
                        // The type of an object that is created (new X<IProblemDetailsWriter>()) can register it.
                        var top = (SyntaxNode)generic;
                        while (top.Parent is QualifiedNameSyntax qualified && qualified.Right == top)
                            top = qualified;
                        if (top.Parent is BaseObjectCreationExpressionSyntax creation)
                        {
                            if (model.GetTypeInfo(creation).Type is not { } created || !IsOfSystem(created))
                                return Registered(creation);
                            break;
                        }
                        // Otherwise only where it is not just the type of something.
                        if (top is ExpressionSyntax expression && SyntaxFacts.IsInTypeOnlyContext(expression))
                            break;
                        if (Registers(generic, InvokedAs(generic)) is { } registers)
                            return registers;
                        break;
                    // A type argument the compiler infers: services.AddSingleton(sp => (IProblemDetailsWriter)…).
                    case InvocationExpressionSyntax invocation when invocation.Expression is not GenericNameSyntax
                        and not MemberAccessExpressionSyntax { Name: GenericNameSyntax } and not MemberBindingExpressionSyntax { Name: GenericNameSyntax }:
                        model ??= compilation.GetSemanticModel(tree);
                        if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { IsGenericMethod: true } inferred
                            && inferred.TypeArguments.Any(Mentions)
                            && IsRegistrationPrimitive(inferred.ReducedFrom ?? inferred))
                        {
                            return Registered(invocation);
                        }
                        break;
                }
            }

            // Where the reference is an argument of a call or names the called method: not where
            // the call resolves a service, nor a method of the base library (Enumerable.OfType<T>).
            string? Registers(SyntaxNode reference, InvocationExpressionSyntax? call)
            {
                var method = call is null ? null : model!.GetSymbolInfo(call).Symbol as IMethodSymbol;
                if (method is not null
                    && method.Locations.All(l => !l.IsInSource)
                    && (Resolutions.Contains((method.ReducedFrom ?? method).ContainingType.OriginalDefinition.ToDisplayString()) || IsOfSystem(method.ContainingType)))
                {
                    return null;
                }
                // A type argument of a method that is no registration primitive, a generic helper
                // of the source that resolves a service, for example: it cannot be told apart.
                if (method is not null && reference is GenericNameSyntax && !IsRegistrationPrimitive(method.ReducedFrom ?? method)
                    && (method.ReducedFrom ?? method).ContainingNamespace?.ToDisplayString() is not ("Microsoft.Extensions.DependencyInjection" or "Microsoft.Extensions.DependencyInjection.Extensions"))
                {
                    return $"{Describe(call!)} has {string.Join(" and ", names.Where(n => reference.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(s => s.Identifier.ValueText == n)))} as a type argument of {method.Name}(), "
                        + "which SignWeave cannot tell from a registration";
                }
                var container = (SyntaxNode?)call ?? reference.Ancestors().TakeWhile(a => a is not StatementSyntax and not MemberDeclarationSyntax)
                    .FirstOrDefault(a => a is InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax) ?? reference;
                return Registered(container);
            }
        }
        return null;

        bool Mentions(ITypeSymbol type)
            => interfaces.Contains(type.OriginalDefinition, SymbolEqualityComparer.Default)
                || (type is INamedTypeSymbol { IsGenericType: true } named && named.TypeArguments.Any(Mentions))
                || (type is IArrayTypeSymbol array && Mentions(array.ElementType));

        string Registered(SyntaxNode container)
            => $"{Describe(container)} names {string.Join(" and ", names.Where(n => container.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(s => s.Identifier.ValueText == n)))} where it can register a service";

        bool Names(TypeSyntax type) => type.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(s => names.Contains(s.Identifier.ValueText));
    }

    /// <summary>
    /// What a call or an assignment does that can put a descriptor before the framework's problem
    /// writers, or take one away, as said in a message; null where it is none or the type of its
    /// descriptor is seen to be another service (#382). That is <c>Insert</c>, the indexer,
    /// <c>Remove</c>, <c>RemoveAt</c> and <c>Clear</c> of the service collection, and
    /// <c>Replace</c> and <c>RemoveAll</c> of <c>ServiceCollectionDescriptorExtensions</c>, not
    /// generic (a type argument is read by its name). <c>Add</c> appends: a writer added after
    /// <c>AddProblemDetails()</c> is never asked (measured).
    /// </summary>
    private static string? Reorders(SyntaxNode node, SemanticModel model)
    {
        IMethodSymbol? method;
        IOperation? descriptor;
        switch (node)
        {
            case InvocationExpressionSyntax invocation when Name(invocation) is "Insert" or "Replace" or "Remove" or "RemoveAt" or "RemoveAll" or "Clear":
                if (model.GetOperation(invocation) is not IInvocationOperation operation)
                    return null;
                method = operation.TargetMethod.ReducedFrom ?? operation.TargetMethod;
                var ofExtensions = method.ContainingType?.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions";
                if (method.IsGenericMethod
                    || !(ofExtensions ? method.Name is "Replace" or "RemoveAll" : method.Name is "Insert" or "Remove" or "RemoveAt" or "Clear" && IsDescriptorCollection(method.ContainingType)))
                {
                    return null;
                }
                descriptor = operation.Arguments.Where(a => a.Parameter?.Ordinal != 0 || !method.IsExtensionMethod)
                    .Select(a => a.Value).FirstOrDefault(v => v.Type?.ToDisplayString() is "Microsoft.Extensions.DependencyInjection.ServiceDescriptor" or "System.Type");
                break;
            case AssignmentExpressionSyntax assignment:
                if (model.GetOperation(assignment) is not ISimpleAssignmentOperation { Target: IPropertyReferenceOperation { Property.IsIndexer: true } indexer } set
                    || !IsDescriptorCollection(indexer.Property.ContainingType))
                {
                    return null;
                }
                descriptor = set.Value;
                break;
            default:
                return null;
        }
        // Where the type is seen, it is another service, or either interface named, which the rule of names reads.
        if (ServiceTypeOf(descriptor) is INamedTypeSymbol)
            return null;
        return $"{Describe(node)} changes the service collection with a descriptor whose service type the source does not show, which can put a problem writer before the framework's or take one away";

        static bool IsDescriptorCollection(INamedTypeSymbol? type)
            => type is not null
                && (type.ToDisplayString() is "Microsoft.Extensions.DependencyInjection.IServiceCollection" or "Microsoft.Extensions.DependencyInjection.ServiceCollection"
                    || type.AllInterfaces.Any(i => i.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.IServiceCollection")
                    || type.TypeArguments is [{ } item] && item.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor");

        // The service type of a descriptor created where it stands, or of typeof(…); null where it is not seen.
        static ITypeSymbol? ServiceTypeOf(IOperation? value)
        {
            while (value is IConversionOperation conversion)
                value = conversion.Operand;
            return value switch
            {
                ITypeOfOperation typeOf => typeOf.TypeOperand,
                IObjectCreationOperation { Constructor.ContainingType: var created, Arguments: [{ Value: ITypeOfOperation serviceType }, ..] }
                    when created.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor" => serviceType.TypeOperand,
                IInvocationOperation { TargetMethod: var factory } invocation when factory.ContainingType?.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
                    => factory.IsGenericMethod ? factory.TypeArguments[0]
                        : invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value is ITypeOfOperation first ? first.TypeOperand : null,
                _ => null,
            };
        }
    }

    /// <summary>Whether a type is one of the base library's (<c>System…</c>), which registers no service.</summary>
    private static bool IsOfSystem(ITypeSymbol type)
        => type.Locations.All(l => !l.IsInSource)
            && type.ContainingNamespace?.ToDisplayString() is { } ns
            && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal));

    /// <summary>
    /// Whether a method can register a service of its type arguments: one that takes the service
    /// collection first (<c>AddSingleton</c>, <c>TryAdd…</c>, a helper of the backend or of a
    /// package), or a factory of a descriptor (<c>ServiceDescriptor.Singleton</c>).
    /// </summary>
    private static bool IsRegistrationPrimitive(IMethodSymbol method)
        => method.Parameters.FirstOrDefault()?.Type.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.IServiceCollection"
            || method.ContainingType?.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor";

    /// <summary>The call whose method <paramref name="name"/> names: <c>x.Name&lt;T&gt;(…)</c>, <c>Name&lt;T&gt;(…)</c>, <c>x?.Name&lt;T&gt;(…)</c>.</summary>
    private static InvocationExpressionSyntax? InvokedAs(SimpleNameSyntax name) => name.Parent switch
    {
        InvocationExpressionSyntax invocation when invocation.Expression == name => invocation,
        MemberAccessExpressionSyntax member when member.Name == name && member.Parent is InvocationExpressionSyntax invocation && invocation.Expression == member => invocation,
        MemberBindingExpressionSyntax binding when binding.Name == name && binding.Parent is InvocationExpressionSyntax invocation && invocation.Expression == binding => invocation,
        _ => null,
    };

    /// <summary>The last identifier of a name (<c>Microsoft.AspNetCore.Http.IProblemDetailsWriter</c>: <c>IProblemDetailsWriter</c>).</summary>
    private static string? Rightmost(SyntaxNode type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        _ => null,
    };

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
