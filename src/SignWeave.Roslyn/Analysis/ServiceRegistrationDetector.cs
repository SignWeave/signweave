using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>Whether <c>[ApiController]</c> injects a registered service into a parameter that names no source.</summary>
internal enum ImplicitServiceInjection
{
    /// <summary>The framework's default since .NET 7.</summary>
    Enabled,

    /// <summary><c>ApiBehaviorOptions.DisableImplicitFromServicesParameters = true</c>.</summary>
    Disabled,

    /// <summary>The switch is set to something that is no constant.</summary>
    Unknown,
}

/// <summary>
/// The service types the backend registers in its container, as far as the source says (#229).
/// </summary>
internal sealed class ServiceRegistrations
{
    private static readonly SymbolDisplayFormat Format = SymbolDisplayFormat.FullyQualifiedFormat
        .WithMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.None);

    private readonly HashSet<string> _services = new(StringComparer.Ordinal);
    private readonly HashSet<string> _openGenerics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _otherwise = new(StringComparer.Ordinal);
    private readonly List<string> _unread = [];

    /// <summary>A backend without registrations: nothing is a service by registration.</summary>
    public static ServiceRegistrations None { get; } = new();

    /// <summary>Whether <c>[ApiController]</c> injects a registered service (<c>ApiBehaviorOptions</c>).</summary>
    public ImplicitServiceInjection Implicit { get; set; } = ImplicitServiceInjection.Enabled;

    /// <summary>
    /// Whether SignalR injects a registered service into the methods of every hub
    /// (<c>AddSignalR(o =&gt; …)</c>, <c>Configure&lt;HubOptions&gt;</c>, #252).
    /// </summary>
    public ImplicitServiceInjection HubImplicit { get; set; } = ImplicitServiceInjection.Enabled;

    private readonly Dictionary<string, ImplicitServiceInjection> _hubImplicit = new(StringComparer.Ordinal);

    /// <summary>The switch of one hub (<c>AddHubOptions&lt;THub&gt;</c>, <c>HubOptions&lt;THub&gt;</c>), which wins over that of every hub.</summary>
    public void SetHubImplicit(ITypeSymbol hub, ImplicitServiceInjection value) => _hubImplicit[Name(hub)] = value;

    /// <summary>Whether SignalR injects a registered service into the methods of <paramref name="hub"/>.</summary>
    public ImplicitServiceInjection HubImplicitFor(ITypeSymbol hub)
        => _hubImplicit.TryGetValue(Name(hub), out var value) ? value : HubImplicit;

    /// <summary>
    /// Whether the container resolves <paramref name="type"/> itself: it is registered as a
    /// service type, or it is a constructed type of a generic that is registered unbound
    /// (<c>AddScoped(typeof(Repository&lt;&gt;))</c>).
    /// </summary>
    public bool IsRegistered(ITypeSymbol type)
        => _services.Contains(Name(type))
           || (type is INamedTypeSymbol { IsGenericType: true } generic && _openGenerics.Contains(Name(generic.OriginalDefinition)));

    /// <summary>
    /// How <paramref name="type"/> is registered when it is not a service type itself: as the
    /// implementation of another type, as a hosted service, or under a key. Null otherwise.
    /// </summary>
    public string? RegisteredOtherwise(ITypeSymbol type)
        => _otherwise.TryGetValue(Name(type), out var how) ? how : null;

    public void Add(ITypeSymbol service)
    {
        if (service is INamedTypeSymbol { IsUnboundGenericType: true } unbound)
            _openGenerics.Add(Name(unbound.OriginalDefinition));
        else if (service.TypeKind != TypeKind.Error)
            _services.Add(Name(service));
    }

    /// <summary>The registration calls that were found and could not be read, each form once, in the order they were found.</summary>
    public IReadOnlyList<string> Unread => _unread;

    public void NoteUnread(string call)
    {
        if (!_unread.Contains(call))
            _unread.Add(call);
    }

    public void AddOtherwise(ITypeSymbol type, string how)
    {
        if (type.TypeKind != TypeKind.Error)
            _otherwise.TryAdd(Name(type), how);
    }

    private static string Name(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(Format);
}

