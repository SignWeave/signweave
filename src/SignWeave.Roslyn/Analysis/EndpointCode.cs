using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// The code of a backend that has to do with its endpoints: it names a route group, an endpoint
/// builder or one of their methods, or something that does. Only this code is walked for the
/// conventions of the controllers (#475); the rest, such as the handlers of minimal APIs with the
/// whole application behind them, cannot bear on them.
/// </summary>
/// <remarks>
/// It is found from the back: from the words below to what contains them, and from there to
/// every place in the source that names it. So nothing has to be known about who calls what, and
/// the size of the rest of the backend does not matter.
/// </remarks>
internal sealed class EndpointCode
{
    private static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "MapControllers", "MapDefaultControllerRoute", "MapControllerRoute", "MapAreaControllerRoute",
        "MapGroup", "RequireAuthorization", "AllowAnonymous",
        "RouteGroupBuilder", "IEndpointRouteBuilder", "IEndpointConventionBuilder", "ControllerActionEndpointConventionBuilder",
        "WebApplication", "IApplicationBuilder",
    };

    private readonly BackendSource _source;
    private readonly HashSet<SyntaxNode> _found = [];
    private readonly HashSet<string> _names = new(Words, StringComparer.Ordinal);
    private readonly Queue<SyntaxNode> _pending = [];

    public EndpointCode(BackendSource source)
    {
        _source = source;
        var names = new Dictionary<string, List<SimpleNameSyntax>>(StringComparer.Ordinal);
        foreach (var name in source.Trees.SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>()))
        {
            var text = name.Identifier.ValueText;
            if (Words.Contains(text))
                AddAround(name);
            else if (names.TryGetValue(text, out var same))
                same.Add(name);
            else
                names[text] = [name];
        }

        while (_pending.TryDequeue(out var declaration))
        {
            foreach (var member in source.ImplementedBy(declaration))
                AddAround(member);

            if (NameOf(declaration) is not { } text || !names.TryGetValue(text, out var places))
                continue;
            _names.Add(text);
            // A parameter of a primary constructor is seen in its type only; a record makes a property of it.
            var scope = declaration is ParameterSyntax { Parent.Parent: ClassDeclarationSyntax or StructDeclarationSyntax } parameter ? parameter.Parent!.Parent : null;
            foreach (var place in places)
            {
                if ((scope is null || (scope.SyntaxTree == place.SyntaxTree && scope.Span.Contains(place.Span))) && !IsKnown(place) && Names(place, declaration))
                    AddAround(place);
            }
        }
    }

    /// <summary>Whether a method, a lambda or a property's getter has to do with the endpoints.</summary>
    public bool Contains(SyntaxNode declaration)
        => _found.Contains(declaration)
           || (declaration is AccessorDeclarationSyntax or ArrowExpressionClauseSyntax && declaration.FirstAncestorOrSelf<BasePropertyDeclarationSyntax>() is { } property && _found.Contains(property));

    /// <summary>Whether something in the node may have to do with the endpoints, by its name alone.</summary>
    public bool IsNamedIn(SyntaxNode node) => node.DescendantNodesAndSelf().OfType<SimpleNameSyntax>().Any(n => _names.Contains(n.Identifier.ValueText));

    /// <summary>Adds everything that contains the node and can be called, read or made.</summary>
    private void AddAround(SyntaxNode node)
    {
        foreach (var around in node.AncestorsAndSelf())
        {
            switch (around)
            {
                case AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or CompilationUnitSyntax:
                case ParameterSyntax { Parent.Parent: TypeDeclarationSyntax and not ExtensionBlockDeclarationSyntax }:
                    Add(around);
                    break;
                case BaseFieldDeclarationSyntax field:
                    foreach (var variable in field.Declaration.Variables)
                        Add(variable);
                    break;
                // What the block extends is a parameter of each of its members.
                case ExtensionBlockDeclarationSyntax { ParameterList: { } parameters } block when parameters.Span.Contains(node.Span):
                    foreach (var member in block.Members)
                        Add(member);
                    break;
                // A class that only holds such methods is not made, and naming it calls nothing.
                case TypeDeclarationSyntax type and not ExtensionBlockDeclarationSyntax when !type.Modifiers.Any(m => m.ValueText == "static"):
                    Add(type);
                    break;
            }
        }
    }

    private void Add(SyntaxNode declaration)
    {
        if (_found.Add(declaration))
            _pending.Enqueue(declaration);
    }

    /// <summary>Whether what contains the node has been added: then so has everything around it.</summary>
    private bool IsKnown(SyntaxNode node)
        => node.Ancestors().FirstOrDefault(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax) is { } around
           && _found.Contains(around);

    private static string? NameOf(SyntaxNode declaration) => declaration switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        LocalFunctionStatementSyntax local => local.Identifier.ValueText,
        PropertyDeclarationSyntax property => property.Identifier.ValueText,
        VariableDeclaratorSyntax field => field.Identifier.ValueText,
        ParameterSyntax parameter => parameter.Identifier.ValueText,
        TypeDeclarationSyntax type => type.Identifier.ValueText,
        _ => null,
    };

    private bool Names(SimpleNameSyntax place, SyntaxNode declaration)
    {
        if (_source.ModelOf(place)?.GetSymbolInfo(place) is not { } info)
            return false;
        return (info.Symbol is { } symbol ? [symbol] : info.CandidateSymbols).Any(s => s is INamedTypeSymbol
            ? s.OriginalDefinition.DeclaringSyntaxReferences.Any(r => r.SyntaxTree == declaration.SyntaxTree && r.Span == declaration.Span)
            : BackendSource.Declaration(s) == declaration);
    }
}
