using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using State = System.Collections.Generic.List<System.Collections.Immutable.ImmutableDictionary<string, SignWeave.Roslyn.Analysis.Values>>;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Walks the startup code as it runs (#475): statement by statement, and into every method of the
/// source that has to do with endpoints (<see cref="EndpointCode"/>), with what the call passes for
/// its parameters. Each <c>MapGroup(…)</c> makes a builder, <c>RequireAuthorization(…)</c> is noted
/// on the builders its receiver stands for, and each <c>MapControllers()</c> on what it is called on.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item>An expression stands for everything it may be: of a condition that is not the same in
///   every run both branches count, of several <c>return</c>s each. What may apply does.</item>
///   <item>A constant decides only where it is the whole truth. Whatever comes from outside, can be
///   written elsewhere or changes in a loop is an <see cref="UnknownValue"/> next to what is known.</item>
///   <item>A field or a property holds everything the walked code writes into it, whatever the
///   instance. A virtual member is that of the object where its making is seen, else each
///   implementation in the source.</item>
///   <item>A builder that the walk loses, in a package or an indexer, is unseen
///   (<see cref="EndpointBuilder.IsUnseen"/>). One that is handed to code that is not followed is
///   noted, and so is code that is handed a builder by nobody the walk sees: the two may belong
///   together (<see cref="SecuredGroupEscapes"/>, <see cref="MayBeSecuredOutside"/>).</item>
/// </list>
/// </remarks>
internal sealed class StartupWalk
{
    /// <summary>How many calls are entered, before the walk gives up (<see cref="IsIncomplete"/>).</summary>
    private const int MaxCalls = 10_000;

    /// <summary>
    /// How many more for each method it enters. A backend with a class for each endpoint has many
    /// methods, and each is entered a few times. What does not end has few.
    /// </summary>
    private const int MaxCallsPerMethod = 100;

    /// <summary>How deep calls are nested, before the walk gives up.</summary>
    private const int MaxDepth = 60;

    /// <summary>How often a method is entered from within itself with the same arguments: after that it finds nothing new.</summary>
    private const int MaxActive = 2;

    /// <summary>How many constants a value is told apart by.</summary>
    private const int MaxConstants = 16;

    private static readonly Values Nothing = [];
    private static readonly Values Unknown = [UnknownValue.Instance];

    private readonly BackendSource _source;
    private readonly EndpointCode _code;
    private readonly Dictionary<ITypeSymbol, BuilderKind> _kinds = new(SymbolEqualityComparer.Default);

    /// <summary>What fields, properties and the parameters of primary constructors hold, by declaration.</summary>
    private readonly Dictionary<SyntaxNode, Values> _members = [];
    private readonly HashSet<SyntaxNode> _initialized = [];

    /// <summary>The types a builder or a function is kept in: their methods are entered, whatever they name.</summary>
    private readonly HashSet<SyntaxNode> _keepers = [];

    private readonly Dictionary<SyntaxNode, (HashSet<string> InConstructors, HashSet<string> Later)> _written = [];
    private readonly Dictionary<SyntaxNode, HashSet<string>> _writtenWithin = [];
    private readonly Dictionary<(SyntaxNode, string), int> _active = [];

    /// <summary>The methods and lambdas the walk has been in.</summary>
    private readonly HashSet<SyntaxNode> _entered = [];

    /// <summary>The functions the framework or a package was given to keep: who calls them, and with what, is not seen.</summary>
    private readonly Dictionary<SyntaxNode, PassedFunction> _handedOut = [];

    /// <summary>The builders that were given to code that is not followed.</summary>
    private readonly HashSet<EndpointBuilder> _escaped = [];

    /// <summary>The types of the objects a method of the framework was given as an <c>object</c>, such as <c>Bind(options)</c>: it may write any of their members.</summary>
    private readonly HashSet<ITypeSymbol> _exposed = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<object, int> _numbers = [];

    private readonly EndpointBuilder _app;
    private WalkBranch _branch = new(parent: null);

    /// <summary>What the variables hold at each <c>break</c> and <c>continue</c> of the loop or <c>switch</c> the walk is in.</summary>
    private List<State> _jumps = [];
    private bool _hasJumped;

    /// <summary>Whether a path has left the method: what follows then runs under a condition.</summary>
    private bool _hasLeft;
    private bool _isCaught;

    /// <summary><c>RequireAuthorization(…)</c> is called on a parameter of code whose caller is not seen.</summary>
    private bool _isGivenSecured;

    /// <summary>How often something new was written into a member.</summary>
    private int _changes;
    private int _calls;
    private int _depth;

    public StartupWalk(BackendSource source)
    {
        _source = source;
        _code = new EndpointCode(source);
        _app = new EndpointBuilder(BuilderKind.Application, [], _branch);
    }

    /// <summary>The builders <c>MapControllers()</c> returns, one for each time it is reached.</summary>
    public List<EndpointBuilder> Controllers { get; } = [];

    /// <summary>The calls of <c>MapControllers()</c> that are reached.</summary>
    public HashSet<InvocationExpressionSyntax> Reached { get; } = [];

    /// <summary><c>RequireAuthorization(…)</c> is called on a route group, also where the code has it under another type.</summary>
    public bool GroupRequiresAuthorization { get; private set; }

    /// <summary><c>RequireAuthorization(…)</c> is called on a route group that could not be followed: it may be any of those that are known.</summary>
    public bool UnseenGroupRequiresAuthorization { get; private set; }

    /// <summary><c>RequireAuthorization(…)</c> is called on a builder of endpoints that could not be followed: it may be that of the controllers.</summary>
    public bool UnseenConventionRequiresAuthorization { get; private set; }

    /// <summary>A route group that requires authorization was given to code that is not followed.</summary>
    public bool SecuredGroupEscapes => _escaped.Any(b => b.WithParents().Any(p => p.Kind == BuilderKind.Group && p.Conventions.Count > 0));

    /// <summary>The code is too long or nested too deeply, and was not walked to its end.</summary>
    public bool IsIncomplete { get; private set; }

    /// <summary>Whether the call maps the controllers.</summary>
    public static bool MapsControllers(InvocationExpressionSyntax invocation)
        => NameOf(invocation) is "MapControllers" or "MapDefaultControllerRoute" or "MapControllerRoute" or "MapAreaControllerRoute";

    /// <summary>Whether a method, a lambda or a property has to do with the endpoints.</summary>
    public bool Concerns(SyntaxNode declaration) => _code.Contains(declaration);

    /// <summary>Whether the controllers or a group they are on were given to code that is not followed, and code whose caller is not seen secures what it is given.</summary>
    public bool MayBeSecuredOutside(IEnumerable<EndpointBuilder> controllers) => _isGivenSecured && controllers.Any(_escaped.Contains);

    /// <summary>Walks code that nothing seen calls: the program, a method of a startup class, the methods of a library.</summary>
    /// <param name="declaration">The program or the method.</param>
    /// <param name="self">What <c>this</c> is in it.</param>
    public void Start(SyntaxNode declaration, MadeInstance? self)
        => HandOut(Enter(declaration, self is null ? Unknown : [self], [], outer: null, returns: null, isStart: true));

    /// <summary>Makes an object of a startup class, as the host does.</summary>
    public void Make(MadeInstance startup)
    {
        if (startup.Type.InstanceConstructors.FirstOrDefault() is { } constructor)
            Construct(constructor, [], [startup]);
    }

    /// <summary>Walks the functions the framework or a package was given to keep, where nothing that is seen has called them.</summary>
    public void RunHandedOut()
    {
        while (_handedOut.Values.FirstOrDefault(f => !_entered.Contains(f.Declaration)) is { } function)
            HandOut(Call(function, [], returns: null));
    }

    /// <summary>Evaluates the expression around a call in code that is not reached, with nothing known about its variables.</summary>
    public void Evaluate(InvocationExpressionSyntax call)
    {
        if (_source.ModelOf(call) is not { } model)
            return;
        ExpressionSyntax outermost = call;
        foreach (var around in call.Ancestors().TakeWhile(a => a is not (StatementSyntax or AnonymousFunctionExpressionSyntax or MemberDeclarationSyntax)))
        {
            if (around is ExpressionSyntax expression)
                outermost = expression;
        }
        Evaluate(outermost, new WalkFrame(outermost, model, outer: null, Unknown));
    }

    // ── What is known of a type ──

    private BuilderKind Kind(ITypeSymbol? type)
    {
        if (type is null)
            return BuilderKind.None;
        if (_kinds.TryGetValue(type, out var known))
            return known;

        _kinds[type] = BuilderKind.None; // A type parameter can be constrained by itself.
        var kind = BuilderKind.None;
        if (type is ITypeParameterSymbol parameter)
        {
            kind = parameter.ConstraintTypes.Select(Kind).Where(k => k != BuilderKind.None).FirstOrDefault();
        }
        else if (type.Name == "RouteGroupBuilder")
        {
            kind = BuilderKind.Group;
        }
        else
        {
            var all = type.AllInterfaces.Select(i => i.Name).Append(type.Name).ToHashSet();
            kind = all.Contains("IApplicationBuilder") ? BuilderKind.Application
                : all.Contains("IEndpointRouteBuilder") ? BuilderKind.Endpoints
                : all.Contains("IEndpointConventionBuilder") ? BuilderKind.Convention
                : BuilderKind.None;
        }
        return _kinds[type] = kind;
    }

    /// <summary>Whether a value of the type is nothing but itself: a number, a text, a flag.</summary>
    private static bool IsPlain(ITypeSymbol? type) => type switch
    {
        null => false,
        { TypeKind: TypeKind.Enum } => true,
        INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T, TypeArguments: [var underlying] } => IsPlain(underlying),
        _ => type.SpecialType is >= SpecialType.System_Void and <= SpecialType.System_String,
    };

    /// <summary>A value the walk has not seen made: what its type says about it.</summary>
    private Values Unseen(ITypeSymbol? type) => Kind(type) switch
    {
        BuilderKind.None => Unknown,
        BuilderKind.Application => [_app],
        var kind => [new EndpointBuilder(kind, [], _branch) { IsUnseen = true, IsOfOthers = IsOfOthers(type) }],
    };

    /// <summary>A parameter nothing the walk sees passes a value for.</summary>
    private Values Given(ITypeSymbol? type) => Kind(type) switch
    {
        BuilderKind.None => Unknown,
        BuilderKind.Application => [_app],
        var kind => [new EndpointBuilder(kind, [], _branch) { IsUnseen = true, IsGiven = true, IsOfOthers = IsOfOthers(type) }],
    };

    private bool IsOfOthers(ITypeSymbol? type)
        => Kind(type) == BuilderKind.Convention && type is INamedTypeSymbol { Name: not ("ControllerActionEndpointConventionBuilder" or "IEndpointConventionBuilder") };

    /// <summary>Whether a builder is of a kind; null where that is not known.</summary>
    private static bool? Is(EndpointBuilder builder, BuilderKind kind) => (builder.Kind, kind) switch
    {
        var (actual, asked) when actual == asked => true,
        (BuilderKind.Application, BuilderKind.Endpoints) or (BuilderKind.Group, BuilderKind.Endpoints or BuilderKind.Convention) => true,
        (BuilderKind.Endpoints, _) => null,
        (BuilderKind.Convention, BuilderKind.Group or BuilderKind.Endpoints) => builder.IsUnseen ? null : false,
        _ => false,
    };

    /// <summary>What of a value has a type, and whether all of it does.</summary>
    private (Values Matching, bool? All) OfType(Values value, ITypeSymbol? type)
    {
        var kind = Kind(type);
        if (kind == BuilderKind.None)
            return (value.Remove(ConstantValue.Null), value.All(v => v is ConstantValue { Value: null }) && !value.IsEmpty ? false : null);

        var answers = value.Select(v => v switch
        {
            EndpointBuilder builder => Is(builder, kind),
            ConstantValue { Value: null } => false,
            _ => null,
        }).ToList();
        var matching = value.Where(v => v is not ConstantValue && (v is not EndpointBuilder builder || Is(builder, kind) != false)).ToValues();
        return (matching, value.IsEmpty || answers.Contains(null) ? null : answers.TrueForAll(a => a == true) ? true : answers.TrueForAll(a => a == false) ? false : null);
    }

    // ── What an expression stands for ──

    private Values Evaluate(ExpressionSyntax? expression, WalkFrame frame)
    {
        if (expression is null)
            return Nothing;
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            IsIncomplete |= _code.IsNamedIn(expression);
            return Unknown;
        }

        var value = Read(expression, frame);
        // A builder that got lost on the way is there, and where it was made is not known.
        return value.IsEmpty || value.Any(v => v is EndpointBuilder) || value.All(v => v is ConstantValue { Value: null })
            || frame.Model.GetTypeInfo(expression).Type is not { } type || Kind(type) == BuilderKind.None
                ? value
                : value.Where(v => v is ConstantValue { Value: null }).ToValues().Union(Unseen(type));
    }

    private Values Read(ExpressionSyntax expression, WalkFrame frame)
    {
        var model = frame.Model;
        switch (expression)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return Evaluate(parenthesized.Expression, frame);
            case CheckedExpressionSyntax @checked:
                return Evaluate(@checked.Expression, frame);
            case AwaitExpressionSyntax awaited:
                return Evaluate(awaited.Expression, frame);
            case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.SuppressNullableWarningExpression } sure:
                return Evaluate(sure.Operand, frame);
            case CastExpressionSyntax cast when !model.GetConstantValue(cast).HasValue:
                return OfType(Evaluate(cast.Expression, frame), model.GetTypeInfo(cast.Type).Type).Matching;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.AsExpression, Right: TypeSyntax asked } converted:
                var (matching, isAll) = OfType(Evaluate(converted.Left, frame), model.GetTypeInfo(asked).Type);
                return isAll == true ? matching : matching.Add(ConstantValue.Null);

            case ThisExpressionSyntax or BaseExpressionSyntax:
                return frame.Self;
            case AnonymousFunctionExpressionSyntax lambda:
                return [new PassedFunction(lambda, First: null, frame.Self, frame)];
            case InvocationExpressionSyntax call when !model.GetConstantValue(call).HasValue:
                return Invoke(call, frame);
            case BaseObjectCreationExpressionSyntax creation:
                return Create(creation, frame);
            case TupleExpressionSyntax tuple:
                return [new MadeParts(tuple.Arguments.Select((a, i) => (Name: $"Item{i + 1}", Value: Evaluate(a.Expression, frame))).ToDictionary(p => p.Name, p => p.Value))];
            case AnonymousObjectCreationExpressionSyntax anonymous:
                return [new MadeParts(anonymous.Initializers.Select(i => (model.GetDeclaredSymbol(i)?.Name, Value: Evaluate(i.Expression, frame))).ToDictionary(p => p.Name ?? "", p => p.Value))];
            case BinaryExpressionSyntax calculated when OperatorOf(calculated, model) is { } calculation:
                return Enter(calculation, Nothing, new() { [0] = Evaluate(calculated.Left, frame), [1] = Evaluate(calculated.Right, frame) }, outer: null, model.GetTypeInfo(calculated).Type);
            case AssignmentExpressionSyntax assignment:
                return Assign(assignment, frame);
            case WithExpressionSyntax copy:
                var copied = Evaluate(copy.Expression, frame);
                EvaluateEach(copy.Initializer.Expressions, frame);
                return copied;
            case ThrowExpressionSyntax thrown:
                Evaluate(thrown.Expression, frame);
                return Nothing;
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } counted:
                Store(counted.Operand, Unknown, frame);
                return Unknown;
            case PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } counted:
                Store(counted.Operand, Unknown, frame);
                return Unknown;

            case ConditionalExpressionSyntax conditional:
                return Truth(conditional.Condition, frame) switch
                {
                    true => Evaluate(conditional.WhenTrue, frame),
                    false => Evaluate(conditional.WhenFalse, frame),
                    null => Either([conditional.WhenTrue, conditional.WhenFalse], frame),
                };
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.CoalesceExpression } coalesce:
                return Coalesce(Evaluate(coalesce.Left, frame), () => Evaluate(coalesce.Right, frame));
            case SwitchExpressionSyntax choice:
                return Choose(choice, frame);
            case ConditionalAccessExpressionSyntax access:
                return Access(access, frame);

            case ArrayCreationExpressionSyntax { Initializer: { } elements }:
                return Filled(EvaluateEach(elements.Expressions, frame));
            case ImplicitArrayCreationExpressionSyntax implicitArray:
                return Filled(EvaluateEach(implicitArray.Initializer.Expressions, frame));
            case InitializerExpressionSyntax initializer:
                return EvaluateEach(initializer.Expressions, frame);
            case CollectionExpressionSyntax collection:
                return Filled(EvaluateEach(collection.Elements.Select(e => e switch
                {
                    ExpressionElementSyntax element => element.Expression,
                    SpreadElementSyntax spread => spread.Expression,
                    _ => null,
                }), frame));
            case ElementAccessExpressionSyntax element:
                Visit(element.ArgumentList, frame);
                return Taken(Evaluate(element.Expression, frame), model.GetTypeInfo(element.Expression).Type, model.GetTypeInfo(element).Type);
        }

        if (model.GetConstantValue(expression) is { HasValue: true, Value: var constant })
            return [new ConstantValue(constant)];

        switch (expression)
        {
            case PrefixUnaryExpressionSyntax or BinaryExpressionSyntax or IsPatternExpressionSyntax:
                return Truth(expression, frame) is { } truth ? [new ConstantValue(truth)] : Unknown;
            case IdentifierNameSyntax or GenericNameSyntax:
                return Named(expression, target: null, targetType: null, frame);
            case MemberAccessExpressionSyntax member:
                return Named(member, Evaluate(member.Expression, frame), model.GetTypeInfo(member.Expression).Type, frame);
            case MemberBindingExpressionSyntax binding when frame.Conditional.TryPeek(out var target):
                return Named(binding, target.Value, target.Type, frame);
            default:
                Visit(expression, frame);
                return Unseen(model.GetTypeInfo(expression).Type);
        }

        // One without elements may get some where the walk does not see it.
        static Values Filled(Values elements) => elements.IsEmpty ? Unknown : elements;

        static SyntaxNode? OperatorOf(BinaryExpressionSyntax calculated, SemanticModel model)
            => model.GetSymbolInfo(calculated).Symbol is IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator } own ? BackendSource.Declaration(own) : null;
    }

    private Values EvaluateEach(IEnumerable<ExpressionSyntax?> expressions, WalkFrame frame)
        => expressions.Aggregate(Nothing, (all, e) => Join(all, Evaluate(e, frame)));

    /// <summary>Evaluates the one or the other.</summary>
    private Values Either(IEnumerable<ExpressionSyntax> expressions, WalkFrame frame)
    {
        var value = Nothing;
        Fork(frame, expressions.Select(e => (Func<bool>)(() =>
        {
            value = Join(value, Evaluate(e, frame));
            return true;
        })));
        return value;
    }

    private Values Coalesce(Values left, Func<Values> right) => IsNull(left) switch
    {
        true => right(),
        false => left,
        null => Join(Seen(left.Remove(ConstantValue.Null)), Inside(right)),
    };

    private Values Access(ConditionalAccessExpressionSyntax access, WalkFrame frame)
    {
        var target = Evaluate(access.Expression, frame);
        var isNull = IsNull(target);
        if (isNull == true)
            return target;

        frame.Conditional.Push((target.Remove(ConstantValue.Null), frame.Model.GetTypeInfo(access.Expression).Type));
        var value = isNull == false ? Evaluate(access.WhenNotNull, frame) : Inside(() => Evaluate(access.WhenNotNull, frame));
        frame.Conditional.Pop();
        return isNull == false ? value : value.Add(ConstantValue.Null);
    }

    private Values Choose(SwitchExpressionSyntax choice, WalkFrame frame)
    {
        var chosen = Evaluate(choice.GoverningExpression, frame);
        var arms = new List<ExpressionSyntax>();
        foreach (var arm in choice.Arms)
        {
            var matches = Matches(chosen, arm.Pattern, frame);
            if (arm.WhenClause is { } when)
                matches &= Truth(when.Condition, frame);
            if (matches != false)
                arms.Add(arm.Expression);
            if (matches == true)
                break;
        }
        return arms is [var only] ? Evaluate(only, frame) : Either(arms, frame);
    }

    /// <summary>Walks the expressions below a node for what they do.</summary>
    private void Visit(SyntaxNode node, WalkFrame frame)
    {
        foreach (var child in node.ChildNodes())
        {
            if (child is ExpressionSyntax expression)
                Evaluate(expression, frame);
            else
                Visit(child, frame);
        }
    }

    /// <summary>What an array, a list, a task or an entry of a dictionary gives out: one of what it holds.</summary>
    private Values Taken(Values holder, ITypeSymbol? holderType, ITypeSymbol? type)
    {
        var kind = Kind(type);
        if (IsPlain(type) || (kind == BuilderKind.None && Kind(holderType) != BuilderKind.None))
            return Unknown;
        if (kind == BuilderKind.None)
            return holder.Where(v => v is not ConstantValue).ToValues() is { IsEmpty: false } held ? held : Unknown;
        if (Kind(holderType) != BuilderKind.None)
            return Unseen(type);
        return OfType(holder.Where(v => v is EndpointBuilder).ToValues(), type).Matching is { IsEmpty: false } builders ? builders : Unseen(type);
    }

    private static Values Join(Values left, Values right)
    {
        var all = left.Union(right);
        return all.Count > MaxConstants && all.Count(v => v is ConstantValue) > MaxConstants
            ? all.Where(v => v is not ConstantValue).ToValues().Add(UnknownValue.Instance)
            : all;
    }

    /// <summary>The value without the builders the walk has not seen made: one that is seen now takes their place.</summary>
    private static Values Seen(Values value) => value.Where(v => v is not EndpointBuilder { IsUnseen: true }).ToValues();

    // ── Conditions ──

    /// <summary>What a condition is where it is the same in every run: a constant, also one a call passes for a parameter.</summary>
    private bool? Truth(ExpressionSyntax? condition, WalkFrame frame)
    {
        switch (condition)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                return Truth(parenthesized.Expression, frame);
            case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalNotExpression } not:
                return !Truth(not.Operand, frame);
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalAndExpression } and:
                return Truth(and.Left, frame) switch
                {
                    false => false,
                    true => Truth(and.Right, frame),
                    null => Inside(() => Truth(and.Right, frame)) == false ? false : null,
                };
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.LogicalOrExpression } or:
                return Truth(or.Left, frame) switch
                {
                    true => true,
                    false => Truth(or.Right, frame),
                    null => Inside(() => Truth(or.Right, frame)) == true ? true : null,
                };
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.EqualsExpression or (int)SyntaxKind.NotEqualsExpression } compared:
                var equal = AreEqual(Evaluate(compared.Left, frame), Evaluate(compared.Right, frame));
                return compared.IsKind(SyntaxKind.EqualsExpression) ? equal : !equal;
            case BinaryExpressionSyntax { RawKind: (int)SyntaxKind.IsExpression, Right: TypeSyntax asked } tested:
                return OfType(Evaluate(tested.Left, frame), frame.Model.GetTypeInfo(asked).Type).All;
            case IsPatternExpressionSyntax tested:
                return Matches(Evaluate(tested.Expression, frame), tested.Pattern, frame);
            case BinaryExpressionSyntax { RawKind: not (int)SyntaxKind.CoalesceExpression and not (int)SyntaxKind.AsExpression } or PrefixUnaryExpressionSyntax:
                Visit(condition, frame);
                return frame.Model.GetConstantValue(condition) is { HasValue: true, Value: bool constant } ? constant : null;
            default:
                return Only(Evaluate(condition, frame))?.Value as bool?;
        }
    }

    /// <summary>Whether a value matches a pattern, where it is the same in every run; the variables of the pattern are declared.</summary>
    private bool? Matches(Values value, PatternSyntax pattern, WalkFrame frame)
    {
        var model = frame.Model;
        switch (pattern)
        {
            case DiscardPatternSyntax:
                return true;
            case ParenthesizedPatternSyntax parenthesized:
                return Matches(value, parenthesized.Pattern, frame);
            case UnaryPatternSyntax not:
                return !Matches(value, not.Pattern, frame);
            case BinaryPatternSyntax both:
                var (left, right) = (Matches(value, both.Left, frame), Matches(value, both.Right, frame));
                return both.IsKind(SyntaxKind.AndPattern) ? left & right : left | right;
            case ConstantPatternSyntax constant:
                // `is Something` without a constant of that name is a type.
                return model.GetSymbolInfo(constant.Expression).Symbol is ITypeSymbol named ? OfType(value, named).All : AreEqual(value, Evaluate(constant.Expression, frame));
            case TypePatternSyntax typed:
                return OfType(value, model.GetTypeInfo(typed.Type).Type).All;
            case VarPatternSyntax any:
                Name(any.Designation, value, frame);
                return true;
            case DeclarationPatternSyntax declared:
                var (matching, isAll) = OfType(value, model.GetTypeInfo(declared.Type).Type);
                Name(declared.Designation, matching, frame);
                return isAll ?? (Kind(model.GetTypeInfo(declared.Type).Type) == BuilderKind.None ? null : isAll);
            case RecursivePatternSyntax { PropertyPatternClause: null or { Subpatterns.Count: 0 }, PositionalPatternClause: null } notNull:
                var (present, isPresent) = notNull.Type is { } type ? OfType(value, model.GetTypeInfo(type).Type) : (value.Remove(ConstantValue.Null), !IsNull(value));
                if (notNull.Designation is { } name)
                    Name(name, present, frame);
                return isPresent;
            default:
                // What the variables in it stand for is not followed.
                foreach (var variable in pattern.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
                    Name(variable, null, frame);
                return null;
        }
    }

    /// <summary>Declares the variables of a pattern, a deconstruction or an <c>out var</c>.</summary>
    /// <param name="designation">The variables.</param>
    /// <param name="value">What a single one holds; null where that is not known.</param>
    /// <param name="frame">The method.</param>
    private void Name(VariableDesignationSyntax designation, Values? value, WalkFrame frame)
    {
        if (designation is SingleVariableDesignationSyntax single)
        {
            var type = (frame.Model.GetDeclaredSymbol(single) as ILocalSymbol)?.Type;
            frame.Declare(single.Identifier.ValueText, value is null || (value.IsEmpty && Kind(type) != BuilderKind.None) ? Unseen(type) : value);
            return;
        }
        foreach (var variable in designation.DescendantNodes().OfType<SingleVariableDesignationSyntax>())
            Name(variable, null, frame);
    }

    /// <summary>Whether two values are equal, where it is the same in every run: two constants, or null and something that is there.</summary>
    private static bool? AreEqual(Values left, Values right)
    {
        if (Only(left) is { } one && Only(right) is { } other)
            return one.Value is null || other.Value is null || one.Value.GetType() == other.Value.GetType() ? one == other : null;
        return Only(right) is { Value: null } ? IsNull(left) : Only(left) is { Value: null } ? IsNull(right) : null;
    }

    private static bool? IsNull(Values value)
        => value.IsEmpty ? null
            : value.All(v => v is ConstantValue { Value: null }) ? true
            : value.Any(v => v is ConstantValue { Value: null } or UnknownValue or EndpointBuilder { IsUnseen: true, IsGiven: false }) ? null
            : false;

    /// <summary>The constant a value is in every run, or null.</summary>
    private static ConstantValue? Only(Values value) => value.Count == 1 ? value.First() as ConstantValue : null;

    // ── Names ──

    private Values Named(ExpressionSyntax expression, Values? target, ITypeSymbol? targetType, WalkFrame frame)
    {
        var info = frame.Model.GetSymbolInfo(expression);
        var type = frame.Model.GetTypeInfo(expression).Type;
        switch (info.Symbol ?? info.CandidateSymbols.FirstOrDefault())
        {
            // T.Map(app): what the call of the generic method has for T.
            case ITypeParameterSymbol parameter when frame.TypeFor(parameter) is INamedTypeSymbol named:
                return [new MadeInstance(named, IsSeen: false)];
            case INamespaceOrTypeSymbol:
                return Nothing;
            case IFieldSymbol or IPropertySymbol when target is not null && Part(target, NameOfPart(info.Symbol)) is { } part:
                return part;
            case { } member when IsMember(member):
                return Member(member, type, target, targetType, frame);
            case (ILocalSymbol or IParameterSymbol) and { } variable:
                return Variable(variable.Name, type, frame);
            case IMethodSymbol method when BackendSource.Declaration(method) is not null:
                return Targets(method, target ?? frame.Self, IsBase(expression))
                    .Select(t => (object)new PassedFunction(BackendSource.Declaration(t.Own)!, method.ReducedFrom is null ? null : target, t.Self, Around(BackendSource.Declaration(t.Own)!, frame)))
                    .ToValues();
            default:
                return Unseen(type);
        }
    }

    /// <summary>What a part of a tuple or of an object of an anonymous type holds; null where the value is none.</summary>
    private static Values? Part(Values value, string? name)
    {
        var parts = value.OfType<MadeParts>().ToList();
        if (parts.Count == 0)
            return null;
        var held = parts.Aggregate(Nothing, (all, p) => Join(all, name is null ? Unknown : p.Parts.GetValueOrDefault(name, Unknown)));
        return value.Contains(UnknownValue.Instance) ? held.Add(UnknownValue.Instance) : held;
    }

    private static string? NameOfPart(ISymbol? member) => member is IFieldSymbol { CorrespondingTupleField: { } field } ? field.Name : member?.Name;

    private Values Variable(string name, ITypeSymbol? type, WalkFrame frame)
    {
        var holder = frame.Holding(name) ?? frame;
        var value = holder.Variables.GetValueOrDefault(name, Nothing);
        // What is done with a builder from here on is done with the same object.
        if (value.IsEmpty || (Kind(type) != BuilderKind.None && !value.Any(v => v is EndpointBuilder) && IsNull(value) != true))
            value = holder.Declare(name, value.Where(v => v is ConstantValue { Value: null }).ToValues().Union(Unseen(type)));
        // A lambda that writes it may run at any time.
        return IsPlain(type) && WrittenWithin(holder.Code).Contains(name) ? value.Add(UnknownValue.Instance) : value;
    }

    /// <summary>A field, a property, or a parameter of a primary constructor, which the methods of the class can read.</summary>
    private static bool IsMember(ISymbol symbol)
        => symbol is IFieldSymbol or IPropertySymbol or IEventSymbol
           || (symbol is IParameterSymbol && symbol.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is ParameterSyntax { Parent.Parent: TypeDeclarationSyntax and not ExtensionBlockDeclarationSyntax });

    private Values Member(ISymbol member, ITypeSymbol? type, Values? target, ITypeSymbol? targetType, WalkFrame frame)
    {
        if (BackendSource.Declaration(member) is null)
        {
            return target is null ? Unseen(type)
                : Only(target) == ConstantValue.EmptyArray && member.Name is "Length" or "Count" ? [new ConstantValue(0)]
                : Taken(target, targetType, type);
        }
        if (member is not IPropertySymbol property)
            return Stored(member, type, target ?? frame.Self);

        var value = Nothing;
        foreach (var (own, self) in Targets(property, target ?? frame.Self, isBase: false))
        {
            value = Join(value, own is IPropertySymbol { GetMethod: { } getter } && AccessorOf(getter) is { } code
                ? Enter(code, self, [], outer: null, type, extended: code.FirstAncestorOrSelf<ExtensionBlockDeclarationSyntax>() is null ? null : target)
                : Stored(own, type, self));
        }
        return value.IsEmpty ? Unseen(type) : value;
    }

    /// <summary>The code of a property's getter or setter; null for an automatic one.</summary>
    private static SyntaxNode? AccessorOf(IMethodSymbol accessor) => BackendSource.Declaration(accessor) switch
    {
        ArrowExpressionClauseSyntax arrow => arrow,
        AccessorDeclarationSyntax declaration when declaration.Body is not null || declaration.ExpressionBody is not null => declaration,
        _ => null,
    };

    /// <summary>What a field, an automatic property or a parameter of a primary constructor holds.</summary>
    private Values Stored(ISymbol member, ITypeSymbol? type, Values self)
    {
        var declaration = BackendSource.Declaration(member)!;
        if (member.IsStatic)
            Prepare(member.ContainingType);
        if (!_initialized.Contains(declaration))
            Initialize(member, declaration);
        var held = _members.GetValueOrDefault(declaration, Nothing);
        if (IsPlain(type))
            return held.IsEmpty || !IsSettled(member, self) ? held.Add(UnknownValue.Instance) : held;

        if (Kind(type) != BuilderKind.None)
        {
            // `= null!` says that something else sets it.
            if (!held.Any(v => v is EndpointBuilder))
                held = _members[declaration] = Unseen(type);
            return held;
        }
        return held.IsEmpty || (IsSetLater(member) && type is { TypeKind: not TypeKind.Delegate }) ? held.Add(UnknownValue.Instance) : held;
    }

    /// <summary>Whether all that is written into a member has been seen: then it is the same in every run if what is written is.</summary>
    private bool IsSettled(ISymbol member, Values self)
    {
        if (IsSetLater(member) || (!member.IsStatic && member is IFieldSymbol { IsReadOnly: false } or IPropertySymbol { SetMethod: not null } && _exposed.Contains(member.ContainingType)))
            return false;
        var isGiven = member is IParameterSymbol or IPropertySymbol { SetMethod.IsInitOnly: true };
        return (!isGiven && !WrittenTo(member).InConstructors.Contains(member.Name))
            || (!member.IsStatic && !self.IsEmpty && self.All(s => s is MadeInstance { IsSeen: true }));
    }

    /// <summary>Whether a member can be written after its object is made.</summary>
    private bool IsSetLater(ISymbol member) => member switch
    {
        IFieldSymbol { IsConst: true } or IFieldSymbol { IsReadOnly: true } or IPropertySymbol { SetMethod: null or { IsInitOnly: true } } => false,
        IFieldSymbol { DeclaredAccessibility: Accessibility.Private } or IPropertySymbol { SetMethod.DeclaredAccessibility: Accessibility.Private } or IParameterSymbol
            => WrittenTo(member).Later.Contains(member.Name),
        _ => true,
    };

    /// <summary>Walks the static constructor of a class, once, before something of the class is used.</summary>
    private void Prepare(INamedTypeSymbol? type)
    {
        if (type?.StaticConstructors.FirstOrDefault() is { } constructor
            && BackendSource.Declaration(constructor) is ConstructorDeclarationSyntax declaration && _code.Contains(declaration) && _initialized.Add(declaration))
        {
            Enter(declaration, Nothing, [], outer: null, returns: null, always: true);
        }
    }

    private void Initialize(ISymbol member, SyntaxNode declaration)
    {
        _initialized.Add(declaration);
        var type = (member as IFieldSymbol)?.Type ?? (member as IPropertySymbol)?.Type;
        var initializer = declaration switch
        {
            VariableDeclaratorSyntax field => field.Initializer?.Value,
            PropertyDeclarationSyntax property => property.Initializer?.Value,
            _ => null,
        };
        if (initializer is not null && _source.ModelOf(initializer) is { } model)
            Hold(member, declaration, IsPlain(type) || _code.Contains(declaration) ? Evaluate(initializer, new WalkFrame(initializer, model, outer: null, Unknown)) : Unknown);
        else if (declaration is not ParameterSyntax && IsPlain(type))
            Hold(member, declaration, type!.SpecialType == SpecialType.System_Boolean ? [new ConstantValue(false)] : type.IsReferenceType ? [ConstantValue.Null] : Unknown);
    }

    /// <summary>Writes into a member, next to what it holds: the walk does not tell the instances of a class apart.</summary>
    private void Hold(ISymbol member, SyntaxNode declaration, Values value)
    {
        if (Carries(value))
        {
            if (declaration.FirstAncestorOrSelf<TypeDeclarationSyntax>() is { } keeper)
                _keepers.Add(keeper);
        }
        else if (value.All(v => v is ConstantValue or UnknownValue) && IsSetLater(member))
        {
            return; // It counts as unknown in any case.
        }
        var held = _members.GetValueOrDefault(declaration, Nothing);
        var all = Join(value.Any(v => v is EndpointBuilder { IsUnseen: false }) ? Seen(held) : held, value);
        if (ReferenceEquals(all, held))
            return;
        _members[declaration] = all;
        _changes++;
    }

    /// <summary>Whether a value can lead to an endpoint builder: a method it is passed to is then entered, whatever it names.</summary>
    private bool Carries(Values value) => value.Any(v => v switch
    {
        EndpointBuilder => true,
        PassedFunction function => _code.Contains(function.Declaration) || (function.First is { } first && Carries(first)),
        MadeInstance made => BackendSource.BasesOf(made.Type).Any(t => t.DeclaringSyntaxReferences.Any(r => _keepers.Contains(r.GetSyntax()))),
        MadeParts made => made.Parts.Values.Any(Carries),
        _ => false,
    });

    // ── What is not followed ──

    /// <summary>Notes the functions that code which is not followed has from now on.</summary>
    private void HandOut(Values value)
    {
        foreach (var function in value.OfType<PassedFunction>().Where(f => _code.Contains(f.Declaration)))
            _handedOut.TryAdd(function.Declaration, function);
    }

    /// <summary>Notes the builders that are given to code which is not followed.</summary>
    private void Escape(Values value)
    {
        foreach (var held in value)
        {
            if (held is EndpointBuilder builder)
                _escaped.Add(builder);
            else if (held is MadeParts made)
                made.Parts.Values.ToList().ForEach(Escape);
        }
    }

    // ── What is written ──

    private Values Assign(AssignmentExpressionSyntax assignment, WalkFrame frame)
    {
        Values value;
        if (assignment.IsKind(SyntaxKind.SimpleAssignmentExpression))
        {
            value = Evaluate(assignment.Right, frame);
        }
        else
        {
            var left = Evaluate(assignment.Left, frame);
            value = assignment.IsKind(SyntaxKind.CoalesceAssignmentExpression)
                ? Coalesce(left, () => Evaluate(assignment.Right, frame))
                // `map += g => …` adds a function; `secured |= …` is anything.
                : Join(left, Evaluate(assignment.Right, frame)).Where(v => v is PassedFunction).ToValues() is { IsEmpty: false } functions ? functions : Unknown;
        }
        Store(assignment.Left, value, frame);
        return value;
    }

    private void Store(ExpressionSyntax target, Values value, WalkFrame frame)
    {
        switch (target)
        {
            case ParenthesizedExpressionSyntax parenthesized:
                Store(parenthesized.Expression, value, frame);
                return;
            case ElementAccessExpressionSyntax element:
                Visit(element.ArgumentList, frame);
                Put(element.Expression, value, frame);
                return;
            case TupleExpressionSyntax or DeclarationExpressionSyntax:
                Deconstruct(target, value, frame);
                return;
        }

        switch (frame.Model.GetSymbolInfo(target).Symbol)
        {
            case IPropertySymbol { SetMethod: { } setter } property when AccessorOf(setter) is not null || BackendSource.IsVirtual(property):
                var owner = target is MemberAccessExpressionSyntax { Expression: var written } ? Evaluate(written, frame)
                    : target.Parent is AssignmentExpressionSyntax { Parent: InitializerExpressionSyntax } ? Unknown : frame.Self;
                foreach (var (own, self) in Targets(property, owner, isBase: false))
                {
                    if (own is IPropertySymbol { SetMethod: { } set } && AccessorOf(set) is { } code)
                        Enter(code, self, new() { [0] = value }, outer: null, returns: null);
                    else if (BackendSource.Declaration(own) is { } automatic)
                        Hold(own, automatic, value);
                }
                break;
            case { } member when IsMember(member):
                if (BackendSource.Declaration(member) is { } declaration)
                    Hold(member, declaration, value);
                else
                    HandOut(value);
                break;
            case (ILocalSymbol or IParameterSymbol) and { } variable:
                Write(variable.Name, value, frame);
                break;
        }
    }

    /// <summary>A lambda writes next to what the variable of the method around it holds: whether and when it runs is not known.</summary>
    private static void Write(string variable, Values value, WalkFrame frame)
    {
        var holder = frame.Holding(variable) ?? frame;
        holder.Declare(variable, holder == frame ? value : Join(holder.Variables[variable], value));
        holder.Written[variable] = Join(holder.Written.GetValueOrDefault(variable, Nothing), value);
    }

    /// <summary>Puts something into an array, a list or a dictionary: a variable or a member that holds one.</summary>
    private void Put(ExpressionSyntax target, Values value, WalkFrame frame)
    {
        value = Carried(value);
        if (value.IsEmpty || target is not (IdentifierNameSyntax or MemberAccessExpressionSyntax))
            return;
        switch (frame.Model.GetSymbolInfo(target).Symbol)
        {
            case { } member when IsMember(member):
                if (BackendSource.Declaration(member) is { } declaration)
                    Hold(member, declaration, value);
                break;
            case (ILocalSymbol or IParameterSymbol) and { } variable when frame.Holding(variable.Name) is { } holder:
                holder.Declare(variable.Name, Join(holder.Variables[variable.Name], value));
                holder.Filled[variable.Name] = Join(holder.Filled.GetValueOrDefault(variable.Name, Nothing), value);
                break;
        }
    }

    /// <summary>Writes a tuple into the variables of a deconstruction, or what an <c>out</c> argument gets into its variable.</summary>
    /// <param name="target">What is written: an expression, or the variables that are declared with it.</param>
    /// <param name="value">What is written into it; null where that is not known.</param>
    /// <param name="frame">The method.</param>
    /// <param name="holder">What it is taken from where the value is not known, as in <c>groups.TryGetValue("api", out var api)</c>.</param>
    private void Deconstruct(SyntaxNode target, Values? value, WalkFrame frame, (Values Value, ITypeSymbol? Type)? holder = null)
    {
        switch (target)
        {
            case DeclarationExpressionSyntax declared:
                Deconstruct(declared.Designation, value, frame, holder);
                break;
            case ParenthesizedVariableDesignationSyntax several:
                Each(several.Variables);
                break;
            case TupleExpressionSyntax tuple:
                Each(tuple.Arguments.Select(a => a.Expression));
                break;
            case SingleVariableDesignationSyntax single:
                Name(single, value ?? Anything((frame.Model.GetDeclaredSymbol(single) as ILocalSymbol)?.Type), frame);
                break;
            case ExpressionSyntax written:
                Store(written, value ?? Anything(frame.Model.GetTypeInfo(written).Type), frame);
                break;
        }

        void Each(IEnumerable<SyntaxNode> parts)
        {
            foreach (var (part, position) in parts.Select((p, i) => (p, i + 1)))
                Deconstruct(part, value is null ? null : Part(value, $"Item{position}"), frame, holder);
        }

        Values Anything(ITypeSymbol? type) => holder is { } from ? Taken(from.Value, from.Type, type) : Unseen(type);
    }

    /// <summary>The variables and members an expression writes when it is assigned to.</summary>
    private static IEnumerable<SimpleNameSyntax> NamesIn(ExpressionSyntax target) => target switch
    {
        ParenthesizedExpressionSyntax parenthesized => NamesIn(parenthesized.Expression),
        SimpleNameSyntax name => [name],
        MemberAccessExpressionSyntax member => [member.Name],
        TupleExpressionSyntax tuple => tuple.Arguments.SelectMany(a => NamesIn(a.Expression)),
        _ => [],
    };

    /// <summary>The names that are written somewhere in the code.</summary>
    private static IEnumerable<SimpleNameSyntax> WrittenIn(SyntaxNode code) => code.DescendantNodesAndSelf().SelectMany(node => node switch
    {
        AssignmentExpressionSyntax assignment => NamesIn(assignment.Left),
        PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression } counted => NamesIn(counted.Operand),
        PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } counted => NamesIn(counted.Operand),
        ArgumentSyntax { RefKindKeyword.RawKind: (int)SyntaxKind.OutKeyword or (int)SyntaxKind.RefKeyword } argument => NamesIn(argument.Expression),
        _ => [],
    });

    /// <summary>The names the lambdas and local functions in a method write.</summary>
    private HashSet<string> WrittenWithin(SyntaxNode code)
    {
        if (!_writtenWithin.TryGetValue(code, out var names))
        {
            IEnumerable<SyntaxNode> parts = code is CompilationUnitSyntax unit ? unit.Members.OfType<GlobalStatementSyntax>() : [code];
            _writtenWithin[code] = names = parts
                .SelectMany(p => p.DescendantNodes())
                .Where(n => n is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                .SelectMany(WrittenIn)
                .Select(n => n.Identifier.ValueText)
                .ToHashSet(StringComparer.Ordinal);
        }
        return names;
    }

    /// <summary>The names the type of a member writes, in its constructors and elsewhere.</summary>
    private (HashSet<string> InConstructors, HashSet<string> Later) WrittenTo(ISymbol member)
    {
        var type = member.ContainingType;
        if (type?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not { } key)
            return ([], []);
        if (!_written.TryGetValue(key, out var written))
        {
            _written[key] = written = ([], []);
            foreach (var name in type.DeclaringSyntaxReferences.SelectMany(r => WrittenIn(r.GetSyntax())))
            {
                var around = name.Ancestors().FirstOrDefault(a => a is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or BaseMethodDeclarationSyntax or AccessorDeclarationSyntax);
                (around is ConstructorDeclarationSyntax ? written.InConstructors : written.Later).Add(name.Identifier.ValueText);
            }
        }
        return written;
    }

    // ── Calls ──

    private Values Invoke(InvocationExpressionSyntax call, WalkFrame frame)
    {
        var method = frame.Model.GetSymbolInfo(call).Symbol as IMethodSymbol;
        var isDelegate = method?.MethodKind == MethodKind.DelegateInvoke;
        var functions = isDelegate && NameOf(call) != "Invoke" ? Evaluate(call.Expression, frame) : null;
        (Values? target, ITypeSymbol? targetType) = call.Expression switch
        {
            _ when functions is not null => (null, null),
            MemberAccessExpressionSyntax member => (Evaluate(member.Expression, frame), frame.Model.GetTypeInfo(member.Expression).Type),
            MemberBindingExpressionSyntax when frame.Conditional.TryPeek(out var conditional) => conditional,
            _ => (null, null),
        };

        var arguments = call.ArgumentList.Arguments;
        var values = arguments.Select(a => Evaluate(a.Expression, frame)).ToList();
        var result = isDelegate ? CallEach(functions ?? target ?? Nothing, Passed(arguments, values, method!), method!.ReturnType)
            : method is not null && BackendSource.Declaration(method) is not null ? CallSource(call, method, target, arguments, values, frame)
            : CallFramework(call, method, target, targetType, arguments, values, frame);

        if (isDelegate || method is null || BackendSource.Declaration(method) is null)
        {
            foreach (var written in arguments.Where(IsWritten))
                Deconstruct(written.Expression, value: null, frame, target is null || isDelegate ? null : (target, targetType));
        }
        return result;
    }

    private static bool IsWritten(ArgumentSyntax argument) => argument.RefKindKeyword.RawKind is (int)SyntaxKind.OutKeyword or (int)SyntaxKind.RefKeyword;

    private Values CallSource(InvocationExpressionSyntax call, IMethodSymbol method, Values? target, SeparatedSyntaxList<ArgumentSyntax> arguments, List<Values> values, WalkFrame frame)
    {
        var passed = Passed(arguments, values, method, shift: method.ReducedFrom is null ? 0 : 1);
        if (method.ReducedFrom is not null && target is not null)
            passed[0] = target;

        if (method.IsStatic)
            Prepare(method.ContainingType);
        var result = Nothing;
        var back = new Dictionary<int, Values>();
        var typeArguments = method.TypeArguments.IsEmpty ? null : method.TypeParameters.Zip(method.TypeArguments).ToDictionary(p => p.First.Name, p => frame.TypeFor(p.Second)!);
        // A call of a method with [Conditional("DEBUG")] is there in one build and not in another.
        var isConditional = method.GetAttributes().Any(a => a.AttributeClass?.Name == "ConditionalAttribute");
        var targets = Targets(method, target ?? frame.Self, IsBase(call.Expression)).ToList();
        foreach (var (own, self) in targets)
        {
            var declaration = BackendSource.Declaration(own)!;
            Values Run() => declaration.Parent is not ExtensionBlockDeclarationSyntax ? RunMethod(declaration, self)
                // X.Secured(group) of extension(RouteGroupBuilder g) { … Secured() }: the first argument is the receiver.
                : !method.ContainingType.IsExtension && values.Count > 0
                    ? Enter(declaration, Unknown, passed.Where(p => p.Key > 0).ToDictionary(p => p.Key - 1, p => p.Value), outer: null, method.ReturnType, extended: values[0])
                    : Enter(declaration, Unknown, passed, outer: null, method.ReturnType, extended: target);
            result = Join(result, targets.Count == 1 && !isConditional ? Run() : Inside(Run));
        }

        // What it has written for an out parameter, and put into a list it was given.
        for (var i = 0; i < arguments.Count; i++)
        {
            var given = ParameterOf(arguments, i, method) is { } parameter ? back.GetValueOrDefault(parameter.Ordinal + (method.ReducedFrom is null ? 0 : 1)) : null;
            if (IsWritten(arguments[i]))
                Deconstruct(arguments[i].Expression, given, frame);
            else if (given is not null)
                Put(arguments[i].Expression, given, frame);
        }
        if (method.ReducedFrom is not null && back.TryGetValue(0, out var filled) && call.Expression is MemberAccessExpressionSyntax { Expression: var receiver })
            Put(receiver, filled, frame);
        return targets.Count == 0 ? Unseen(method.ReturnType) : result;

        Values RunMethod(SyntaxNode declaration, Values self)
        {
            var given = new Dictionary<int, Values>(passed);
            var returned = Enter(declaration, self, given, Around(declaration, frame), method.ReturnType, typeArguments: typeArguments);
            foreach (var (position, value) in given.Where(g => !ReferenceEquals(g.Value, passed.GetValueOrDefault(g.Key))))
                back[position] = Join(back.GetValueOrDefault(position, Nothing), value);
            return returned;
        }
    }

    private Values CallEach(Values functions, Dictionary<int, Values> passed, ITypeSymbol returns)
    {
        var known = functions.OfType<PassedFunction>().ToList();
        var result = known.Aggregate(Nothing, (all, f) => Join(all, known.Count == 1 ? Call(f, passed, returns) : Inside(() => Call(f, passed, returns))));
        if (known.Count > 0 && !functions.Contains(UnknownValue.Instance))
            return result;
        foreach (var value in passed.Values)
            Escape(value);
        return Join(result, Unseen(returns));
    }

    private Values Call(PassedFunction function, Dictionary<int, Values> passed, ITypeSymbol? returns)
    {
        if (function.First is not null)
        {
            passed = passed.ToDictionary(p => p.Key + 1, p => p.Value);
            passed[0] = function.First;
        }
        return Enter(function.Declaration, function.Self ?? Unknown, passed, function.Outer, returns);
    }

    /// <summary>A call of the framework or of a package, whose code is not read: what is known of it, by name, and what its types say.</summary>
    private Values CallFramework(
        InvocationExpressionSyntax call, IMethodSymbol? method, Values? target, ITypeSymbol? targetType, SeparatedSyntaxList<ArgumentSyntax> arguments, List<Values> values, WalkFrame frame)
    {
        // RoutingExtensions.MapGroup(app, "…"), an extension method called by its class.
        var targetExpression = (call.Expression as MemberAccessExpressionSyntax)?.Expression;
        var others = values;
        if (method is { IsExtensionMethod: true, ReducedFrom: null } && values.Count > 0)
        {
            targetExpression = arguments[0].Expression;
            (target, targetType) = (values[0], frame.Model.GetTypeInfo(targetExpression).Type);
            others = values.Skip(1).ToList();
        }
        target ??= Nothing;
        var builders = target.OfType<EndpointBuilder>().ToList();

        switch (NameOf(call))
        {
            case var _ when MapsControllers(call):
                Reached.Add(call);
                if (IsNull(target) == true)
                    return Nothing; // Not at all.
                var controllers = new EndpointBuilder(BuilderKind.Convention, builders, _branch);
                Controllers.Add(controllers);
                // A conventional route maps the controllers as well, and its conventions are those of the actions without a route of their own.
                return NameOf(call) == "MapControllers" ? [controllers] : [new EndpointBuilder(BuilderKind.Convention, builders, _branch)];
            case "MapGroup":
                return [new EndpointBuilder(BuilderKind.Group, builders, _branch)];
            case "RequireAuthorization":
                var convention = new ControllerConvention(
                    call,
                    NamesPolicies: others.Count > 0 && others.TrueForAll(v => !v.IsEmpty && v.All(n => n is ConstantValue { Value: string })),
                    NamesNone: others.Count > 0 && others.TrueForAll(v => Only(v) == ConstantValue.EmptyArray));
                foreach (var builder in builders.Where(b => b.Kind != BuilderKind.Application))
                {
                    builder.Conventions.Add(convention);
                    GroupRequiresAuthorization |= builder.Kind == BuilderKind.Group;
                    if (builder is not { IsUnseen: true, IsOfOthers: false })
                        continue;
                    _isGivenSecured |= builder.IsGiven;
                    UnseenGroupRequiresAuthorization |= !builder.IsGiven && builder.Kind == BuilderKind.Group;
                    UnseenConventionRequiresAuthorization |= !builder.IsGiven && builder.Kind == BuilderKind.Convention;
                }
                return target;
            case "AllowAnonymous":
                // Under a condition of its own, or on one of several, it says nothing for the other case.
                if (target.Remove(ConstantValue.Null) is { Count: 1 } single && single.First() is EndpointBuilder { IsUnseen: false, Kind: not BuilderKind.Application } only && _branch.Covers(only.Branch))
                    only.AllowsAnonymous = true;
                return target;
            case "GetAwaiter" or "GetResult" or "ConfigureAwait" or "AsTask":
                return target;
        }

        for (var i = 0; i < arguments.Count; i++)
        {
            var parameter = method is null ? null : ParameterOf(arguments, i, method)?.Type;
            if (Kind(parameter) == BuilderKind.None)
                Escape(values[i]);
            if (parameter?.SpecialType == SpecialType.System_Object)
                _exposed.UnionWith(values[i].OfType<MadeInstance>().SelectMany(m => BackendSource.BasesOf(m.Type)));
        }

        var isHolder = Kind(targetType) == BuilderKind.None;
        var given = CallGiven(method, arguments, values, isHolder ? target.Union(Carried(others)) : target, isHolder);
        if (method is null)
            return target;

        // groups.Add(api), groups.TryAdd("api", api), groups.Push(api)
        if (isHolder && !method.IsStatic && method.ReducedFrom is null && method.ReturnType.SpecialType is SpecialType.System_Void or SpecialType.System_Boolean && targetExpression is not null)
            Put(targetExpression, Carried(others), frame);

        if (SymbolEqualityComparer.Default.Equals(method.ReturnType, targetType))
            return isHolder ? Join(target, Carried(others)) : target; // A convention: WithTags(…) returns what it is called on.
        if (!isHolder && builders.Count > 0 && Kind(method.ReturnType) is BuilderKind.Group or BuilderKind.Endpoints or BuilderKind.Convention)
            return [new EndpointBuilder(Kind(method.ReturnType), builders, _branch)];
        if (!isHolder)
            return Kind(method.ReturnType) == BuilderKind.None && !given.IsEmpty ? given : Unseen(method.ReturnType);

        // What a method of a list, a task or a package gives out is what went in.
        var held = Join(Join(target, Carried(others)), given);
        return Kind(method.ReturnType) is BuilderKind.Group or BuilderKind.Endpoints or BuilderKind.Convention && target.IsEmpty && OfType(Carried(held), method.ReturnType).Matching.IsEmpty
            && held.OfType<EndpointBuilder>().ToList() is { Count: > 0 } madeOn
                ? [new EndpointBuilder(Kind(method.ReturnType), madeOn, _branch)]
                : Taken(held, holderType: null, method.ReturnType);
    }

    private static Values Carried(IEnumerable<object> values) => values.Where(v => v is EndpointBuilder or PassedFunction or MadeInstance or MadeParts).ToValues();

    private static Values Carried(List<Values> values) => Carried(values.SelectMany(v => v));

    /// <summary>
    /// Calls the lambdas a method of the framework or a package is given, with what it has: that of
    /// <c>UseEndpoints(…)</c> gets the application, that of <c>groups.ForEach(…)</c> the groups.
    /// </summary>
    /// <param name="method">The method; null where it is not known.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="values">What they stand for.</param>
    /// <param name="held">What it has.</param>
    /// <param name="isHolder">It has it in a list or an object, and may call them for each. A builder gives out itself and nothing else: the parameters of a handler are not the group it is mapped on.</param>
    /// <returns>What they return.</returns>
    private Values CallGiven(IMethodSymbol? method, SeparatedSyntaxList<ArgumentSyntax> arguments, List<Values> values, Values held, bool isHolder)
    {
        var result = Nothing;
        for (var i = 0; i < arguments.Count; i++)
        {
            // groups.Add(g => …), Task.FromResult(g => …): kept as it is, and not called.
            if (method is not null && ParameterOf(arguments, i, method)?.OriginalDefinition.Type is ITypeParameterSymbol)
            {
                HandOut(values[i]);
                continue;
            }
            foreach (var function in values[i].OfType<PassedFunction>())
            {
                var passed = new Dictionary<int, Values>();
                var parameters = ParametersOf(function.Declaration);
                for (var p = function.First is null ? 0 : 1; p < parameters.Count; p++)
                {
                    if (TypeOf(parameters[p]) is not { } type || IsPlain(type))
                        continue;
                    var matching = Kind(type) != BuilderKind.None
                        ? OfType(held.Where(v => v is EndpointBuilder).ToValues(), type).Matching
                        : held.Where(v => v is not (ConstantValue or UnknownValue or EndpointBuilder { Kind: BuilderKind.Application }) && (isHolder || v is not EndpointBuilder)).ToValues();
                    if (!matching.IsEmpty)
                        passed[function.First is null ? p : p - 1] = matching;
                }
                result = Join(result, Carried(Inside(() => Call(function, passed, returns: null), repeats: isHolder)));
            }
        }
        return result;
    }

    private ITypeSymbol? TypeOf(ParameterSyntax parameter) => (_source.ModelOf(parameter)?.GetDeclaredSymbol(parameter))?.Type;

    private Values Create(BaseObjectCreationExpressionSyntax creation, WalkFrame frame)
    {
        var arguments = creation.ArgumentList?.Arguments ?? [];
        var values = arguments.Select(a => Evaluate(a.Expression, frame)).ToList();
        var type = frame.TypeFor(frame.Model.GetTypeInfo(creation).Type);
        if (type is { TypeKind: TypeKind.Delegate } && values.Count == 1)
            return values[0]; // new Action<RouteGroupBuilder>(Map)

        var constructor = frame.Model.GetSymbolInfo(creation).Symbol as IMethodSymbol;
        IEnumerable<ExpressionSyntax> initializers = creation.Initializer?.Expressions ?? [];
        if (type is not INamedTypeSymbol { DeclaringSyntaxReferences.IsEmpty: false } own)
        {
            return initializers.Aggregate(Join(Carried(values), CallGiven(constructor, arguments, values, Carried(values), isHolder: false)), (all, e) => Join(all, Carried(Evaluate(e, frame))))
                .Add(UnknownValue.Instance);
        }

        // Of an object that has nothing to do with the endpoints, such as the rows of seed data, only its type is known.
        var made = new MadeInstance(own, IsSeen: true);
        var held = Nothing;
        var isMade = own.DeclaringSyntaxReferences.Any(r => _code.Contains(r.GetSyntax())) || values.Exists(Carries);
        if (isMade)
            Make();
        foreach (var element in initializers)
        {
            var value = Evaluate(element, frame);
            if (element is AssignmentExpressionSyntax)
                continue;
            // new Modules { new ApiModule() } calls Add.
            held = Join(held, Carried(value));
            if (frame.Model.GetCollectionInitializerSymbolInfo(element).Symbol is IMethodSymbol { ReducedFrom: null } add && BackendSource.Declaration(add) is { } adding)
                Enter(adding, [made], new() { [0] = value }, outer: null, returns: null);
        }
        if (!isMade && !Carries([made]))
            return held.Add(new MadeInstance(own, IsSeen: false));
        if (!isMade)
            Make();
        return held.Add(made);

        void Make()
        {
            if ((constructor ?? own.InstanceConstructors.FirstOrDefault(c => c.Parameters.IsEmpty)) is { } called)
                Construct(called, Passed(arguments, values, called), [made]);
        }
    }

    private void Construct(IMethodSymbol constructor, Dictionary<int, Values> passed, Values self)
    {
        var type = constructor.ContainingType;
        Prepare(type);
        switch (BackendSource.Declaration(constructor))
        {
            case ConstructorDeclarationSyntax declaration:
                if (declaration.Initializer is not { RawKind: (int)SyntaxKind.ThisConstructorInitializer })
                    InitializeAll(type);
                if (declaration.Initializer is null)
                    ConstructBase(type, self);
                Enter(declaration, self, passed, outer: null, returns: null, always: true);
                break;
            case TypeDeclarationSyntax { ParameterList.Parameters: var parameters } primary when _source.ModelOf(primary) is { } model:
                foreach (var (position, value) in passed.Where(p => p.Key < parameters.Count))
                    Keep(parameters[position], value, model);
                for (var i = 0; i < parameters.Count; i++)
                {
                    if (!passed.ContainsKey(i) && parameters[i].Default is { } byDefault)
                        Keep(parameters[i], Evaluate(byDefault.Value, new WalkFrame(primary, model, outer: null, Unknown)), model);
                }
                InitializeAll(type);
                if (primary.BaseList?.Types.OfType<PrimaryConstructorBaseTypeSyntax>().FirstOrDefault() is { } inherited)
                    ConstructWith(model.GetSymbolInfo(inherited).Symbol, inherited.ArgumentList, new WalkFrame(primary, model, outer: null, self));
                else
                    ConstructBase(type, self);
                break;
            case null when !type.DeclaringSyntaxReferences.IsEmpty:
                InitializeAll(type);
                ConstructBase(type, self);
                break;
        }

        void Keep(ParameterSyntax parameter, Values value, SemanticModel model)
        {
            _initialized.Add(parameter);
            if (model.GetDeclaredSymbol(parameter) is { } symbol)
                Hold(symbol, parameter, value);
        }
    }

    private void InitializeAll(INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers().Where(m => m is IFieldSymbol { IsConst: false, IsStatic: false, AssociatedSymbol: null } or IPropertySymbol { IsStatic: false }))
        {
            if (BackendSource.Declaration(member) is { } declaration and (VariableDeclaratorSyntax or PropertyDeclarationSyntax { ExpressionBody: null }))
                Initialize(member, declaration);
        }
    }

    /// <summary>The constructor of a base class that is called without being named.</summary>
    private void ConstructBase(INamedTypeSymbol type, Values self)
    {
        if (type.BaseType is { DeclaringSyntaxReferences.IsEmpty: false } inherited && inherited.InstanceConstructors.FirstOrDefault(c => c.Parameters.All(p => p.IsOptional || p.IsParams)) is { } constructor)
            Construct(constructor, [], self);
    }

    private void ConstructWith(ISymbol? constructor, ArgumentListSyntax arguments, WalkFrame frame)
    {
        var values = arguments.Arguments.Select(a => Evaluate(a.Expression, frame)).ToList();
        if (constructor is IMethodSymbol method)
            Construct(method, Passed(arguments.Arguments, values, method), frame.Self);
    }

    /// <summary>What a call passes for each parameter, by position; several arguments for a <c>params</c> one are its elements.</summary>
    private static Dictionary<int, Values> Passed(SeparatedSyntaxList<ArgumentSyntax> arguments, List<Values> values, IMethodSymbol method, int shift = 0)
    {
        var passed = new Dictionary<int, Values>();
        for (var i = 0; i < arguments.Count; i++)
        {
            if (ParameterOf(arguments, i, method) is { } parameter)
                passed[parameter.Ordinal + shift] = Join(passed.GetValueOrDefault(parameter.Ordinal + shift, Nothing), values[i]);
        }
        return passed;
    }

    private static IParameterSymbol? ParameterOf(SeparatedSyntaxList<ArgumentSyntax> arguments, int position, IMethodSymbol method)
        => arguments[position].NameColon is { Name.Identifier.ValueText: var name }
            ? method.Parameters.FirstOrDefault(p => p.Name == name)
            : method.Parameters.ElementAtOrDefault(Math.Min(position, method.Parameters.Length - 1));

    /// <summary>The members of the source a call or a read can run: the one it names, or what the objects have for a virtual one and for one of an interface.</summary>
    private IEnumerable<(ISymbol Own, Values Self)> Targets(ISymbol member, Values self, bool isBase)
    {
        if (isBase || !BackendSource.IsVirtual(member))
            return HasCode(member) ? [(member, self)] : [];

        var all = _source.Implementations(member);
        // An object whose class does not have the member is not the one it is called on, but what that one was made with.
        var objects = self.Remove(ConstantValue.Null).Select(o => (Made: o as MadeInstance, Runs: o is MadeInstance made ? all.FirstOrDefault(i => IsSame(i.Type, made.Type)) : null)).ToList();
        var targets = objects.Count > 0 && objects.TrueForAll(o => o.Runs is not null)
            ? objects.Select(o => (o.Runs!.Member, Values.Empty.Add(o.Made!)))
            : all.Select(i => (i.Member, Values.Empty.Add(new MadeInstance(i.Type, IsSeen: false))));
        return targets.Where(t => HasCode(t.Item1)).ToList() is { Count: > 0 } found ? found : HasCode(member) ? [(member, self)] : [];

        static bool IsSame(INamedTypeSymbol one, INamedTypeSymbol other)
            => one.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() == other.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();

        static bool HasCode(ISymbol member) => BackendSource.Declaration(member) switch
        {
            BaseMethodDeclarationSyntax method => method.Body is not null || method.ExpressionBody is not null,
            LocalFunctionStatementSyntax local => local.Body is not null || local.ExpressionBody is not null,
            PropertyDeclarationSyntax property => !member.IsAbstract || property.ExpressionBody is not null,
            ParameterSyntax => true,
            _ => false,
        };
    }

    private static bool IsBase(ExpressionSyntax expression) => expression is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax };

    // ── The code of a method ──

    /// <summary>Walks a method, a lambda or a property's getter.</summary>
    /// <param name="declaration">Where it is declared.</param>
    /// <param name="self">What <c>this</c> is.</param>
    /// <param name="passed">What its parameters hold, by position in the declaration; afterwards also what it wrote for an <c>out</c> one and put into a list.</param>
    /// <param name="outer">The method around a lambda or a local function.</param>
    /// <param name="returns">The type of what it returns, where the caller knows it.</param>
    /// <param name="extended">What the parameter of an <c>extension(…)</c> block holds.</param>
    /// <param name="always">Enter it also where it has nothing to do with the endpoints.</param>
    /// <param name="isStart">Its caller is not seen: it is entered in any case, and may be given something else than its parameters have by default.</param>
    /// <param name="typeArguments">What its type parameters are.</param>
    /// <returns>What it returns.</returns>
    private Values Enter(
        SyntaxNode declaration, Values self, Dictionary<int, Values> passed, WalkFrame? outer, ITypeSymbol? returns,
        Values? extended = null, bool always = false, bool isStart = false, IReadOnlyDictionary<string, ITypeSymbol>? typeArguments = null)
    {
        _entered.Add(declaration);
        if (_source.ModelOf(declaration) is not { } model)
            return Unseen(returns);
        if (!always && !isStart && !_code.Contains(declaration) && !passed.Values.Append(self).Append(extended ?? Nothing).Any(Carries))
            return ExpressionOf(declaration) is { } expression && model.GetConstantValue(expression) is { HasValue: true, Value: var constant } ? [new ConstantValue(constant)] : Unseen(returns);

        var call = (declaration, string.Join('|', passed.OrderBy(p => p.Key).Select(p => p.Key + ShapeOf(p.Value)).Append(ShapeOf(self)).Append(ShapeOf(extended ?? Nothing)).Concat(typeArguments?.Values.Select(t => t.ToDisplayString()) ?? [])));
        var active = _active.GetValueOrDefault(call);
        if (active >= MaxActive)
            return Nothing;
        if (_depth >= MaxDepth || _calls >= MaxCalls + MaxCallsPerMethod * _entered.Count)
        {
            IsIncomplete = true;
            return Unseen(returns);
        }

        var frame = new WalkFrame(declaration, model, outer, self, typeArguments);
        if (declaration is AccessorDeclarationSyntax && passed.TryGetValue(0, out var set))
            frame.Declare("value", set);
        if (declaration.FirstAncestorOrSelf<ExtensionBlockDeclarationSyntax>() is { ParameterList.Parameters: [var extendedParameter] })
            frame.Declare(extendedParameter.Identifier.ValueText, extended ?? Given(model.GetDeclaredSymbol(extendedParameter)?.Type));
        var parameters = ParametersOf(declaration);
        for (var i = 0; i < parameters.Count; i++)
        {
            frame.Declare(parameters[i].Identifier.ValueText, passed.TryGetValue(i, out var value) ? value
                : parameters[i].Default is { } byDefault ? isStart ? Evaluate(byDefault.Value, frame).Add(UnknownValue.Instance) : Evaluate(byDefault.Value, frame)
                : !isStart && parameters[i].Modifiers.Any(SyntaxKind.ParamsKeyword) ? [ConstantValue.EmptyArray]
                : Given(model.GetDeclaredSymbol(parameters[i])?.Type));
        }

        var (branch, jumps, hasJumped, hasLeft) = (_branch, _jumps, _hasJumped, _hasLeft);
        (_jumps, _hasJumped, _hasLeft) = ([], false, false);
        _active[call] = active + 1;
        _calls++;
        _depth++;
        switch (declaration)
        {
            case CompilationUnitSyntax unit:
                RunAll(unit.Members.OfType<GlobalStatementSyntax>().Select(g => g.Statement), frame);
                break;
            case ConstructorDeclarationSyntax { Initializer: { } initializer }:
                ConstructWith(model.GetSymbolInfo(initializer).Symbol, initializer.ArgumentList, frame);
                goto default;
            default:
                if (BlockOf(declaration) is { } block)
                    Run(block, frame);
                else
                    frame.Returned = Evaluate(ExpressionOf(declaration), frame);
                break;
        }
        _depth--;
        _active[call] = active;
        (_branch, _jumps, _hasJumped, _hasLeft) = (branch, jumps, hasJumped, hasLeft);
        for (var i = 0; i < parameters.Count; i++)
        {
            var name = parameters[i].Identifier.ValueText;
            if (parameters[i].Modifiers.Any(m => m.RawKind is (int)SyntaxKind.OutKeyword or (int)SyntaxKind.RefKeyword) && frame.Written.TryGetValue(name, out var written))
                passed[i] = written;
            else if (frame.Filled.TryGetValue(name, out var filled))
                passed[i] = filled;
        }
        return frame.Returned;
    }

    /// <summary>What tells one call of a method from another one that finds the same: everything but the identity of the builders.</summary>
    private string ShapeOf(Values value) => string.Join(',', value.Select(v => v switch
    {
        EndpointBuilder builder => $"b{(int)builder.Kind}{(builder.Conventions.Count > 0 ? "!" : "")}",
        PassedFunction function => $"f{Number(function.Declaration)}",
        MadeInstance made => $"m{Number(made)}",
        MadeParts made => $"p({string.Join(';', made.Parts.Select(p => p.Key + ShapeOf(p.Value)))})",
        ConstantValue constant => $"c{constant.Value}",
        _ => "?",
    }).Distinct().Order(StringComparer.Ordinal));

    private int Number(object thing) => _numbers.TryGetValue(thing, out var number) ? number : _numbers[thing] = _numbers.Count;

    private bool RunAll(IEnumerable<StatementSyntax> statements, WalkFrame frame) => statements.All(s => Run(s, frame));

    /// <summary>Walks a statement.</summary>
    /// <returns>Whether the code behind it runs: not behind a <c>return</c> or a <c>throw</c>.</returns>
    private bool Run(StatementSyntax? statement, WalkFrame frame)
    {
        if (!RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            IsIncomplete |= statement is not null && _code.IsNamedIn(statement);
            return true;
        }

        switch (statement)
        {
            case null or LocalFunctionStatementSyntax:
                return true;
            case BlockSyntax block:
                return RunAll(block.Statements, frame);
            case CheckedStatementSyntax @checked:
                return Run(@checked.Block, frame);
            case UnsafeStatementSyntax @unsafe:
                return Run(@unsafe.Block, frame);
            case LabeledStatementSyntax labeled:
                return Run(labeled.Statement, frame);
            case LockStatementSyntax locked:
                Evaluate(locked.Expression, frame);
                return Run(locked.Statement, frame);
            case LocalDeclarationStatementSyntax local:
                DeclareAll(local.Declaration, frame);
                return true;
            case FixedStatementSyntax pinned:
                DeclareAll(pinned.Declaration, frame);
                return Run(pinned.Statement, frame);
            case UsingStatementSyntax use:
                DeclareAll(use.Declaration, frame);
                Evaluate(use.Expression, frame);
                return Run(use.Statement, frame);

            case ReturnStatementSyntax returned:
                frame.Returned = Join(frame.Returned, Evaluate(returned.Expression, frame));
                _hasLeft = true;
                return false;
            case YieldStatementSyntax yielded:
                frame.Returned = Join(frame.Returned, Evaluate(yielded.Expression, frame));
                _hasLeft |= yielded.Expression is null;
                return yielded.Expression is not null;
            case ThrowStatementSyntax thrown:
                Evaluate(thrown.Expression, frame);
                _hasLeft |= _isCaught; // Else the program does not start.
                return false;
            case BreakStatementSyntax or ContinueStatementSyntax:
            case GotoStatementSyntax { CaseOrDefaultKeyword.RawKind: not 0 }:
                _jumps.Add(StateOf(frame));
                _hasJumped = true;
                return false;

            case IfStatementSyntax condition:
                return Truth(condition.Condition, frame) switch
                {
                    true => Run(condition.Statement, frame),
                    false => Run(condition.Else?.Statement, frame),
                    null => Fork(frame, [() => Run(condition.Statement, frame), () => Run(condition.Else?.Statement, frame)]),
                };
            case SwitchStatementSyntax choice:
                return Choose(choice, frame);
            case TryStatementSyntax attempt:
                return Try(attempt, frame);

            case ForEachStatementSyntax each:
                var elements = Evaluate(each.Expression, frame);
                if (Only(elements) == ConstantValue.EmptyArray)
                    return true;
                var type = (frame.Model.GetDeclaredSymbol(each) as ILocalSymbol)?.Type;
                // The elements of an array of constants; the characters of a text are none.
                var element = IsPlain(type) && !IsPlain(frame.Model.GetTypeInfo(each.Expression).Type) && !elements.IsEmpty && elements.All(e => e is ConstantValue)
                    ? elements
                    : Taken(elements, frame.Model.GetTypeInfo(each.Expression).Type, type);
                return Loop(each, frame, () =>
                {
                    frame.Declare(each.Identifier.ValueText, element);
                    return Run(each.Statement, frame);
                });
            case ForEachVariableStatementSyntax each:
                var entries = Evaluate(each.Expression, frame);
                var entriesType = frame.Model.GetTypeInfo(each.Expression).Type;
                var isTuple = frame.Model.GetForEachStatementInfo(each).ElementType is { IsTupleType: true };
                return Loop(each, frame, () =>
                {
                    Deconstruct(each.Variable, isTuple && entries.Any(e => e is MadeParts) ? entries : null, frame, (entries, entriesType));
                    return Run(each.Statement, frame);
                });
            case ForStatementSyntax counted:
                DeclareAll(counted.Declaration, frame);
                EvaluateEach(counted.Initializers, frame);
                return Loop(counted, frame, () =>
                {
                    Evaluate(counted.Condition, frame);
                    var completes = Run(counted.Statement, frame);
                    EvaluateEach(counted.Incrementors, frame);
                    return completes;
                });
            case WhileStatementSyntax loop:
                return Loop(loop, frame, () =>
                {
                    Evaluate(loop.Condition, frame);
                    return Run(loop.Statement, frame);
                });
            case DoStatementSyntax loop:
                return Loop(loop, frame, () =>
                {
                    var completes = Run(loop.Statement, frame);
                    Evaluate(loop.Condition, frame);
                    return completes;
                });

            default:
                Visit(statement, frame);
                return true;
        }
    }

    private void DeclareAll(VariableDeclarationSyntax? declaration, WalkFrame frame)
    {
        foreach (var variable in declaration?.Variables ?? [])
            frame.Declare(variable.Identifier.ValueText, Evaluate(variable.Initializer?.Value, frame));
    }

    private bool Choose(SwitchStatementSyntax choice, WalkFrame frame)
    {
        // With a `goto case` each section may run, and after any other one.
        var isWoven = choice.DescendantNodes().Any(n => n is GotoStatementSyntax { CaseOrDefaultKeyword.RawKind: not 0 });
        var chosen = Evaluate(choice.Expression, frame);
        if (isWoven)
            chosen = Unknown;
        var sections = new List<Func<bool>>();
        var isComplete = false;
        foreach (var section in choice.Sections)
        {
            var matches = section.Labels.Select(label => label switch
            {
                CaseSwitchLabelSyntax constant => AreEqual(chosen, Evaluate(constant.Value, frame)),
                CasePatternSwitchLabelSyntax pattern => pattern.WhenClause is { } when ? Matches(chosen, pattern.Pattern, frame) & Truth(when.Condition, frame) : Matches(chosen, pattern.Pattern, frame),
                _ => null,
            }).ToList();
            var isDefault = section.Labels.Any(l => l is DefaultSwitchLabelSyntax);
            if (!isDefault && matches.TrueForAll(m => m == false))
                continue;
            isComplete |= isDefault;
            if (matches.Contains(true))
            {
                // The sections before it that may match stay; those behind it do not run.
                sections.Add(() => Breakable(frame, () => RunAll(section.Statements, frame)));
                isComplete = true;
                break;
            }
            sections.Add(() => Breakable(frame, () => RunAll(section.Statements, frame)));
        }
        bool Pass() => Fork(frame, isComplete ? sections : sections.Append(() => true));
        return Pass() && (!isWoven || Pass());
    }

    private bool Try(TryStatementSyntax attempt, WalkFrame frame)
    {
        var completes = true;
        if (attempt.Catches.Count == 0)
        {
            completes = Run(attempt.Block, frame);
        }
        else
        {
            var isCaught = _isCaught;
            State? tried = null;
            completes = Fork(frame, attempt.Catches.Select(c => (Func<bool>)(() =>
            {
                // What the block did up to where it failed.
                Restore(frame, Merge(StateOf(frame), tried!));
                return Run(c.Block, frame);
            })).Prepend(() =>
            {
                _isCaught = true;
                var isThrough = Run(attempt.Block, frame);
                _isCaught = isCaught;
                tried = StateOf(frame);
                return isThrough;
            }));
        }
        return Run(attempt.Finally?.Block, frame) && completes;
    }

    /// <summary>Walks a loop: once for every pass, as what it writes is not the same in each.</summary>
    private bool Loop(StatementSyntax loop, WalkFrame frame, Func<bool> body)
    {
        var again = false;
        foreach (var name in WrittenIn(loop))
        {
            if (frame.Holding(name.Identifier.ValueText) is not { } holder)
                continue;
            if (IsPlain(frame.Model.GetTypeInfo(name).Type))
                holder.Declare(name.Identifier.ValueText, holder.Variables[name.Identifier.ValueText].Add(UnknownValue.Instance));
            else
                again = true;
        }
        bool Pass() => Fork(frame, [() => Breakable(frame, body), () => true], repeats: true);
        // A second time for what a variable or a member holds from the pass before.
        var changes = _changes;
        return Pass() && ((!again && changes == _changes) || Pass());
    }

    /// <summary>Walks the body of a loop or of a section of a <c>switch</c>: it goes on behind it from each <c>break</c>.</summary>
    private bool Breakable(WalkFrame frame, Func<bool> body)
    {
        var (jumps, hasJumped) = (_jumps, _hasJumped);
        _jumps = [];
        var completes = body();
        foreach (var state in _jumps)
        {
            Restore(frame, completes ? Merge(StateOf(frame), state) : state);
            completes = true;
        }
        (_jumps, _hasJumped) = (jumps, hasJumped);
        return completes;
    }

    /// <summary>Walks what may run, each from the same state, and goes on with what the variables hold behind any of it.</summary>
    private bool Fork(WalkFrame frame, IEnumerable<Func<bool>> alternatives, bool repeats = false)
    {
        var before = StateOf(frame);
        var (around, hasJumped, hasLeft) = (_branch, _hasJumped, _hasLeft);
        (_hasJumped, _hasLeft) = (false, false);
        State? after = null;
        foreach (var alternative in alternatives)
        {
            Restore(frame, before);
            _branch = new WalkBranch(around, repeats);
            if (alternative())
                after = after is null ? StateOf(frame) : Merge(after, StateOf(frame));
        }

        Restore(frame, after ?? before);
        // Where a path has left, what follows does not always run.
        _branch = _hasJumped || _hasLeft ? new WalkBranch(around) : around;
        (_hasJumped, _hasLeft) = (_hasJumped || hasJumped, _hasLeft || hasLeft);
        return after is not null;
    }

    /// <summary>Walks something that runs under a condition of its own.</summary>
    private T Inside<T>(Func<T> part, bool repeats = false)
    {
        var around = _branch;
        _branch = new WalkBranch(around, repeats);
        var result = part();
        _branch = around;
        return result;
    }

    private static State StateOf(WalkFrame frame) => frame.WithOuter().Select(f => f.Variables).ToList();

    private static void Restore(WalkFrame frame, State state)
    {
        foreach (var (holder, variables) in frame.WithOuter().Zip(state))
            holder.Variables = variables;
    }

    private static State Merge(State left, State right)
        => left.Zip(right, (one, other) => ReferenceEquals(one, other)
            ? one
            : other.Aggregate(one, (all, v) => all.TryGetValue(v.Key, out var held) && ReferenceEquals(held, v.Value) ? all : all.SetItem(v.Key, Join(all.GetValueOrDefault(v.Key, Nothing), v.Value)))).ToList();

    // ── The parts of a declaration ──

    private static BlockSyntax? BlockOf(SyntaxNode declaration) => declaration switch
    {
        BaseMethodDeclarationSyntax method => method.Body,
        LocalFunctionStatementSyntax local => local.Body,
        AnonymousFunctionExpressionSyntax lambda => lambda.Block,
        AccessorDeclarationSyntax getter => getter.Body,
        _ => null,
    };

    private static ExpressionSyntax? ExpressionOf(SyntaxNode declaration) => declaration switch
    {
        BaseMethodDeclarationSyntax method => method.ExpressionBody?.Expression,
        LocalFunctionStatementSyntax local => local.ExpressionBody?.Expression,
        AnonymousFunctionExpressionSyntax lambda => lambda.ExpressionBody,
        AccessorDeclarationSyntax getter => getter.ExpressionBody?.Expression,
        ArrowExpressionClauseSyntax property => property.Expression,
        _ => null,
    };

    private static IReadOnlyList<ParameterSyntax> ParametersOf(SyntaxNode declaration) => declaration switch
    {
        BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
        LocalFunctionStatementSyntax local => local.ParameterList.Parameters,
        ParenthesizedLambdaExpressionSyntax lambda => lambda.ParameterList.Parameters,
        SimpleLambdaExpressionSyntax lambda => [lambda.Parameter],
        AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters,
        _ => [],
    };

    /// <summary>The method a local function is written in, among those it is called from.</summary>
    private static WalkFrame? Around(SyntaxNode declaration, WalkFrame frame)
        => declaration is LocalFunctionStatementSyntax
            ? frame.WithOuter().FirstOrDefault(f => f.Code.SyntaxTree == declaration.SyntaxTree && f.Code.Span.Contains(declaration.Span))
            : null;

    private static string? NameOf(InvocationExpressionSyntax invocation) => invocation.Expression switch
    {
        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        _ => null,
    };
}