/// <summary>
/// Reads the container registrations of a backend from its source (#229), the way the other
/// settings of <c>Program.cs</c> are read: syntax first, the semantic model for what a call binds
/// to. Since .NET 7 <c>[ApiController]</c> injects a registered service into a parameter that
/// names no source, and only the container knows which types those are.
/// </summary>
/// <remarks>
/// <para>Read, in the code that runs when the backend starts (<see cref="ReachableCode"/>): the
/// program, a startup class, and the methods those call, also in the projects the backend
/// references. A registration in an extension method of the backend's own is found through the
/// call of that method; one in a method nobody calls is not in the container and does not count.</para>
/// <list type="bullet">
///   <item><c>AddScoped</c>, <c>AddTransient</c>, <c>AddSingleton</c> and their <c>TryAdd…</c>
///   forms: <c>&lt;T&gt;()</c>, <c>&lt;TService, TImplementation&gt;()</c>, with a factory or an
///   instance, and the <c>typeof</c> overloads. The service type is the first one.</item>
///   <item><c>new ServiceDescriptor(typeof(T), …)</c> and <c>ServiceDescriptor.Scoped</c>,
///   <c>Transient</c>, <c>Singleton</c> and <c>Describe</c>.</item>
///   <item><c>AddDbContext&lt;T&gt;()</c>, <c>AddDbContextPool&lt;T&gt;()</c>,
///   <c>AddDbContextFactory&lt;T&gt;()</c> and <c>AddPooledDbContextFactory&lt;T&gt;()</c>, which
///   register the context type.</item>
///   <item><c>AddHttpClient&lt;T&gt;()</c>, which registers the typed client, and any
///   <c>AddHttpClient</c>, which registers <c>HttpClient</c>.</item>
/// </list>
/// <para>Registered, but not as a type the container resolves by itself, which is what the
/// framework asks: the implementation of <c>&lt;TService, TImplementation&gt;</c>, the type of
/// <c>AddHostedService&lt;T&gt;()</c>, and a keyed registration (<c>AddKeyedScoped&lt;T&gt;</c>).</para>
/// <para>Seen and not read, which <see cref="ServiceRegistrations.Unread"/> lists: a registration
/// whose type is in a variable, and assembly scanning (<c>Scan</c>). Not seen at all: a
/// registration made by a package's own extension method, and one made by a container of
/// another library. A condition around a registration is not evaluated: it counts.</para>
/// </remarks>
internal static class ServiceRegistrationDetector
{
    private const string ServiceCollection = "Microsoft.Extensions.DependencyInjection.IServiceCollection";
    private const string ServiceDescriptor = "Microsoft.Extensions.DependencyInjection.ServiceDescriptor";
    private const string HttpClient = "System.Net.Http.HttpClient";

    private static readonly HashSet<string> Lifetimes = new(StringComparer.Ordinal)
    {
        "AddScoped", "AddTransient", "AddSingleton", "TryAddScoped", "TryAddTransient", "TryAddSingleton",
    };

    private static readonly HashSet<string> KeyedLifetimes = new(StringComparer.Ordinal)
    {
        "AddKeyedScoped", "AddKeyedTransient", "AddKeyedSingleton", "TryAddKeyedScoped", "TryAddKeyedTransient", "TryAddKeyedSingleton",
    };

    private static readonly HashSet<string> DbContexts = new(StringComparer.Ordinal)
    {
        "AddDbContext", "AddDbContextPool", "AddDbContextFactory", "AddPooledDbContextFactory",
    };

    private static readonly HashSet<string> Descriptors = new(StringComparer.Ordinal) { "Scoped", "Transient", "Singleton", "Describe" };

