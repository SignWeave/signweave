using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// The semantic model of a syntax tree of the backend or of a project it references, each made
/// once. A controller of a referenced project has its source in that project's compilation.
/// </summary>
internal sealed class SemanticModels(Compilation compilation)
{
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];
    private Dictionary<SyntaxTree, Compilation>? _owners;

    /// <summary>The model of <paramref name="tree"/>, or null where no compilation of the backend has the tree.</summary>
    public SemanticModel? Of(SyntaxTree tree)
    {
        if (_models.TryGetValue(tree, out var model))
            return model;
        _owners ??= ServiceRegistrationDetector.WithReferencedProjects(compilation)
            .SelectMany(c => c.SyntaxTrees.Select(t => (Tree: t, Owner: c)))
            .GroupBy(p => p.Tree)
            .ToDictionary(g => g.Key, g => g.First().Owner);
        if (!_owners.TryGetValue(tree, out var owner))
            return null;
        model = owner.GetSemanticModel(tree);
        _models[tree] = model;
        return model;
    }
}
