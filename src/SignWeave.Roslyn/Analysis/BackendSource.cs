using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// The source of a backend and of the projects it references: where a symbol is declared, and
/// what a call of a virtual member or of one of an interface can run.
/// </summary>
/// <remarks>
/// Members are told apart by their declaration, not by their symbol. A library for another
/// target framework has one symbol in its own compilation and another one where the backend
/// refers to it, and the two are not equal (#475).
/// </remarks>
internal sealed class BackendSource
{
    private readonly Dictionary<SyntaxTree, Compilation> _owners = [];
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
    private readonly Lazy<Overrides> _overrides;

    public BackendSource(Compilation compilation)
    {
        foreach (var project in ServiceRegistrationDetector.WithReferencedProjects(compilation))
        {
            foreach (var tree in project.SyntaxTrees)
                _owners.TryAdd(tree, project);
        }
        _overrides = new Lazy<Overrides>(ReadOverrides);
    }

    /// <summary>A member a type runs for a virtual member or one of an interface.</summary>
    /// <param name="Type">The type, which can be made with <c>new</c>.</param>
    /// <param name="Member">Its own member, or the one it inherits.</param>
    public sealed record Implementation(INamedTypeSymbol Type, ISymbol Member);

    public IEnumerable<SyntaxTree> Trees => _owners.Keys;

    /// <summary>Takes a model that is there already, for what it has read of its file.</summary>
    public void Use(SemanticModel model)
    {
        if (_owners.ContainsKey(model.SyntaxTree))
            _models.TryAdd(model.SyntaxTree, model);
    }

    /// <summary>The model for a node, from the compilation that has its file; null for a node of no project.</summary>
    public SemanticModel? ModelOf(SyntaxNode node)
    {
        if (_models.TryGetValue(node.SyntaxTree, out var model))
            return model;
        return _owners.TryGetValue(node.SyntaxTree, out var project) ? _models[node.SyntaxTree] = project.GetSemanticModel(node.SyntaxTree) : null;
    }

    /// <summary>Where a symbol is declared in the source; null for one of the framework or of a package.</summary>
    public static SyntaxNode? Declaration(ISymbol symbol) => symbol switch
    {
        IMethodSymbol method when (method.ReducedFrom ?? method).OriginalDefinition is var definition => Syntax(definition.PartialImplementationPart ?? definition),
        IPropertySymbol { OriginalDefinition: var definition } => Syntax(definition.PartialImplementationPart ?? definition),
        _ => Syntax(symbol.OriginalDefinition),
    };

    private static SyntaxNode? Syntax(ISymbol symbol) => symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

    /// <summary>A type and its base classes, as far as they are in the source.</summary>
    public static IEnumerable<INamedTypeSymbol> BasesOf(INamedTypeSymbol type)
    {
        for (var current = type; current is { DeclaringSyntaxReferences.IsEmpty: false }; current = current.BaseType)
            yield return current;
    }

    /// <summary>Whether a call of the member runs what the object's own type has for it.</summary>
    public static bool IsVirtual(ISymbol member)
        => member.ContainingType?.TypeKind == TypeKind.Interface || member.IsAbstract || member.IsVirtual || member.IsOverride;

    /// <summary>What a call of a virtual member or one of an interface can run, for each type of the source that can be made.</summary>
    public IReadOnlyList<Implementation> Implementations(ISymbol member)
        => Declaration(Root(member)) is { } slot && _overrides.Value.ByMember.TryGetValue(slot, out var found) ? found : [];

    /// <summary>The virtual members and those of an interface that a member is run for, by their declarations.</summary>
    public IEnumerable<SyntaxNode> ImplementedBy(SyntaxNode declaration)
        => _overrides.Value.ByImplementation.TryGetValue(declaration, out var found) ? found : [];

    private sealed record Overrides(Dictionary<SyntaxNode, List<Implementation>> ByMember, Dictionary<SyntaxNode, HashSet<SyntaxNode>> ByImplementation);

    private Overrides ReadOverrides()
    {
        var read = new Overrides([], []);
        foreach (var (tree, _) in _owners)
        {
            foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                // Of a partial type once.
                if (ModelOf(declaration)?.GetDeclaredSymbol(declaration) is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct, IsAbstract: false } type
                    || Syntax(type) != declaration)
                {
                    continue;
                }
                foreach (var (member, own) in MembersOf(type))
                    Note(read, type, member, own);
            }
        }
        return read;
    }

    private static IEnumerable<(ISymbol Member, ISymbol Own)> MembersOf(INamedTypeSymbol type)
    {
        foreach (var member in type.AllInterfaces.Where(i => !i.DeclaringSyntaxReferences.IsEmpty).SelectMany(i => i.GetMembers()).Where(CanBeCalled))
        {
            if (type.FindImplementationForInterfaceMember(member) is { } own)
                yield return (member, own);
        }

        var seen = new HashSet<SyntaxNode>();
        for (var current = type; current is { DeclaringSyntaxReferences.IsEmpty: false }; current = current.BaseType)
        {
            foreach (var own in current.GetMembers().Where(CanBeCalled).Where(IsVirtual))
            {
                if (Root(own) is var root && Declaration(root) is { } slot && seen.Add(slot))
                    yield return (root, own);
            }
        }

        static bool CanBeCalled(ISymbol member) => member is IMethodSymbol { MethodKind: MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation } or IPropertySymbol;
    }

    private static void Note(Overrides read, INamedTypeSymbol type, ISymbol member, ISymbol own)
    {
        if (Declaration(member) is not { } slot)
            return;
        if (!read.ByMember.TryGetValue(slot, out var implementations))
            read.ByMember[slot] = implementations = [];
        implementations.Add(new Implementation(type, own));

        if (Declaration(own) is not { } declaration || declaration == slot)
            return;
        if (!read.ByImplementation.TryGetValue(declaration, out var members))
            read.ByImplementation[declaration] = members = [];
        members.Add(slot);
    }

    /// <summary>The member that the overrides in its derived classes stand for.</summary>
    private static ISymbol Root(ISymbol member)
    {
        while (true)
        {
            ISymbol? overridden = member is IMethodSymbol method ? method.OverriddenMethod : (member as IPropertySymbol)?.OverriddenProperty;
            if (overridden is null)
                return member;
            member = overridden;
        }
    }
}
