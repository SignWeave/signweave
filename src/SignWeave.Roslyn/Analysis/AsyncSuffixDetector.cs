using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.Diagnostics;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Reads <c>MvcOptions.SuppressAsyncSuffixInActionNames</c> from the backend's source (#380,
/// ADR 0001, addendum). The switch decides whether the <c>[action]</c> token of <c>GetAsync</c> is
/// <c>Get</c> or <c>GetAsync</c>, so a wrong value is a path the server answers with 404.
/// </summary>
/// <remarks>
/// It starts from the assignments to the switch, in the backend and in the projects it
/// references, and asks of each whether the startup code runs it. An assignment nobody runs says
/// nothing. One that may run, or whose value is not read, leaves the switch in doubt where it
/// could change the value: the default is kept then, and <c>SW2040</c> names the key. A backend that
/// never mentions the switch has the default, without a warning.
/// </remarks>
internal sealed class AsyncSuffixDetector
{
    private const string Switch = "SuppressAsyncSuffixInActionNames";
    private const string MvcOptions = "Microsoft.AspNetCore.Mvc.MvcOptions";
    private const string Key = "routeOptions.suppressAsyncSuffixInActionNames";

    /// <summary>The value of a backend that does not set the switch.</summary>
    private const bool Default = true;

    /// <summary>Whether the startup code runs something; a later value is the surer one.</summary>
    private enum Runs { Never, Maybe, Always }

    private readonly Compilation _compilation;
    private readonly BackendSource _source;
    private readonly Dictionary<SyntaxNode, Runs> _members = [];
    private readonly Lazy<(HashSet<SyntaxNode> Program, HashSet<INamedTypeSymbol> Startups)> _entry;

