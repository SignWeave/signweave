using System.Collections;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Analysis;

// What an expression of the startup code may stand for while StartupWalk walks it. A value is a
// set of these: an EndpointBuilder, a PassedFunction, a MadeInstance, a MadeParts, a ConstantValue,
// or UnknownValue for everything else. An array, a list or a task stands for what it holds.

/// <summary>
/// Everything an expression may stand for, each once, in the order the code gives it: the walk
/// goes through it in that order, and so finds the same in every run.
/// </summary>
[CollectionBuilder(typeof(Values), nameof(Create))]
internal sealed class Values : IReadOnlyCollection<object>
{
    public static readonly Values Empty = new([]);

    private readonly object[] _items;

    private Values(object[] items) => _items = items;

    public static Values Create(ReadOnlySpan<object> items) => items.Length == 0 ? Empty : Of(items.ToArray());

    public static Values Of(IEnumerable<object> items) => items.Distinct().ToArray() is { Length: > 0 } some ? new Values(some) : Empty;

    public int Count => _items.Length;

    public bool IsEmpty => _items.Length == 0;

    public bool Contains(object value) => Array.IndexOf(_items, value) >= 0;

    public Values Add(object value) => Contains(value) ? this : new Values([.. _items, value]);

    public Values Remove(object value) => Contains(value) ? Of(_items.Where(i => !i.Equals(value))) : this;

    /// <summary>Both; the same object where the other one has nothing new.</summary>
    public Values Union(IEnumerable<object> other)
    {
        var all = Of(_items.Concat(other));
        return all.Count == Count ? this : all;
    }