    public static ServiceRegistrations Detect(Compilation compilation)
    {
        var found = new ServiceRegistrations();
        foreach (var (body, model) in ReachableCode(compilation))
        {
            foreach (var node in body.DescendantNodesAndSelf())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax invocation:
                        ReadCall(invocation, model, found);
                        break;
                    case BaseObjectCreationExpressionSyntax creation when IsServiceDescriptor(model.GetTypeInfo(creation).Type):
                        if (TypeOfArguments(creation.ArgumentList, model) is { Count: > 0 } described)
                            ReadTypes(described, found);
                        else if (FirstIsAType(creation.ArgumentList, model))
                            found.NoteUnread("new ServiceDescriptor(…)");
                        break;
                }
            }
        }

        // The switch is an options setting like the others: read wherever it is assigned.
        foreach (var project in WithReferencedProjects(compilation))
        {
            foreach (var tree in project.SyntaxTrees)
            {
                SemanticModel? model = null;
                foreach (var assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
                {
                    if (AssignedMember(assignment.Left) != "DisableImplicitFromServicesParameters")
                        continue;

                    // The last assignment counts; one that is no constant is not known.
                    model ??= project.GetSemanticModel(tree);
                    var value = model.GetConstantValue(assignment.Right) is { HasValue: true, Value: bool disabled }
                        ? disabled ? ImplicitServiceInjection.Disabled : ImplicitServiceInjection.Enabled
                        : ImplicitServiceInjection.Unknown;
                    // MVC's switch and SignalR's have one name (#252): the options class decides.
                    // HubOptions<THub> (AddHubOptions<THub>) inherits it and sets it for THub only.
                    if (model.GetSymbolInfo(assignment.Left).Symbol?.ContainingType?.ToDisplayString() is not "Microsoft.AspNetCore.SignalR.HubOptions")
                        found.Implicit = value;
                    else if (OptionsOfOneHub(assignment, model) is { } hub)
                        found.SetHubImplicit(hub, value);
                    else
                        found.HubImplicit = value;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// The code that runs when the backend starts, as far as the source shows it: the program
    /// (top-level statements or <c>Main</c>), the methods of a class named <c>…Startup</c>, and
    /// every method, local function and constructor of the source those call or name, across
    /// the projects the backend references. A registration in a method nobody calls is not in
    /// the container, and must not make a type a service.
    /// </summary>
    /// <remarks>
    /// A project without a program and without a startup class is a library whose registration
    /// methods another project calls: there every method counts. A call through an interface or
    /// a delegate that comes from elsewhere is not followed.
    /// </remarks>
    internal static IEnumerable<(SyntaxNode Body, SemanticModel Model)> ReachableCode(Compilation compilation)
    {
        var pending = new Queue<SyntaxNode>(EntryPoints(compilation));
        var seen = new HashSet<SyntaxNode>();
        while (pending.Count > 0)
        {
            var declaration = pending.Dequeue();
            if (!seen.Add(declaration) || ConfigurationLambda.ModelFor(declaration, compilation) is not { } model)
                continue;

            // Of a file with top-level statements only the statements run, not the types below them.
            var bodies = declaration is CompilationUnitSyntax unit
                ? unit.Members.OfType<GlobalStatementSyntax>().Cast<SyntaxNode>().ToList()
                : [declaration];
            foreach (var body in bodies)
            {
                yield return (body, model);

                foreach (var target in CallsIn(body, model).SelectMany(called => (called.ReducedFrom ?? called).OriginalDefinition.DeclaringSyntaxReferences))
                    pending.Enqueue(target.GetSyntax());
            }
        }
    }

    /// <summary>The methods and constructors that the code calls or, as a method group, names.</summary>
    internal static IEnumerable<IMethodSymbol> CallsIn(SyntaxNode body, SemanticModel model)
    {
        foreach (var node in body.DescendantNodes())
        {
            var info = node switch
            {
                InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax => model.GetSymbolInfo(node),
                ArgumentSyntax { Expression: IdentifierNameSyntax or MemberAccessExpressionSyntax } argument => model.GetSymbolInfo(argument.Expression),
                _ => default,
            };
            if ((info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is IMethodSymbol called)
                yield return called;
        }
    }

    /// <summary>Where the code that runs at startup begins (<see cref="ReachableCode"/>): the program and the methods of a startup class, or every method of a library.</summary>
    internal static IReadOnlyList<SyntaxNode> EntryPoints(Compilation compilation)
    {
        var found = new List<SyntaxNode>();
        if (compilation.GetEntryPoint(default) is { } entry)
            found.AddRange(entry.DeclaringSyntaxReferences.Select(declaration => declaration.GetSyntax()));

        found.AddRange(StartupClasses(compilation)
            .SelectMany(BackendSource.BasesOf)
            .SelectMany(type => type.DeclaringSyntaxReferences)
            .SelectMany(type => ((TypeDeclarationSyntax)type.GetSyntax()).Members.Where(m => m is BaseMethodDeclarationSyntax)));

        if (found.Count == 0)
            found.AddRange(compilation.SyntaxTrees.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<BaseMethodDeclarationSyntax>()));
        return found;
    }

    /// <summary>
    /// The classes of which the host makes one and calls its methods: one that is called
    /// <c>…Startup</c>, that of an environment (<c>StartupProduction</c>), and the one
    /// <c>UseStartup&lt;T&gt;()</c> names, whatever its name. A static class is none of them: it counts
    /// only in a library that has neither such a class nor a program.
    /// </summary>
    internal static IReadOnlyList<INamedTypeSymbol> StartupClasses(Compilation compilation)
    {
        var found = new List<INamedTypeSymbol>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                var named = node switch
                {
                    ClassDeclarationSyntax type when type.Identifier.ValueText is var name && (name.EndsWith("Startup", StringComparison.Ordinal) || name.StartsWith("Startup", StringComparison.Ordinal))
                        => (model ??= compilation.GetSemanticModel(tree)).GetDeclaredSymbol(type),
                    GenericNameSyntax { Identifier.ValueText: "UseStartup", TypeArgumentList.Arguments: [var argument] }
                        => (model ??= compilation.GetSemanticModel(tree)).GetTypeInfo(argument).Type,
                    TypeOfExpressionSyntax { Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "UseStartup" } } } } type
                        => (model ??= compilation.GetSemanticModel(tree)).GetTypeInfo(type.Type).Type,
                    _ => null,
                };
                if (named is INamedTypeSymbol { TypeKind: TypeKind.Class, DeclaringSyntaxReferences.IsEmpty: false } startup
                    && (node is not ClassDeclarationSyntax || startup.Name.EndsWith("Startup", StringComparison.Ordinal) || BackendSource.BasesOf(startup).Any(t => t.GetMembers("Configure").Length > 0)))
                {
                    found.Add(startup);
                }
            }
        }
        var all = found.Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToList();
        return all.TrueForAll(s => s.IsStatic) && compilation.GetEntryPoint(default) is null ? all : all.Where(s => !s.IsStatic).ToList();
    }

    /// <summary>The compilation and the compilations of the projects it references, each once.</summary>
    internal static IEnumerable<Compilation> WithReferencedProjects(Compilation compilation)
    {
        var seen = new HashSet<Compilation>();
        var pending = new Queue<Compilation>([compilation]);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (!seen.Add(current))
                continue;
            yield return current;
            foreach (var reference in current.References.OfType<CompilationReference>())
                pending.Enqueue(reference.Compilation);
        }
    }

    /// <summary>Whether the first argument is a <see cref="Type"/> that is not written as a <c>typeof</c>.</summary>
    private static bool FirstIsAType(ArgumentListSyntax? arguments, SemanticModel model)
        => arguments?.Arguments.FirstOrDefault(a => model.GetTypeInfo(a.Expression).ConvertedType?.ToDisplayString() == "System.Type") is { Expression: not TypeOfExpressionSyntax };

    private static void ReadCall(InvocationExpressionSyntax invocation, SemanticModel model, ServiceRegistrations found)
    {
        var nameSyntax = invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };
        if (nameSyntax is null)
            return;

        var name = nameSyntax.Identifier.ValueText;
        var isLifetime = Lifetimes.Contains(name);
        var isKeyed = KeyedLifetimes.Contains(name);
        var isDbContext = DbContexts.Contains(name);
        var isDescriptor = Descriptors.Contains(name);
        if (!isLifetime && !isKeyed && !isDbContext && !isDescriptor && name is not ("AddHttpClient" or "AddHostedService" or "Scan"))
            return;

        // What the call binds to says whether it is a registration at all: a method of the same
        // name on something else is none. A call that does not bind (an incomplete reference
        // set) is read by its name.
        var method = model.GetSymbolInfo(invocation).Symbol as IMethodSymbol;
        if (method is not null)
        {
            var onDescriptor = IsServiceDescriptor(method.ContainingType);
            if (isDescriptor != onDescriptor || (!onDescriptor && !RegistersIn(method)))
                return;
        }
        else if (isDescriptor)
        {
            return;
        }

        // Assembly scanning (Scrutor's Scan): what it registers is in no source.
        if (name == "Scan")
        {
            if (method is not null)
                found.NoteUnread("Scan(…)");
            return;
        }

        // The type arguments, written or inferred; else the typeof arguments.
        IReadOnlyList<ITypeSymbol> types = method is { TypeArguments.Length: > 0 }
            ? method.TypeArguments
            : nameSyntax is GenericNameSyntax generic
                ? generic.TypeArgumentList.Arguments.Select(argument => model.GetTypeInfo(argument).Type).OfType<ITypeSymbol>().ToList()
                : TypeOfArguments(invocation.ArgumentList, model);

        if (name == "AddHttpClient")
        {
            // Every form registers HttpClient itself; the generic ones a typed client as well.
            if (model.Compilation.GetTypeByMetadataName(HttpClient) is { } httpClient)
                found.Add(httpClient);
            ReadTypes(types, found);
        }
        else if (name == "AddHostedService")
        {
            if (types.Count > 0)
                found.AddOtherwise(types[0], "as a hosted service (IHostedService)");
        }
        else if (isKeyed)
        {
            if (types.Count > 0)
                found.AddOtherwise(types[0], "under a key, which [FromKeyedServices] names");
        }
        else if (isDbContext)
        {
            // AddDbContext<TService, TImplementation>() registers both types.
            foreach (var context in types.Take(2))
                found.Add(context);
        }
        else if (types.Count == 0 && (isLifetime || isDescriptor) && FirstIsAType(invocation.ArgumentList, model))
        {
            // The type is in a variable: registered, but as what is not written here.
            found.NoteUnread($"{name}(…)");
        }
        else
        {
            ReadTypes(types, found);
        }
    }

    /// <summary>The first type is the service; a second one is its implementation, which is not resolved by itself.</summary>
    private static void ReadTypes(IReadOnlyList<ITypeSymbol> types, ServiceRegistrations found)
    {
        if (types.Count == 0)
            return;

        found.Add(types[0]);
        if (types.Count > 1 && !SymbolEqualityComparer.Default.Equals(types[0], types[1]))
            found.AddOtherwise(types[1], $"as {types[0].ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}");
    }

    /// <summary>The types the <c>typeof</c> arguments name, in order: the service, then its implementation.</summary>
    private static IReadOnlyList<ITypeSymbol> TypeOfArguments(ArgumentListSyntax? arguments, SemanticModel model)
        => arguments?.Arguments
            .Select(argument => argument.Expression)
            .OfType<TypeOfExpressionSyntax>()
            .Select(typeOf => model.GetTypeInfo(typeOf.Type).Type)
            .OfType<ITypeSymbol>()
            .ToList() ?? [];

    /// <summary>Whether the method adds to an <c>IServiceCollection</c>: an extension of it, or a member of a type that is one.</summary>
    private static bool RegistersIn(IMethodSymbol method)
    {
        var receiver = method.ReducedFrom?.Parameters.FirstOrDefault()?.Type
            ?? (method.IsExtensionMethod ? method.Parameters.FirstOrDefault()?.Type : method.ContainingType);
        return receiver is not null
            && (receiver.ToDisplayString() == ServiceCollection || receiver.AllInterfaces.Any(i => i.ToDisplayString() == ServiceCollection));
    }

    private static bool IsServiceDescriptor(ITypeSymbol? type) => type?.ToDisplayString() == ServiceDescriptor;

    /// <summary>
    /// The hub whose options an assignment to a member of <c>HubOptions</c> sets, where they are
    /// a <c>HubOptions&lt;THub&gt;</c>: <c>o.X = …</c> or <c>X = …</c> in its object initializer.
    /// Null for the options of every hub.
    /// </summary>
    private static ITypeSymbol? OptionsOfOneHub(AssignmentExpressionSyntax assignment, SemanticModel model)
    {
        var options = assignment.Left is MemberAccessExpressionSyntax access
            ? model.GetTypeInfo(access.Expression).Type
            : assignment.Parent is InitializerExpressionSyntax { Parent: { } created } ? model.GetTypeInfo(created).Type : null;
        return options is INamedTypeSymbol { IsGenericType: true, TypeArguments: [var hub] } named
            && named.OriginalDefinition.ToDisplayString() == "Microsoft.AspNetCore.SignalR.HubOptions<THub>"
            ? hub
            : null;
    }

    private static string? AssignedMember(ExpressionSyntax target) => target switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        _ => null,
    };
}