    private AsyncSuffixDetector(Compilation compilation)
    {
        _compilation = compilation;
        _source = new BackendSource(compilation);
        _entry = new(() => (
            compilation.GetEntryPoint(default) is { } entry ? entry.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).ToHashSet() : [],
            ServiceRegistrationDetector.StartupClasses(compilation).SelectMany(BackendSource.BasesOf).ToHashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default)));
    }

    /// <summary>
    /// Whether the backend leaves a trailing <c>Async</c> out of the names of its actions. Ask only
    /// where an action's path depends on it: a warning about it helps nobody else.
    /// </summary>
    /// <param name="compilation">The backend.</param>
    /// <param name="action">An action whose path depends on the switch, for the warning.</param>
    /// <param name="diagnostics">Gets <c>SW2040</c> where the source leaves the switch in doubt.</param>
    public static bool IsSuppressed(Compilation compilation, string action, ICollection<SignWeaveDiagnostic> diagnostics)
        => new AsyncSuffixDetector(compilation).Read(action, diagnostics);

    private bool Read(string action, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        // The values the switch may have once the backend has started.
        var possible = new HashSet<bool>();
        var isSet = false;
        AssignmentExpressionSyntax? doubtful = null;
        foreach (var (assignment, model) in Assignments())
        {
            var runs = RunsOptions(assignment, model);
            if (runs == Runs.Never)
                continue;
            var value = model.GetConstantValue(assignment.Right) is { HasValue: true, Value: bool constant } ? constant : (bool?)null;
            if (value is { } known)
                possible.Add(known);
            else
                possible.UnionWith([true, false]);
            isSet |= runs == Runs.Always;
            if (value is null || (runs == Runs.Maybe && value != Default))
                doubtful ??= assignment;
        }
        // Nothing sets it for certain: it may have its default.
        if (!isSet)
            possible.Add(Default);
        if (possible.Count == 1)
            return possible.Single();

        var reason = doubtful is null
            ? "it is set to true in one place and to false in another, and which runs last is not read"
            : $"{Path.GetFileName(doubtful.SyntaxTree.FilePath)}, line {doubtful.GetLocation().GetLineSpan().StartLinePosition.Line + 1}, sets it under a condition, to a value that is no constant, or in code that is not followed";
        diagnostics.Add(new SignWeaveDiagnostic(
            DiagnosticCatalog.AsyncSuffixUnread,
            Key,
            $"The backend sets MvcOptions.{Switch}, but to what could not be read: {reason}. "
            + $"The client takes ASP.NET Core's default, so an [action] in a route is the action's name without \"Async\", as for {action}; where the backend keeps the suffix, such a path is answered with 404. "
            + $"Set {Key} in signweave.yaml to true or false, as the backend sets the option."));
        return Default;
    }

    /// <summary>The assignments to the switch, in the backend and the projects it references.</summary>
    private IEnumerable<(AssignmentExpressionSyntax Assignment, SemanticModel Model)> Assignments()
    {
        foreach (var tree in _source.Trees)
        {
            if (!tree.GetText().ToString().Contains(Switch, StringComparison.Ordinal))
                continue;
            foreach (var assignment in tree.GetRoot().DescendantNodes().OfType<AssignmentExpressionSyntax>())
            {
                var name = assignment.Left switch
                {
                    MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                    IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                    _ => null,
                };
                // Where the reference does not bind, the written name is taken.
                if (name == Switch && _source.ModelOf(assignment) is { } model
                    && (model.GetSymbolInfo(assignment.Left).Symbol is not { } symbol || symbol.ContainingType?.ToDisplayString() == MvcOptions))
                {
                    yield return (assignment, model);
                }
            }
        }
    }

    /// <summary>
    /// Whether the startup code runs the assignment for the options MVC uses. That can be certain
    /// only for an assignment to the options the code is handed (<c>o.Switch = …</c> of a parameter
    /// <c>o</c>); what becomes of any other object is not followed.
    /// </summary>
    private Runs RunsOptions(AssignmentExpressionSyntax assignment, SemanticModel model)
    {
        var handed = assignment.Left is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver }
            && model.GetSymbolInfo(receiver).Symbol is IParameterSymbol;
        return Least(RunsAt(assignment), handed ? Runs.Always : Runs.Maybe);
    }

    private static Runs Least(Runs left, Runs right) => left < right ? left : right;

    // ── Whether code runs ──

    /// <summary>
    /// Whether the startup code runs what is written at <paramref name="node"/>. A <c>try</c> and an
    /// early <c>return</c> around a statement of the program itself are no doubt: where it is left
    /// before the statement, there is no server either (a <c>try</c> around the whole program for
    /// the log, a <c>--migrate</c> that ends).
    /// </summary>
    private Runs RunsAt(SyntaxNode node)
    {
        var most = RouteOptionsDetector.InConditionalDirective(node) ? Runs.Maybe : Runs.Always;
        var mayBeLeft = false;
        var child = node;
        for (var current = node.Parent; current is not null; child = current, current = current.Parent)
        {
            switch (current)
            {
                case AnonymousFunctionExpressionSyntax lambda:
                    return Least(most, mayBeLeft || LeavesBefore(lambda.Body, node) ? Least(RunsLambda(lambda), Runs.Maybe) : RunsLambda(lambda));
                case BaseMethodDeclarationSyntax when _entry.Value.Program.Contains(current):
                    return most;
                case BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax:
                    return Least(most, mayBeLeft || LeavesBefore(current, node) ? Least(RunsMember(current), Runs.Maybe) : RunsMember(current));
                case GlobalStatementSyntax { Parent: CompilationUnitSyntax unit }:
                    return _entry.Value.Program.Contains(unit) ? most : Runs.Never;
                // A property, an initializer: what reads it is not followed.
                case MemberDeclarationSyntax and not GlobalStatementSyntax:
                    return Runs.Maybe;
                case TryStatementSyntax attempt when attempt.Block == child:
                    mayBeLeft = true;
                    break;
                default:
                    if (RouteOptionsDetector.IsConditional(current))
                        most = Runs.Maybe;
                    break;
            }
        }
        return Runs.Maybe;
    }

    /// <summary>Whether the code may be left before <paramref name="node"/> (<c>if (…) return;</c>).</summary>
    private static bool LeavesBefore(SyntaxNode body, SyntaxNode node)
        => body.DescendantNodes(n => n == body || n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax))
            .Any(n => n is ReturnStatementSyntax or GotoStatementSyntax && n.Span.End <= node.SpanStart);

    /// <summary>
    /// A lambda runs where the call it is an argument of does. One that configures MVC's options
    /// for a name of their own does not configure those MVC uses. What a method of the source does
    /// with a lambda it is handed, and where one in a variable goes, is not followed.
    /// </summary>
    private Runs RunsLambda(AnonymousFunctionExpressionSyntax lambda)
    {
        if (lambda.Parent is not ArgumentSyntax argument || _source.ModelOf(lambda) is not { } model)
            return Runs.Maybe;
        return RunsArgument(argument, model, model.GetSymbolInfo(lambda).Symbol as IMethodSymbol);
    }

    /// <summary>Whether a lambda or a method group runs that is an argument of a call.</summary>
    private Runs RunsArgument(ArgumentSyntax argument, SemanticModel model, IMethodSymbol? function)
    {
        if (argument.Parent?.Parent is not (InvocationExpressionSyntax or BaseObjectCreationExpressionSyntax))
            return Runs.Maybe;
        var call = argument.Parent.Parent;
        if (model.GetSymbolInfo(call).Symbol is { DeclaringSyntaxReferences.Length: > 0 })
            return Least(RunsAt(call), Runs.Maybe);

        var most = Runs.Always;
        if (function is not null && function.Parameters.Any(IsMvcOptions) && call is InvocationExpressionSyntax invocation)
        {
            most = RouteOptionsDetector.NameOf(NamesIn(invocation, model), model) switch
            {
                RouteOptionsDetector.NameKind.Default => Runs.Always,
                RouteOptionsDetector.NameKind.Other => Runs.Never,
                _ => Runs.Maybe,
            };
        }
        return Least(most, RunsAt(call));
    }

    private static bool IsMvcOptions(IParameterSymbol parameter) => parameter.Type.ToDisplayString() == MvcOptions;

    /// <summary>The name of the options a call configures: its own argument, or that of the <c>AddOptions&lt;MvcOptions&gt;("name")</c> before it.</summary>
    private static IEnumerable<ExpressionSyntax> NamesIn(InvocationExpressionSyntax call, SemanticModel model)
    {
        for (var current = call; current is not null; current = (current.Expression as MemberAccessExpressionSyntax)?.Expression as InvocationExpressionSyntax)
        {
            if (current != call && model.GetSymbolInfo(current).Symbol is not IMethodSymbol { ReturnType: INamedTypeSymbol { Name: "OptionsBuilder" } })
                break;
            foreach (var argument in current.ArgumentList.Arguments)
            {
                if (model.GetTypeInfo(argument.Expression).ConvertedType is { SpecialType: SpecialType.System_String })
                    yield return argument.Expression;
            }
        }
    }

    /// <summary>Whether the startup code calls a method or a local function.</summary>
    private Runs RunsMember(SyntaxNode declaration)
    {
        if (_members.TryGetValue(declaration, out var known))
            return known;
        // A method on its own way to itself adds nothing.
        _members[declaration] = Runs.Never;
        return _members[declaration] = ReadMember(declaration);
    }

    private Runs ReadMember(SyntaxNode declaration)
    {
        if (_source.ModelOf(declaration)?.GetDeclaredSymbol(declaration) is not IMethodSymbol method)
            return Runs.Maybe;
        if (_entry.Value.Program.Contains(declaration))
            return Runs.Always;

        var runs = ByHost(method);
        if (ConfiguresMvcOptions(method))
            runs = Most(runs, RunsOptionsClass(method.ContainingType));
        else if (BackendSource.IsVirtual(method) || ImplementsInterface(method) || method.MethodKind != MethodKind.Ordinary && method.MethodKind != MethodKind.LocalFunction)
            runs = Most(runs, Runs.Maybe); // Called through its base or its interface, or a constructor: what calls it is not followed.

        foreach (var (name, model) in Names(method.Name))
        {
            if (runs == Runs.Always)
                break;
            if (model.GetSymbolInfo(name) is var info && (info.Symbol ?? info.CandidateSymbols.FirstOrDefault()) is { } symbol && BackendSource.Declaration(symbol) == declaration)
                runs = Most(runs, RunsReference(name, model, method));
        }

        // A project without a program and a startup class: what calls its methods is in another one.
        return runs == Runs.Never && _entry.Value is { Program.Count: 0, Startups.Count: 0 } && _compilation.ContainsSyntaxTree(declaration.SyntaxTree)
            ? Runs.Always
            : runs;
    }

    private static Runs Most(Runs left, Runs right) => left > right ? left : right;

    /// <summary>
    /// The methods of a startup class the host calls itself. Those of one environment
    /// (<c>ConfigureProductionServices</c>) run in that environment only.
    /// </summary>
    private Runs ByHost(IMethodSymbol method)
    {
        if (method.ContainingType is not { } type || !_entry.Value.Startups.Contains(type))
            return Runs.Never;
        if (method.MethodKind == MethodKind.Constructor || method.Name is "ConfigureServices" or "Configure")
            return Runs.Always;
        return method.DeclaredAccessibility == Accessibility.Public && method.Name.StartsWith("Configure", StringComparison.Ordinal) ? Runs.Maybe : Runs.Never;
    }

    private static bool ImplementsInterface(IMethodSymbol method)
        => method.ExplicitInterfaceImplementations.Length > 0
            || method.ContainingType.AllInterfaces.SelectMany(i => i.GetMembers(method.Name))
                .Any(m => SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(m), method));

    /// <summary>What a name of the method says: the call it is of, the call it is handed to, or something that is not followed.</summary>
    private Runs RunsReference(SimpleNameSyntax name, SemanticModel model, IMethodSymbol method)
    {
        SyntaxNode expression = name;
        while (expression.Parent is MemberAccessExpressionSyntax access && access.Name == expression || expression.Parent is QualifiedNameSyntax or MemberBindingExpressionSyntax)
            expression = expression.Parent!;
        return expression.Parent switch
        {
            InvocationExpressionSyntax call when call.Expression == expression => RunsAt(call),
            ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "nameof" } } } => Runs.Never,
            ArgumentSyntax argument => RunsArgument(argument, model, method),
            _ => Runs.Maybe,
        };
    }

    // ── A class that configures the options ──

    /// <summary>Whether the method is the one of an <c>IConfigureOptions&lt;MvcOptions&gt;</c> (or a relative) that the framework calls.</summary>
    private static bool ConfiguresMvcOptions(IMethodSymbol method)
        => method.Parameters.Any(IsMvcOptions) && method.ContainingType is { } type
            && type.AllInterfaces.Any(i => RouteOptionsDetector.ConfigureInterfaces.Contains(i.OriginalDefinition.ToDisplayString()) && i.TypeArguments[0].ToDisplayString() == MvcOptions)
            && ImplementsInterface(method);

    /// <summary>
    /// Whether the startup code registers the class: a call that names it
    /// (<c>ConfigureOptions&lt;Setup&gt;()</c>, <c>AddSingleton&lt;IConfigureOptions&lt;MvcOptions&gt;, Setup&gt;()</c>,
    /// <c>new Setup()</c>). One that only code names that never runs is not registered. One that
    /// nothing names may be found by scanning the assembly, and where a name goes that is in no
    /// call is not followed.
    /// </summary>
    private Runs RunsOptionsClass(INamedTypeSymbol type)
    {
        Runs? runs = null;
        foreach (var (name, model) in Names(type.Name))
        {
            if (runs == Runs.Always)
                break;
            if (BackendSource.Declaration(model.GetTypeInfo(name).Type ?? type) != BackendSource.Declaration(type))
                continue;
            var call = name.Ancestors().TakeWhile(a => a is not MemberDeclarationSyntax || a is GlobalStatementSyntax).OfType<InvocationExpressionSyntax>().FirstOrDefault();
            runs = Most(runs ?? Runs.Never, call is not null ? RunsAt(call) : Least(RunsAt(name), Runs.Maybe));
        }
        return runs ?? Runs.Maybe;
    }

    /// <summary>Every place in the source where the name is written, apart from declarations.</summary>
    private IEnumerable<(SimpleNameSyntax Name, SemanticModel Model)> Names(string text)
        => _source.Trees
            .Where(tree => tree.GetText().ToString().Contains(text, StringComparison.Ordinal))
            .SelectMany(tree => tree.GetRoot().DescendantNodes().OfType<SimpleNameSyntax>())
            .Where(name => name.Identifier.ValueText == text)
            .Select(name => (name, _source.ModelOf(name)!));
}