    public IEnumerator<object> GetEnumerator() => ((IEnumerable<object>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

internal static class ValuesExtensions
{
    public static Values ToValues(this IEnumerable<object> items) => Values.Of(items);
}

/// <summary>What the static type of an expression says about it as an endpoint builder.</summary>
internal enum BuilderKind
{
    None,

    /// <summary>The application itself, which takes no conventions.</summary>
    Application,

    /// <summary>An <c>IEndpointRouteBuilder</c>: the application or a route group.</summary>
    Endpoints,

    Group,

    /// <summary>What a <c>Map…</c> method returns: conventions of its endpoints can be added.</summary>
    Convention,
}

/// <summary>An application, a route group or the builder of some endpoints.</summary>
/// <param name="kind">What it is.</param>
/// <param name="parents">What it may have been made on: their conventions are its own as well.</param>
/// <param name="branch">Where it was made.</param>
internal sealed class EndpointBuilder(BuilderKind kind, IReadOnlyList<EndpointBuilder> parents, WalkBranch branch)
{
    public BuilderKind Kind { get; } = kind;

    public IReadOnlyList<EndpointBuilder> Parents { get; } = parents;

    public WalkBranch Branch { get; } = branch;

    /// <summary>Whether its making was not seen: then it may have been made on a route group, and may be one that is known under another name.</summary>
    public bool IsUnseen { get; init; }

    /// <summary>Whether it is the parameter of a method whose caller is not seen, so that nothing is lost with it.</summary>
    public bool IsGiven { get; init; }

    /// <summary>Whether its type says that it is no builder of the controllers, as a <c>RouteHandlerBuilder</c> is none.</summary>
    public bool IsOfOthers { get; init; }

    public HashSet<ControllerConvention> Conventions { get; } = [];

    public bool AllowsAnonymous { get; set; }

    /// <summary><c>AllowAnonymous()</c> wins over every <c>RequireAuthorization(…)</c>, its own and that of the groups around it.</summary>
    public bool IsAnonymous => AllowsAnonymous || (Parents.Count > 0 && Parents.All(p => p.IsAnonymous));

    /// <summary>It and everything it may have been made on.</summary>
    public IEnumerable<EndpointBuilder> WithParents()
    {
        var seen = new HashSet<EndpointBuilder>();
        var pending = new Queue<EndpointBuilder>([this]);
        while (pending.TryDequeue(out var builder))
        {
            if (!seen.Add(builder))
                continue;
            yield return builder;
            foreach (var parent in builder.Parents)
                pending.Enqueue(parent);
        }
    }
}

/// <summary>A lambda or a method that is passed on.</summary>
/// <param name="Declaration">Its code.</param>
/// <param name="First">What an extension method is taken from (<c>group.Map</c> without a call): its first argument.</param>
/// <param name="Self">What a method is taken from.</param>
/// <param name="Outer">The method around a lambda or a local function.</param>
internal sealed record PassedFunction(SyntaxNode Declaration, Values? First, Values? Self, WalkFrame? Outer)
{
    // One lambda in one call of the method around it is one function.
    public bool Equals(PassedFunction? other) => other is not null && Declaration == other.Declaration && Outer == other.Outer && First == other.First && Self == other.Self;

    public override int GetHashCode() => Declaration.GetHashCode();
}

/// <summary>An object of a class of the source.</summary>
/// <param name="Type">Its class.</param>
/// <param name="IsSeen">Whether the walk has seen it made, and so what its constructor was given.</param>
internal sealed record MadeInstance(INamedTypeSymbol Type, bool IsSeen)
{
    public bool Equals(MadeInstance? other) => other is not null && IsSeen == other.IsSeen && SymbolEqualityComparer.Default.Equals(Type, other.Type);

    public override int GetHashCode() => SymbolEqualityComparer.Default.GetHashCode(Type);
}

/// <summary>A tuple or an object of an anonymous type: what each of its parts holds.</summary>
/// <param name="Parts">By name; those of a tuple are <c>Item1</c>, <c>Item2</c>, whatever the code calls them.</param>
internal sealed record MadeParts(IReadOnlyDictionary<string, Values> Parts);

/// <summary>A value that is the same in every run.</summary>
internal sealed record ConstantValue(object? Value)
{
    public static readonly ConstantValue Null = new((object?)null);

    /// <summary>The array of a <c>params</c> parameter that a call passes nothing for.</summary>
    public static readonly ConstantValue EmptyArray = new(Array.Empty<object>());
}

/// <summary>Something the source does not say, such as a setting: it may be anything.</summary>
internal sealed class UnknownValue
{
    public static readonly UnknownValue Instance = new();

    private UnknownValue() { }
}

/// <summary>A part of the code that runs or does not run as a whole.</summary>
/// <param name="parent">The part it is in.</param>
/// <param name="repeats">Whether it may run several times.</param>
internal sealed class WalkBranch(WalkBranch? parent, bool repeats = false)
{
    /// <summary>Whether this part runs whenever the other one does, and once for it.</summary>
    public bool Covers(WalkBranch other)
    {
        for (var current = other; current is not null; current = current.Parent)
        {
            if (current == this)
                return true;
            if (current.Repeats)
                return false;
        }
        return false;
    }

    private WalkBranch? Parent { get; } = parent;

    private bool Repeats { get; } = repeats;
}

/// <summary>A method while it is walked: what its variables hold. That of a lambda or a local function sees the variables around it.</summary>
/// <param name="code">The method.</param>
/// <param name="model">The model of its file.</param>
/// <param name="outer">The method around it.</param>
/// <param name="self">What <c>this</c> is.</param>
/// <param name="typeArguments">What the type parameters of a generic method are, by name.</param>
internal sealed class WalkFrame(SyntaxNode code, SemanticModel model, WalkFrame? outer, Values self, IReadOnlyDictionary<string, ITypeSymbol>? typeArguments = null)
{
    public SyntaxNode Code { get; } = code;

    public SemanticModel Model { get; } = model;

    public WalkFrame? Outer { get; } = outer;

    public Values Self { get; } = self;

    /// <summary>By name. One that is declared without a value is there, and empty.</summary>
    public ImmutableDictionary<string, Values> Variables { get; set; } = ImmutableDictionary<string, Values>.Empty;

    public Values Returned { get; set; } = [];

    /// <summary>What is written into its parameters, by name, as an <c>out</c> one hands it back.</summary>
    public Dictionary<string, Values> Written { get; } = [];

    /// <summary>What is put into the lists its parameters hold, by name: the caller has the same list.</summary>
    public Dictionary<string, Values> Filled { get; } = [];

    /// <summary>What the <c>?.</c> around the expression are called on.</summary>
    public Stack<(Values Value, ITypeSymbol? Type)> Conditional { get; } = [];

    /// <summary>The type a type parameter stands for, where the call says so; else the parameter itself.</summary>
    public ITypeSymbol? TypeFor(ITypeSymbol? type)
        => type is ITypeParameterSymbol ? WithOuter().Select(f => f.TypeArguments?.GetValueOrDefault(type.Name)).FirstOrDefault(t => t is not null) ?? type : type;

    private IReadOnlyDictionary<string, ITypeSymbol>? TypeArguments { get; } = typeArguments;

    /// <summary>The method that has the variable: this one or one around it.</summary>
    public WalkFrame? Holding(string variable) => WithOuter().FirstOrDefault(frame => frame.Variables.ContainsKey(variable));

    public IEnumerable<WalkFrame> WithOuter()
    {
        for (var frame = this; frame is not null; frame = frame.Outer)
            yield return frame;
    }

    public Values Declare(string variable, Values value)
    {
        Variables = Variables.SetItem(variable, value);
        return value;
    }
}
