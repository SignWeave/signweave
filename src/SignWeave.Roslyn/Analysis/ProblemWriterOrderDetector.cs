using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using SignWeave.Config;
using SignWeave.Core.Diagnostics;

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
/// Reads the order in which the backend registers <c>AddProblemDetails()</c> and MVC (#368, #382,
/// #383, ADR 0035, addenda of 2026-12-09 and 2026-12-10). Each call registers its problem writer
/// once (<c>TryAddEnumerable</c>), and the first registered writes (measured with ASP.NET Core 10,
/// <c>ProblemDetailsOrderTests</c>). A wrong "service first" would make the client require members
/// the server drops, so it is read only where everything that comes before is seen and understood;
/// a wrong "MVC first" keeps what the client did before #368. In order:
/// <list type="number">
/// <item>The source registers and implements no <c>IProblemDetailsWriter</c> and no
/// <c>IProblemDetailsService</c> (<see cref="WhatChangesTheWriter"/>; using them is fine), every
/// call of <c>AddProblemDetails()</c> or of MVC (<c>AddControllers</c>,
/// <c>AddControllersWithViews</c>, <c>AddMvc</c>, <c>AddMvcCore</c>, <c>AddRazorPages</c>) is the
/// framework's, and the source declares no hosting startup where it creates a builder that runs it
/// (<c>CreateBuilder()</c>).</item>
/// <item>From the birth (#383): where the source creates one host, a builder of
/// <c>WebApplication.CreateBuilder</c>, <c>CreateSlimBuilder</c> or <c>CreateEmptyBuilder</c> in a
/// local never assigned again, the statements after it decide at the first call of either on its
/// <c>Services</c>, where each statement before is of a kind that is read (<see cref="Shape"/>),
/// hands the builder on to nothing (<see cref="Escapes"/>) and is understood
/// (<see cref="Understood"/>); an extension method of the source called on that collection, with
/// no delegate, is read one level deep as if it stood there; an <c>if</c> with a final
/// <c>else</c> whose every branch decides by itself decides as its branches do, where they agree
/// (#396).</item>
/// <item>In one body (#368): every call is a statement of one method body, or of the top-level
/// statements, on one collection, with no directive among them; MVC first there is "MVC first",
/// and "service first" needs the birth in the same body and only understood code before.</item>
/// </list>
/// Otherwise <see cref="ProblemWriterOrder.Unread"/>, with the reason: every obstacle the walk
/// found up to the deciding call (#396, <see cref="Message"/>). <c>responses.problemDetailsOrder</c>
/// replaces what is read (<see cref="WithKey"/>).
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

    /// <summary>What was read of a compilation: a run with several targets asks once per target (#431).</summary>
    private static readonly ConditionalWeakTable<Compilation, ProblemWriterReading> Readings = [];

    public static ProblemWriterReading Read(Compilation compilation, bool addsProblemDetails)
        => addsProblemDetails ? Readings.GetValue(compilation, ReadSource) : ProblemWriterReading.None;

    private static ProblemWriterReading ReadSource(Compilation compilation)
    {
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

        // The framework's own methods.
        var read = new List<Registration>();
        foreach (var (call, isProblemDetails, model) in calls)
        {
            if (model.GetOperation(call) is not IInvocationOperation operation
                || operation.TargetMethod.ContainingType?.ToDisplayString() is not (ProblemDetailsExtensions or MvcExtensions or MvcCoreExtensions)
                || operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is not { } first)
            {
                return Unread($"{Describe(call)} is not the framework's method");
            }
            read.Add(new Registration(call, isProblemDetails, model, operation, Key(first.Value)));
        }

        // A hosting startup of the application runs inside WebApplication.CreateBuilder(), before
        // the first statement after it; CreateSlimBuilder() and CreateEmptyBuilder() do not run it
        // (measured with ASP.NET Core 10). Where every host the source creates is one of those two,
        // it does not run.
        if (compilation.Assembly.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == "Microsoft.AspNetCore.Hosting.HostingStartupAttribute") is { } startup
            && Hosts(compilation) is var hosts
            && (hosts.Count == 0 || hosts.Any(h => h.Birth is not ("CreateSlimBuilder" or "CreateEmptyBuilder"))))
        {
            return Unread($"the source declares a hosting startup ([assembly: HostingStartup({startup.ConstructorArguments.FirstOrDefault().Value})]), which WebApplication.CreateBuilder() runs before the statements after it");
        }

        // From the creation of the builder on, through a helper one level deep (#383), and through
        // an if with an else that decides in every branch (#396).
        var walked = new BirthWalk(compilation, read).Read();
        if (walked is { Order: not ProblemWriterOrder.Unread })
            return walked;

        // All calls in one method (#368).
        var inOneBody = ReadOneBody(read, compilation);
        return inOneBody.Order != ProblemWriterOrder.Unread || walked is null ? inOneBody : walked;
    }

    /// <summary>How many obstacles a message names before it counts the rest (#396).</summary>
    private const int NamedObstacles = 5;

    /// <summary>
    /// The message of what kept the order from being read (#396): every obstacle found, in the order
    /// of the source, each once, the first as the reason and the others after "also:", at most
    /// <see cref="NamedObstacles"/> and then their number; with the way out of calling
    /// <c>AddProblemDetails()</c> directly after the builder is created where that gets past every
    /// one of them (<paramref name="beforeBirth"/> is empty).
    /// </summary>
    private static string Message(IReadOnlyCollection<string> beforeBirth, IReadOnlyCollection<string> afterBirth)
    {
        var all = beforeBirth.Concat(afterBirth).Distinct(StringComparer.Ordinal).ToList();
        var text = string.Join("; also: ", all.Take(NamedObstacles));
        if (all.Count > NamedObstacles)
            text += $"; and {all.Count - NamedObstacles} more";
        if (beforeBirth.Count == 0)
            text += all.Count == 1 ? Movable : MovableAll;
        return text;
    }

    /// <summary>
    /// The order where every call of <c>AddProblemDetails()</c> and MVC is a statement of one
    /// method body on one service collection (#368).
    /// </summary>
    private static ProblemWriterReading ReadOneBody(IReadOnlyList<Registration> calls, Compilation compilation)
    {
        if (!calls.Any(c => !c.IsProblemDetails))
            return Unread("the source calls none of AddControllers(), AddControllersWithViews(), AddMvc(), AddMvcCore() and AddRazorPages()");

        // One body, one service collection.
        SyntaxNode? body = null;
        (ISymbol Symbol, ISymbol? Instance)? collection = null;
        foreach (var (call, _, _, _, key) in calls)
        {
            var text = Describe(call);
            if (BodyOf(call) is not { } callBody)
                return Unread($"{text} is not a statement of a method body (it is in a branch, a loop, a lambda, a local function or a helper's expression)");
            if (body is not null && body != callBody)
                return Unread("AddProblemDetails() and AddControllers() are not all called in one method");
            if (key is null)
                return Unread($"{text} is not made on a parameter, a local, or Services of one");
            if (collection is { } known && !Same(known, key.Value))
                return Unread("the calls are made on more than one service collection");
            body = callBody;
            collection = key;
        }

        // A chain is evaluated from its receiver on, so a call that ends earlier came first.
        var problemDetails = calls.Where(c => c.IsProblemDetails).MinBy(c => c.Call.Span.End)!;
        var mvc = calls.Where(c => !c.IsProblemDetails).MinBy(c => c.Call.Span.End)!;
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

        var why = WhatIsNotUnderstood(birth, collection.Value.Instance!, problemDetails.Call, body!, model0, compilation);
        return why is null ? new ProblemWriterReading(ProblemWriterOrder.ServiceFirst) : Unread(why);
    }

    private static ProblemWriterReading Unread(string why) => new(ProblemWriterOrder.Unread, why);

    /// <summary>The key of <c>signweave.yaml</c> that says the order (#383).</summary>
    public const string OrderKey = "responses.problemDetailsOrder";

    /// <summary>
    /// The order <c>responses.problemDetailsOrder</c> says, where it is set (#383): the key is
    /// believed, as the project's own assertion, also where the source shows no
    /// <c>AddProblemDetails()</c>, which a package or a referenced project may call. Where the
    /// source shows the other order with certainty, <c>SW5008</c> says so.
    /// </summary>
    /// <returns>The reading, and whether the key says it.</returns>
    public static (ProblemWriterReading Reading, bool Declared) WithKey(ProblemWriterReading read, ProblemDetailsOrder? key, ICollection<SignWeaveDiagnostic> diagnostics)
    {
        if (key is not { } declared)
            return (read, false);
        var order = declared == ProblemDetailsOrder.BeforeControllers ? ProblemWriterOrder.ServiceFirst : ProblemWriterOrder.MvcFirst;
        if (read.Order is ProblemWriterOrder.ServiceFirst or ProblemWriterOrder.MvcFirst && read.Order != order)
        {
            diagnostics.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.ConfigContradictsSource,
                OrderKey,
                order == ProblemWriterOrder.ServiceFirst
                    ? $"{OrderKey} is beforeControllers, but the backend's source calls AddControllers() (or a sibling) before AddProblemDetails(), in a form SignWeave reads with certainty: "
                      + "MVC's problem writer comes first, and a problem a controller action hands to the problem writer arrives without the members of a subclass, its discriminator and errors. "
                      + "The key is applied: the client requires those members, and reads undefined in TypeScript or null in a member .NET has as non-nullable where they do not arrive. "
                      + "Correct the key to afterControllers, or remove it to follow the source."
                    : $"{OrderKey} is afterControllers, but the backend's source calls AddProblemDetails() before AddControllers() (and its siblings), in a form SignWeave reads with certainty: "
                      + "the service's own problem writer comes first, and the members of a subclass and errors arrive. "
                      + "The key is applied: the client has them as optional, and SW2037 and SW2029 name the operations. "
                      + "Remove the key to follow the source, which makes them required."));
        }
        return (new ProblemWriterReading(order), true);
    }

    /// <summary>A call of <c>AddProblemDetails()</c> or of one that registers MVC, and the collection it is made on (<see cref="Key"/>).</summary>
    private sealed record Registration(
        InvocationExpressionSyntax Call, bool IsProblemDetails, SemanticModel Model, IInvocationOperation Operation, (ISymbol Symbol, ISymbol? Instance)? Collection);

    private static bool Same((ISymbol Symbol, ISymbol? Instance) one, (ISymbol Symbol, ISymbol? Instance) other)
        => SymbolEqualityComparer.Default.Equals(one.Symbol, other.Symbol) && SymbolEqualityComparer.Default.Equals(one.Instance, other.Instance);

    /// <summary>
    /// The creations of a host or a service collection in the source: the builders of
    /// <c>WebApplication</c> that are read (<see cref="Births"/>), and every other one, which is
    /// another host whose order is not known (<c>WebApplication.Create</c>, <c>Host.…</c>,
    /// <c>WebHost.…</c>, <c>new HostBuilder()</c>, <c>new WebHostBuilder()</c>,
    /// <c>new HostApplicationBuilder()</c>, <c>new ServiceCollection()</c>).
    /// </summary>
    private static List<(SyntaxNode Node, string? Birth, SemanticModel Model)> Hosts(Compilation compilation)
    {
        var hosts = new List<(SyntaxNode, string?, SemanticModel)>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            SemanticModel? model = null;
            foreach (var node in tree.GetRoot().DescendantNodes())
            {
                switch (node)
                {
                    case InvocationExpressionSyntax invocation when Name(invocation) is { } name && (name.StartsWith("Create", StringComparison.Ordinal) || name.StartsWith("Start", StringComparison.Ordinal)):
                        model ??= compilation.GetSemanticModel(tree);
                        if (model.GetSymbolInfo(invocation).Symbol is IMethodSymbol { IsStatic: true } method
                            && method.ContainingType?.ToDisplayString() is "Microsoft.AspNetCore.Builder.WebApplication" or "Microsoft.Extensions.Hosting.Host" or "Microsoft.AspNetCore.WebHost")
                        {
                            hosts.Add((invocation, method.ContainingType.Name == "WebApplication" && Births.Contains(method.Name) ? method.Name : null, model));
                        }
                        break;
                    case BaseObjectCreationExpressionSyntax creation:
                        if (creation is ObjectCreationExpressionSyntax { Type: var type } && Rightmost(type) is not ("HostBuilder" or "WebHostBuilder" or "HostApplicationBuilder" or "ServiceCollection"))
                            break;
                        model ??= compilation.GetSemanticModel(tree);
                        if (model.GetTypeInfo(creation).Type?.ToDisplayString() is "Microsoft.Extensions.Hosting.HostBuilder" or "Microsoft.AspNetCore.Hosting.WebHostBuilder"
                            or "Microsoft.Extensions.Hosting.HostApplicationBuilder" or "Microsoft.Extensions.DependencyInjection.ServiceCollection")
                        {
                            hosts.Add((creation, null, model));
                        }
                        break;
                }
            }
        }
        return hosts;
    }

    /// <summary>How a walk of statements ended (#396).</summary>
    private enum Outcome
    {
        /// <summary>It went on to the end of its statements without a deciding call.</summary>
        On,

        /// <summary>A deciding call was reached; with obstacles before it, the order is unread all the same.</summary>
        Decided,

        /// <summary>A branch threw before it decided: the process ends there, and the branch does not count.</summary>
        Threw,

        /// <summary>A helper returned: what follows the return in it does not run.</summary>
        Returned,

        /// <summary>Reading cannot go on after an obstacle: nothing after it is read.</summary>
        Halted,
    }

    /// <summary>What a walk of statements came to, its obstacles aside (#396).</summary>
    private readonly record struct Walked(Outcome Outcome, ProblemWriterOrder? Order = null)
    {
        public static Walked On => default;

        public static Walked Halted => new(Outcome.Halted);

        /// <summary>Whether the walk that followed a helper ends the walk that called it as well.</summary>
        public bool Ended => Outcome is Outcome.Decided or Outcome.Halted;
    }

    /// <summary>Said after an obstacle after which nothing is read (#396).</summary>
    private const string NothingAfter = "; nothing after it is read";

    /// <summary>
    /// The order read from the creation of the builder on, statement by statement (#383): where
    /// the source creates one host, with <c>WebApplication.CreateBuilder</c>,
    /// <c>CreateSlimBuilder</c> or <c>CreateEmptyBuilder</c> as a local of a method body that is
    /// never assigned again, every statement after it is read in order until a call of
    /// <c>AddProblemDetails()</c> or of MVC on <c>Services</c> of that builder decides the order:
    /// that call registers its writer first. Each statement before it must be understood
    /// (<see cref="Understood"/>), so it registers nothing that writes problems. An extension
    /// method of the source on that collection (<c>builder.Services.AddApi()</c>,
    /// <c>ApiSetup.AddApi(builder.Services)</c>) is read one level deep, its statements as if they
    /// stood at the call, on its parameter. An <c>if</c> with a final <c>else</c> whose every
    /// branch decides by itself decides as its branches do (#396). What comes after the deciding
    /// call does not matter: a later registration of MVC, in whatever method, comes second. The
    /// walk goes on after a statement that is not understood, collecting every obstacle up to the
    /// deciding call (#396), except where reading cannot go on after it.
    /// </summary>
    private sealed class BirthWalk(Compilation compilation, IReadOnlyList<Registration> calls)
    {
        private const string Builder = "Microsoft.AspNetCore.Builder.WebApplicationBuilder";

        private readonly Dictionary<IAssemblySymbol, bool> _shared = new(SymbolEqualityComparer.Default);

        private readonly Dictionary<SyntaxNode, List<Registration>> _byStep = calls
            .Where(c => StepOf(c.Call) is not null)
            .GroupBy(c => StepOf(c.Call)!)
            .ToDictionary(g => g.Key, g => g.ToList());

        /// <summary>
        /// The order, or what kept it from being read; null where there is no walk (no builder, or
        /// more than one host), or where it found neither a deciding call nor an obstacle.
        /// </summary>
        public ProblemWriterReading? Read()
        {
            var hosts = Hosts(compilation);
            var births = hosts.Where(h => h.Birth is not null).ToList();
            // Another host or collection may be the one whose controllers answer.
            if (births.Count != 1 || hosts.Count != 1)
                return null;
            var (creation, _, model) = births[0];
            if (creation.Parent is not EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax declarator }
                || declarator.Parent?.Parent is not LocalDeclarationStatementSyntax birth
                || model.GetDeclaredSymbol(declarator) is not ILocalSymbol local
                || BodyOfStatement(birth) is not { } body
                || AssignedAgain(local, body, model)
                || compilation.GetTypeByMetadataName(Builder)?.GetMembers("Services").FirstOrDefault() is not IPropertySymbol services)
            {
                return null;
            }

            // Before the builder and in its creation: calling AddProblemDetails() after it does not get past them.
            var before = BeforeBirth(birth, model, compilation, _shared).ToList();
            if (HasConditionalDirective(birth))
                before.Add("a preprocessor directive (#if, #elif, #else, #endif) is among the statements before AddProblemDetails()");
            if (model.GetOperation(birth) is not { } created)
            {
                before.Add($"{Describe(birth)} is not understood{NothingAfter}");
                return Unread(Message(before, []));
            }
            if (Understood(created, compilation, _shared, inLambda: false) is { } why)
                before.Add(why);

            // After it: AddProblemDetails() called directly after the builder comes before them.
            var after = new List<string>();
            var statements = Statements(body);
            var walked = Walk(statements.Skip(statements.IndexOf(birth) + 1).Cast<SyntaxNode>().ToList(), model, (services, local), helper: null, after, building: before.Count > 0);
            if (before.Count > 0 || after.Count > 0)
                return Unread(Message(before, after));
            return walked.Outcome == Outcome.Decided ? new ProblemWriterReading(walked.Order!.Value) : null;
        }

        /// <summary>
        /// Reads <paramref name="steps"/> in order on <paramref name="collection"/>, adding what is
        /// not understood to <paramref name="obstacles"/>; in a helper (<paramref name="helper"/>,
        /// its name) a call of another helper of the source is not followed. In a
        /// <paramref name="branch"/> of an <c>if</c>, a <c>throw</c> ends it. Where the builder is
        /// created, after an obstacle (<paramref name="building"/>, or one found here), the walk ends
        /// at the statement that builds the host: nothing is registered after it.
        /// </summary>
        private Walked Walk(IReadOnlyList<SyntaxNode> steps, SemanticModel model, (ISymbol Symbol, ISymbol? Instance) collection, string? helper, List<string> obstacles, bool building = false, bool branch = false)
        {
            var where = helper is null ? "" : $" (in {helper}())";
            var root = collection.Instance ?? collection.Symbol;
            foreach (var step in steps)
            {
                if (HasConditionalDirective(step))
                    obstacles.Add($"a preprocessor directive (#if, #elif, #else, #endif) is among the statements before AddProblemDetails(){where}");
                if (step is LocalFunctionStatementSyntax)
                    continue;
                // An if with a final else whose every branch decides by itself (#396).
                if (step is IfStatementSyntax { Else: not null } branching && Branches(branching, model, collection, helper, obstacles) is { } branched)
                    return branched;
                // The host built before the deciding call: what it runs then is not read. Where the
                // builder is created, after an obstacle, the list of obstacles ends there.
                if (Builds(step, model))
                {
                    if (helper is null && !branch && (building || obstacles.Count > 0))
                        return Walked.On;
                    obstacles.Add($"{Describe(step)} builds the host before AddProblemDetails(){where}{NothingAfter}");
                    return Walked.Halted;
                }
                // A branch that throws ends the process there, where nothing can catch it: not in a
                // try with a catch, and not in a helper, whose caller can catch it (review of #396).
                if (branch && step is ThrowStatementSyntax)
                {
                    if (helper is not null)
                        obstacles.Add($"{Describe(step)} in a branch of {helper}() can be caught where {helper}() is called, so what follows it can run{where}");
                    else if (InTryWithCatch(step))
                        obstacles.Add($"{Describe(step)} is in a try with a catch, which can go on after it");
                    return new Walked(Outcome.Threw);
                }
                // A return or a goto can leave out what follows; the last return of a helper ends it.
                if (Outside(step).Any(n => n is GotoStatementSyntax || (n is ReturnStatementSyntax && n != step)))
                {
                    obstacles.Add($"{Describe(step)} can leave out the statements after it before AddProblemDetails(){where}");
                    continue;
                }

                // A call on the collection decides: a chain is evaluated from its receiver on.
                if (_byStep.TryGetValue(step, out var here)
                    && here.Where(c => c.Collection is { } key && Same(key, collection)).MinBy(c => c.Call.Span.End) is { } decides)
                {
                    // The other variables of the declaration are initialized in it as well, before it or after.
                    if (step is LocalDeclarationStatementSyntax { Declaration.Variables.Count: > 1 })
                        obstacles.Add($"{Describe(step)} declares more than one variable, which SignWeave does not read around {Name((InvocationExpressionSyntax)decides.Call)}(){where}");
                    // A helper of the source in the chain before it runs first: builder.Services.AddApi().AddControllers().
                    if (Receivers(decides.Operation).Select(r => HelperCall(r, collection)).FirstOrDefault(h => h is not null) is { } first)
                    {
                        if (helper is not null)
                        {
                            obstacles.Add($"{Describe(first.Syntax)} before AddProblemDetails(){where} is a method of the backend's own; a helper is followed one level deep only");
                        }
                        else
                        {
                            var inChain = Follow(first, obstacles);
                            if (inChain.Ended)
                                return inChain;
                        }
                    }
                    foreach (var argument in decides.Operation.Arguments)
                    {
                        // Its receiver runs first, and an argument that is no delegate.
                        if (argument.Parameter?.Ordinal != 0 && Unwrapped(argument.Value) is IAnonymousFunctionOperation or IDelegateCreationOperation)
                            continue;
                        if (Understood(argument.Value, compilation, _shared, inLambda: false) is { } why)
                            obstacles.Add(why + where);
                    }
                    return new Walked(Outcome.Decided, decides.IsProblemDetails ? ProblemWriterOrder.ServiceFirst : ProblemWriterOrder.MvcFirst);
                }

                if (HelperCall(step, model, collection) is { } call)
                {
                    if (helper is not null)
                    {
                        obstacles.Add($"{Describe(call.Syntax)} before AddProblemDetails(){where} is a method of the backend's own; a helper is followed one level deep only");
                        continue;
                    }
                    var followed = Follow(call, obstacles);
                    if (followed.Ended)
                        return followed;
                    continue;
                }

                var operation = model.GetOperation(step is ArrowExpressionClauseSyntax arrow ? arrow.Expression : step is ReturnStatementSyntax { Expression: { } returned } ? returned : step);
                if (operation is null)
                {
                    if (step is ReturnStatementSyntax { Expression: null })
                        continue;
                    obstacles.Add($"{Describe(step)} before AddProblemDetails(){where} is not understood");
                    continue;
                }
                // One obstacle a statement, the first of: not understood, handed on, not of a kind that is read.
                if (Understood(operation, compilation, _shared, inLambda: false) is { } notUnderstood)
                {
                    obstacles.Add(notUnderstood + where);
                }
                else if (EscapeOf(operation, root) is { } escape)
                {
                    // Into a variable, anything after it can register on it through that variable.
                    var stored = escape.Parent is IVariableInitializerOperation || (escape.Parent is ISimpleAssignmentOperation assigned && assigned.Value == escape);
                    obstacles.Add(Escaped(escape) + where + (stored ? NothingAfter : ""));
                    if (stored)
                        return Walked.Halted;
                }
                else if (Shape(operation, root) is { } shape)
                {
                    obstacles.Add(shape + where);
                }
                // A return ends the helper: what follows it does not run. Where the builder is created, it ends the program.
                if (step is ReturnStatementSyntax)
                {
                    // In a branch, the other branches go on: the if is read as any other statement.
                    if (helper is not null || branch)
                        return new Walked(Outcome.Returned);
                    obstacles.Add($"{Describe(step)} returns before AddProblemDetails(){NothingAfter}");
                    return Walked.Halted;
                }
            }
            return Walked.On;
        }

        /// <summary>
        /// The order an <c>if</c> with a final <c>else</c> decides (#396), the <c>else if</c> of a
        /// chain included, where every branch decides it by itself, as a walk of its statements by
        /// the same rules (also through a helper, where the walk follows one): every branch reaches a
        /// deciding call, or throws, and one at least decides. A branch that throws does not count
        /// only where nothing before its throw is an obstacle, no try with a catch encloses it and it
        /// is in no helper (otherwise its obstacle is named). Where the branches without obstacles of
        /// their own decide alike, that order; where not, an obstacle that names what each decides. The conditions must be
        /// understood and hand the builder on to nothing. Null where a branch does not decide (it
        /// runs to its end, returns, or reading cannot go on in it): the <c>if</c> is read as any
        /// other statement.
        /// </summary>
        private Walked? Branches(IfStatementSyntax statement, SemanticModel model, (ISymbol Symbol, ISymbol? Instance) collection, string? helper, List<string> obstacles)
        {
            var where = helper is null ? "" : $" (in {helper}())";
            var conditions = new List<ExpressionSyntax>();
            var branches = new List<(string Label, Walked Walked, List<string> Obstacles)>();
            var current = statement;
            var label = "if";
            while (true)
            {
                conditions.Add(current.Condition);
                branches.Add(Branch(label, current.Statement));
                switch (current.Else?.Statement)
                {
                    case IfStatementSyntax next:
                        label = $"else if ({Describe(next.Condition)})";
                        current = next;
                        continue;
                    case { } last:
                        branches.Add(Branch("else", last));
                        break;
                    default:
                        // An else if without a final else: one path decides nothing.
                        return null;
                }
                break;
            }
            // The builder handed on into a variable in a branch: nothing after it is read.
            if (branches.FindIndex(b => b.Walked.Outcome == Outcome.Halted) is var halted and >= 0)
            {
                foreach (var branch in branches.Take(halted + 1))
                    obstacles.AddRange(branch.Obstacles);
                return Walked.Halted;
            }
            if (branches.Any(b => b.Walked.Outcome is not (Outcome.Decided or Outcome.Threw)) || branches.All(b => b.Walked.Outcome == Outcome.Threw))
                return null;

            // In the order of the source: each condition, then its branch. A branch that throws
            // does not count, but what comes before its throw must be read as well (review of #396).
            var root = collection.Instance ?? collection.Symbol;
            for (var i = 0; i < branches.Count; i++)
            {
                if (i < conditions.Count)
                {
                    var condition = conditions[i];
                    var why = model.GetOperation(condition) is { } evaluated
                        ? Understood(evaluated, compilation, _shared, inLambda: false) ?? (EscapeOf(evaluated, root) is { } escape ? Escaped(escape) : null)
                        : $"{Describe(condition)} before AddProblemDetails() is not understood";
                    if (why is not null)
                        obstacles.Add(why + where);
                }
                obstacles.AddRange(branches[i].Obstacles);
            }
            var deciding = branches.Where(b => b.Walked.Outcome == Outcome.Decided).ToList();
            // A difference is said only between branches without obstacles of their own: the others name theirs.
            var orders = deciding.Where(b => b.Obstacles.Count == 0).Select(b => b.Walked.Order!.Value).Distinct().ToList();
            if (orders.Count > 1)
            {
                obstacles.Add($"the branches of if ({Describe(statement.Condition)}) decide the order differently ("
                    + string.Join("; ", branches.Where(b => b.Obstacles.Count == 0).Select(b => $"{b.Label}: {Said(b.Walked)}")) + $"){where}");
            }
            return new Walked(Outcome.Decided, orders.Count > 0 ? orders[0] : deciding[0].Walked.Order);

            (string, Walked, List<string>) Branch(string name, StatementSyntax body)
            {
                var found = new List<string>();
                IReadOnlyList<SyntaxNode> steps = body is BlockSyntax block ? [.. block.Statements] : [body];
                return (name, Walk(steps, model, collection, helper, found, branch: true), found);
            }

            static string Said(Walked walked) => walked.Outcome == Outcome.Threw
                ? "throws"
                : walked.Order == ProblemWriterOrder.ServiceFirst ? "AddProblemDetails() first" : "MVC first";
        }

        /// <summary>
        /// Whether the statement is in a <c>try</c> block with a <c>catch</c>, at any level of its
        /// method, local function, lambda or top-level statements: an exception thrown there can be
        /// caught, and what the catch does is not read.
        /// </summary>
        private static bool InTryWithCatch(SyntaxNode step)
        {
            for (var node = step; node.Parent is { } parent; node = parent)
            {
                if (parent is TryStatementSyntax @try && @try.Block == node && @try.Catches.Count > 0)
                    return true;
                if (parent is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax or CompilationUnitSyntax)
                    return false;
            }
            return false;
        }

        /// <summary>Whether the statement builds the host (<c>builder.Build()</c>), after which its services are read-only.</summary>
        private static bool Builds(SyntaxNode step, SemanticModel model)
            => Outside(step).OfType<InvocationExpressionSyntax>().Any(i => Name(i) == "Build"
                && model.GetSymbolInfo(i).Symbol is IMethodSymbol { Name: "Build" } build
                && build.ContainingType?.ToDisplayString() == Builder);

        /// <summary>The calls a call is made on, its receiver first: the chain before it.</summary>
        private static IEnumerable<IInvocationOperation> Receivers(IInvocationOperation call)
        {
            var chain = new List<IInvocationOperation>();
            var current = Unwrapped(call.Instance ?? call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0 && call.TargetMethod.IsExtensionMethod)?.Value ?? call);
            while (current is IInvocationOperation invocation && invocation != call)
            {
                chain.Add(invocation);
                current = Unwrapped(invocation.Instance ?? invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0 && invocation.TargetMethod.IsExtensionMethod)?.Value ?? invocation);
                if (current == invocation)
                    break;
            }
            chain.Reverse();
            return chain;
        }

        /// <summary>
        /// The call of an extension method of the source on <paramref name="collection"/> that
        /// the statement is, itself or at the end of a chain (<c>builder.Services.AddCors().AddApi()</c>).
        /// </summary>
        private (InvocationExpressionSyntax Syntax, IInvocationOperation Operation)? HelperCall(SyntaxNode step, SemanticModel model, (ISymbol Symbol, ISymbol? Instance) collection)
        {
            var expression = step switch
            {
                ExpressionStatementSyntax statement => statement.Expression,
                LocalDeclarationStatementSyntax { Declaration.Variables: [{ Initializer.Value: var value }] } => value,
                ReturnStatementSyntax { Expression: { } returned } => returned,
                ArrowExpressionClauseSyntax arrow => arrow.Expression,
                _ => null,
            };
            return expression is InvocationExpressionSyntax invocation && model.GetOperation(invocation) is IInvocationOperation operation
                ? HelperCall(operation, collection)
                : null;
        }

        /// <summary>The call of an extension method of the source on <paramref name="collection"/> that the operation is.</summary>
        private (InvocationExpressionSyntax Syntax, IInvocationOperation Operation)? HelperCall(IInvocationOperation operation, (ISymbol Symbol, ISymbol? Instance) collection)
        {
            if (operation.Syntax is not InvocationExpressionSyntax invocation
                || operation.TargetMethod is not { IsExtensionMethod: true } method
                || method.Parameters.FirstOrDefault()?.Type.ToDisplayString() != "Microsoft.Extensions.DependencyInjection.IServiceCollection"
                || !method.OriginalDefinition.DeclaringSyntaxReferences.Any(r => compilation.ContainsSyntaxTree(r.SyntaxTree))
                || operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is not { } receiver
                || Key(receiver.Value) is not { } key
                || !Same(key, collection))
            {
                return null;
            }
            return (invocation, operation);
        }

        /// <summary>
        /// Reads the body of the helper a statement calls, on its parameter: where it has one, and
        /// never assigns the parameter again. Where it is not followed, the reason is an obstacle,
        /// and the walk that called it goes on after the call.
        /// </summary>
        private Walked Follow((InvocationExpressionSyntax Syntax, IInvocationOperation Operation) call, List<string> obstacles)
        {
            var method = call.Operation.TargetMethod.OriginalDefinition;
            var name = method.Name;
            var declaration = (method.PartialImplementationPart ?? method).DeclaringSyntaxReferences
                .Select(r => r.GetSyntax()).OfType<MethodDeclarationSyntax>()
                .FirstOrDefault(d => d.Body is not null || d.ExpressionBody is not null);

            // A delegate it is handed can run in it before AddProblemDetails(), through a method of
            // the framework as well (List<T>.ForEach): such a call is not followed.
            var handed = call.Operation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal != 0 && a.ArgumentKind != ArgumentKind.DefaultValue
                && (a.Parameter?.Type.TypeKind == TypeKind.Delegate || IsExpressionTree(a.Parameter?.Type)
                    || Unwrapped(a.Value) is IAnonymousFunctionOperation or IDelegateCreationOperation or IMethodReferenceOperation));
            if (declaration is null)
                obstacles.Add($"{name}() has no body in the source");
            else if (handed is not null)
                obstacles.Add($"{Describe(call.Syntax)} hands {name}() a delegate ({handed.Parameter?.Name}), which it can run before AddProblemDetails(); a helper called with a delegate is not followed");
            // What the call evaluates before the body runs: its receiver and its other arguments.
            foreach (var argument in call.Operation.Arguments.Where(a => a != handed))
            {
                if (Understood(argument.Value, compilation, _shared, inLambda: false) is { } why)
                    obstacles.Add(why);
                else if (argument.Parameter?.Ordinal != 0 && Escapes(argument.Value, null) is { } escapes)
                    obstacles.Add(escapes);
            }
            if (declaration is null || handed is not null)
                return Walked.On;

            var model = compilation.GetSemanticModel(declaration.SyntaxTree);
            if (model.GetDeclaredSymbol(declaration) is not { Parameters: [var parameter, ..] })
            {
                obstacles.Add($"{name}() has no body in the source");
                return Walked.On;
            }
            if (AssignedAgain(parameter, declaration, model))
            {
                obstacles.Add($"{name}() assigns its parameter {parameter.Name} again");
                return Walked.On;
            }
            IReadOnlyList<SyntaxNode> steps = declaration.Body is { } block ? [.. block.Statements] : [declaration.ExpressionBody!];
            var walked = Walk(steps, model, (parameter, null), name, obstacles);
            // Its return ends it, not the walk that called it.
            return walked.Outcome == Outcome.Returned ? Walked.On : walked;
        }

        /// <summary>The nodes of a step outside its lambdas and local functions, which run elsewhere.</summary>
        private static IEnumerable<SyntaxNode> Outside(SyntaxNode step)
            => step.DescendantNodesAndSelf(n => n == step || n is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax));

        private static IOperation Unwrapped(IOperation operation)
        {
            while (operation is IConversionOperation conversion)
                operation = conversion.Operand;
            return operation;
        }

        /// <summary>
        /// Whether <paramref name="symbol"/>, a local or a parameter, is assigned in
        /// <paramref name="body"/> after its declaration, or handed out by reference.
        /// </summary>
        private static bool AssignedAgain(ISymbol symbol, SyntaxNode body, SemanticModel model)
        {
            foreach (var node in body.DescendantNodes())
            {
                var target = node switch
                {
                    AssignmentExpressionSyntax assignment => assignment.Left,
                    ArgumentSyntax { RefKindKeyword.RawKind: not 0 } argument => argument.Expression,
                    RefExpressionSyntax reference => reference.Expression,
                    _ => null,
                };
                if (target is not null && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(target).Symbol, symbol))
                    return true;
            }
            return false;
        }

        private static bool HasConditionalDirective(SyntaxNode node)
            => node.DescendantTrivia(descendIntoTrivia: true).Any(t => t.Kind() is SyntaxKind.IfDirectiveTrivia or SyntaxKind.ElifDirectiveTrivia or SyntaxKind.ElseDirectiveTrivia or SyntaxKind.EndIfDirectiveTrivia);
    }

    /// <summary>
    /// The step of a walk the call's chain is: an expression statement, a local declaration, a
    /// return statement, or the expression body of a method; null for anything else.
    /// </summary>
    private static SyntaxNode? StepOf(SyntaxNode call) => ChainTop(call).Parent switch
    {
        ExpressionStatementSyntax expression => expression,
        EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: LocalDeclarationStatementSyntax local } } } => local,
        ReturnStatementSyntax @return => @return,
        ArrowExpressionClauseSyntax { Parent: BaseMethodDeclarationSyntax } arrow => arrow,
        _ => null,
    };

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
    /// included): using the service does not change which writer it asks. Nor the methods of a
    /// database migration: they build a schema, and can be most of the calls of a backend, each of
    /// which would be bound (#431).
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
            foreach (var node in tree.GetRoot().DescendantNodes(n => n is not MethodDeclarationSyntax { Parent: ClassDeclarationSyntax declaring }
                || !IsMigration((model ??= compilation.GetSemanticModel(tree)).GetDeclaredSymbol(declaring))))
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

    /// <summary>Whether a class is a migration of Entity Framework Core, or the snapshot of its model.</summary>
    private static bool IsMigration(INamedTypeSymbol? type)
    {
        for (var current = type?.BaseType; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() is "Microsoft.EntityFrameworkCore.Migrations.Migration" or "Microsoft.EntityFrameworkCore.Infrastructure.ModelSnapshot")
                return true;
        }
        return false;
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
        return BodyOfStatement(statement);
    }

    /// <summary>
    /// The body a statement is a statement of: the block of a method or a constructor, the
    /// compilation unit of the top-level statements, or the block of a <c>try</c> that is a
    /// statement of one, without a filter on its catches; null for anything else. The statements
    /// of a try block run in order, as those of the body.
    /// </summary>
    private static SyntaxNode? BodyOfStatement(StatementSyntax statement) => statement.Parent switch
    {
        BlockSyntax { Parent: BaseMethodDeclarationSyntax } block => block,
        GlobalStatementSyntax { Parent: CompilationUnitSyntax unit } => unit,
        BlockSyntax { Parent: TryStatementSyntax @try } block when @try.Block == block && @try.Catches.All(c => c.Filter is null) && BodyOfStatement(@try) is not null => block,
        _ => null,
    };

    /// <summary>
    /// The statements that run before <paramref name="statement"/> in its body, and before the
    /// try whose block that is.
    /// </summary>
    private static IEnumerable<StatementSyntax> StatementsBefore(StatementSyntax statement)
    {
        if (BodyOfStatement(statement) is not { } body)
            return [];
        var statements = Statements(body);
        var here = statements.Take(statements.IndexOf(statement));
        return body.Parent is TryStatementSyntax @try ? StatementsBefore(@try).Concat(here) : here;
    }

    /// <summary>
    /// The suffix of a reason found after the builder is created, where AddProblemDetails() called
    /// directly after it, before what kept the order from being read, is read (#383).
    /// </summary>
    private const string Movable = "; AddProblemDetails() called directly after the builder is created, before that, is read";

    /// <summary>The suffix of <see cref="Movable"/> where the message names more than one obstacle, all after the builder (#396).</summary>
    private const string MovableAll = "; AddProblemDetails() called directly after the builder is created, before all of them, is read";

    /// <summary>
    /// What, before the builder is created, is not read, as said in a message (#383): there, only
    /// declarations of simple values (a constant, a string, a number, a bool, an enum) are read,
    /// since a statement before it can set what the creation reads, such as a hosting startup in
    /// the environment; empty where nothing is. One reason a statement, each statement in order (#396).
    /// </summary>
    private static IEnumerable<string> BeforeBirth(StatementSyntax birth, SemanticModel model, Compilation compilation, Dictionary<IAssemblySymbol, bool> shared)
    {
        const string Before = "before the builder is created";
        foreach (var statement in StatementsBefore(birth))
        {
            if (statement is LocalFunctionStatementSyntax)
                continue;
            if (model.GetOperation(statement) is not IVariableDeclarationGroupOperation declaration)
            {
                yield return $"{Describe(statement)} {Before} is not read there, where only declarations of simple values are: it can set what WebApplication.CreateBuilder() reads, such as a hosting startup";
                continue;
            }
            if (Understood(declaration, compilation, shared, inLambda: false, Before) is { } why)
            {
                yield return why;
                continue;
            }
            if (declaration.Declarations.SelectMany(d => d.Declarators)
                    .FirstOrDefault(d => d.GetVariableInitializer()?.Value is { } value && !IsSimpleValue(value)) is { } complex)
            {
                yield return $"{Describe(statement)} {Before} declares {complex.Symbol.Name}, which is no simple value";
            }
        }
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
    /// understood (<see cref="Understood"/>), as said in a message naming every obstacle (#396);
    /// null where everything is.
    /// </summary>
    private static string? WhatIsNotUnderstood(StatementSyntax birth, ISymbol builder, InvocationExpressionSyntax problemDetails, SyntaxNode body, SemanticModel model, Compilation compilation)
    {
        var shared = new Dictionary<IAssemblySymbol, bool>(SymbolEqualityComparer.Default);
        var statements = Statements(body);
        var from = statements.IndexOf(birth);
        var to = statements.IndexOf(StatementOf(problemDetails)!);

        // Before the builder, and its creation with its arguments and the rest of its statement.
        var before = BeforeBirth(birth, model, compilation, shared).ToList();
        if (model.GetOperation(birth) is not { } created)
            return Message([.. before, $"{Describe(birth)} is not understood{NothingAfter}"], []);
        if (Understood(created, compilation, shared, inLambda: false) is { } whyBirth)
            before.Add(whyBirth);
        var after = new List<string>();
        for (var i = from + 1; i < to; i++)
        {
            if (statements[i] is LocalFunctionStatementSyntax)
                continue;
            if (model.GetOperation(statements[i]) is not { } operation)
            {
                after.Add($"{Describe(statements[i])} before AddProblemDetails() is not understood");
                continue;
            }
            if ((Understood(operation, compilation, shared, inLambda: false) ?? Escapes(operation, builder) ?? Shape(operation, builder)) is { } why)
                after.Add(why);
            if (statements[i] is ReturnStatementSyntax)
            {
                after.Add($"{Describe(statements[i])} returns before AddProblemDetails(){NothingAfter}");
                return Message(before, after);
            }
        }
        // The other variables of its declaration are initialized in it as well.
        if (statements[to] is LocalDeclarationStatementSyntax { Declaration.Variables.Count: > 1 })
            after.Add($"{Describe(statements[to])} declares more than one variable, which SignWeave does not read around AddProblemDetails()");
        // In the statement of AddProblemDetails(), its receiver (builder.Services.AddCors().AddProblemDetails()).
        if (model.GetOperation(problemDetails) is not IInvocationOperation call || call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is not { } receiver)
            return Message([.. before, "AddProblemDetails() is not understood"], after);
        if (Understood(receiver.Value, compilation, shared, inLambda: false) is { } inChain)
            after.Add(inChain);
        return before.Count == 0 && after.Count == 0 ? null : Message(before, after);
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
    /// delegate, a local function, <c>dynamic</c>, code that does not compile and anything that runs
    /// code the source does not show (<see cref="RunsArbitraryCode"/>, in a lambda as well) are not understood,
    /// except reflection that only reads a name into a simple value (<see cref="ReadingReflection"/>, #396).
    /// In a lambda (options of a framework call, a factory), creating an object and reading a
    /// member of any assembly is understood, since it registers nothing; a call must still be
    /// understood.
    /// </summary>
    private static string? Understood(IOperation root, Compilation compilation, Dictionary<IAssemblySymbol, bool> shared, bool inLambda, string before = "before AddProblemDetails()")
    {
        HashSet<IOperation>? reads = null;
        foreach (var operation in root.DescendantsAndSelf())
        {
            var lambda = inLambda || InLambda(operation, root);
            string? why = operation switch
            {
                IInvalidOperation or IDynamicInvocationOperation or IDynamicMemberReferenceOperation or IDynamicObjectCreationOperation or IDynamicIndexerAccessOperation
                    => $"{Describe(operation.Syntax)} {before} is not understood",
                IInvocationOperation invocation => Call(invocation.TargetMethod, invocation),
                IObjectCreationOperation { Constructor: { } constructor } => lambda ? Arbitrary(constructor) : Member(constructor),
                IMethodReferenceOperation reference => Call(reference.Method, null),
                IPropertyReferenceOperation property => lambda ? Arbitrary(property.Property) : Member(property.Property),
                IFieldReferenceOperation field when !field.Field.IsConst => lambda ? Arbitrary(field.Field) : Member(field.Field),
                IEventReferenceOperation @event when !lambda => Member(@event.Event),
                IConversionOperation { OperatorMethod: { } conversion } => Call(conversion, null),
                IBinaryOperation { OperatorMethod: { } binary } => Call(binary, null),
                IUnaryOperation { OperatorMethod: { } unary } => Call(unary, null),
                _ => null,
            };
            if (why is not null)
                return why;

            string? Member(ISymbol symbol)
                => !IsSharedFramework(symbol.ContainingAssembly, compilation, shared)
                    ? $"{Describe(operation.Syntax)} {before} is code of the backend's own or of a package, not of the shared framework"
                    : Arbitrary(symbol);

            // Reflection and its relatives run code the source does not show, of any assembly;
            // reflection that only reads a name into a simple value does not (#396).
            string? Arbitrary(ISymbol symbol)
            {
                if (!RunsArbitraryCode(symbol) || (IsReadingReflection(symbol) && (reads ??= ReadingReflection(root)).Contains(operation)))
                    return null;
                // A call of the backend's own or of a package under it (a class of its own named
                // Assembly, Kiosk.Assembly.GetEntryAssembly(builder).Name) is said as what it is.
                if (operation.Descendants().OfType<IInvocationOperation>().FirstOrDefault(i => !IsSharedFramework(i.TargetMethod.ContainingAssembly, compilation, shared)) is { } own)
                    return $"{Describe(own.Syntax)} {before} is code of the backend's own or of a package, not of the shared framework";
                return $"{Describe(operation.Syntax)} {before} can run code the source does not show (reflection, Activator, System.Type, expression trees)";
            }

            string? Call(IMethodSymbol method, IInvocationOperation? invocation)
            {
                if (method.MethodKind is MethodKind.DelegateInvoke or MethodKind.LocalFunction or MethodKind.AnonymousFunction)
                    return $"{Describe(operation.Syntax)} {before} calls a delegate or a local function";
                if (!IsSharedFramework(method.ContainingAssembly, compilation, shared))
                    return $"{Describe(operation.Syntax)} {before} is code of the backend's own or of a package, not of the shared framework";
                if (Arbitrary(method) is { } arbitrary)
                    return arbitrary;
                return RegistersAnyService(method) ? $"{Describe(operation.Syntax)} {before} can register any service" : null;
            }
        }
        return null;
    }

    /// <summary>
    /// Whether a member of the shared framework runs code the source does not show, of any
    /// assembly, which can register anything: reflection (<c>System.Reflection</c>,
    /// <c>MethodBase.Invoke</c>, <c>Assembly.GetTypes</c>, <c>Assembly.Load…</c>), every method
    /// of <c>System.Type</c> (<c>GetMethod</c>, <c>InvokeMember</c>, <c>GetType(string)</c>),
    /// <c>Activator</c>, <c>AppDomain</c>, <c>AssemblyLoadContext</c>, <c>Delegate</c>
    /// (<c>DynamicInvoke</c>), <c>RuntimeHelpers</c> (<c>RunClassConstructor</c>) and expression
    /// trees (<c>System.Linq.Expressions</c>, <c>Compile</c>).
    /// </summary>
    private static bool RunsArbitraryCode(ISymbol symbol)
    {
        if (symbol.ContainingType is not { } type)
            return false;
        var name = type.OriginalDefinition.ToDisplayString();
        var ns = type.ContainingNamespace?.ToDisplayString() ?? "";
        return ns == "System.Reflection" || ns.StartsWith("System.Reflection.", StringComparison.Ordinal)
            || ns == "System.Runtime.Loader"
            || ns == "System.Linq.Expressions" || ns.StartsWith("System.Linq.Expressions.", StringComparison.Ordinal)
            || name is "System.Activator" or "System.AppDomain" or "System.Delegate" or "System.MulticastDelegate" or "System.Runtime.CompilerServices.RuntimeHelpers"
            || (name == "System.Type" && symbol is IMethodSymbol);
    }

    /// <summary>
    /// The members of reflection that only read where the program runs from, by containing type
    /// and name (#396): <c>Assembly.GetEntryAssembly()</c>, <c>Assembly.GetExecutingAssembly()</c>,
    /// <c>Assembly.GetName()</c>, <c>Assembly.FullName</c>, <c>Assembly.Location</c>,
    /// <c>AssemblyName.Name</c> and <c>AssemblyName.FullName</c>. They run no code of any
    /// assembly; everything else of <c>System.Reflection</c> stays on the deny-list.
    /// </summary>
    private static readonly HashSet<string> ReadingMembers = new(StringComparer.Ordinal)
    {
        "System.Reflection.Assembly.GetEntryAssembly", "System.Reflection.Assembly.GetExecutingAssembly", "System.Reflection.Assembly.GetName",
        "System.Reflection.Assembly.FullName", "System.Reflection.Assembly.Location",
        "System.Reflection.AssemblyName.Name", "System.Reflection.AssemblyName.FullName",
    };

    /// <summary>Whether a member is one of <see cref="ReadingMembers"/>, the methods without parameters.</summary>
    private static bool IsReadingReflection(ISymbol symbol)
        => symbol.ContainingType is { } type
            && ReadingMembers.Contains($"{type.OriginalDefinition.ToDisplayString()}.{symbol.Name}")
            && symbol is not IMethodSymbol { Parameters.Length: > 0 };

    /// <summary>
    /// The operations in <paramref name="root"/> of reflection that only reads, where its chain
    /// ends in a simple value (#396): <c>Assembly.GetEntryAssembly()?.GetName().Name</c>,
    /// <c>typeof(Program).Assembly.Location</c>, each a string, compared or handed on as one. An
    /// assembly or its name that is a value of its own (<c>var assembly = Assembly.GetEntryAssembly();</c>,
    /// an argument of a method) is not among them.
    /// </summary>
    private static HashSet<IOperation> ReadingReflection(IOperation root)
    {
        var reads = new HashSet<IOperation>();
        foreach (var operation in root.DescendantsAndSelf())
        {
            var chain = new List<IOperation>();
            if (!reads.Contains(operation) && IsSimpleType(operation.Type) && IsReadingChain(operation, chain))
                reads.UnionWith(chain);
        }
        return reads;

        // The chain down to its start, each of its operations put into chain.
        static bool IsReadingChain(IOperation operation, List<IOperation> chain)
        {
            chain.Add(operation);
            return operation switch
            {
                IConversionOperation { OperatorMethod: null } conversion => IsReadingChain(conversion.Operand, chain),
                IConditionalAccessOperation access => IsReadingChain(access.Operation, chain) && IsReadingChain(access.WhenNotNull, chain),
                // The value before the ?. it stands for.
                IConditionalAccessInstanceOperation instance => AccessOf(instance) is { } access && IsReadingChain(access.Operation, chain),
                IInvocationOperation { TargetMethod: var method, Arguments.Length: 0 } invocation when IsReadingReflection(method)
                    => invocation.Instance is not { } on ? method.IsStatic : IsReadingChain(on, chain),
                IPropertyReferenceOperation { Property: var property, Instance: { } on } when IsReadingReflection(property) => IsReadingChain(on, chain),
                // typeof(Program).Assembly.
                IPropertyReferenceOperation { Property: { Name: "Assembly", ContainingType: { } type }, Instance: ITypeOfOperation }
                    when type.ToDisplayString() == "System.Type" => true,
                _ => false,
            };
        }

        // The conditional access whose WhenNotNull the instance is in: a?.b?.c.
        static IConditionalAccessOperation? AccessOf(IConditionalAccessInstanceOperation instance)
        {
            IOperation current = instance;
            while (current.Parent is { } parent)
            {
                if (parent is IConditionalAccessOperation access && access.WhenNotNull == current)
                    return access;
                current = parent;
            }
            return null;
        }
    }

    /// <summary>
    /// The types through which services can be registered: the builder, its host builders, the
    /// service collection and MVC's builders.
    /// </summary>
    private static bool IsSurface(ITypeSymbol? type)
    {
        if (type is null)
            return false;
        static bool Is(ITypeSymbol t) => t.OriginalDefinition.ToDisplayString() is "Microsoft.AspNetCore.Builder.WebApplicationBuilder"
            or "Microsoft.Extensions.Hosting.IHostApplicationBuilder" or "Microsoft.Extensions.Hosting.IHostBuilder" or "Microsoft.AspNetCore.Hosting.IWebHostBuilder"
            or "Microsoft.Extensions.DependencyInjection.IServiceCollection" or "Microsoft.Extensions.DependencyInjection.IMvcBuilder" or "Microsoft.Extensions.DependencyInjection.IMvcCoreBuilder";
        return Is(type) || type.AllInterfaces.Any(Is);
    }

    /// <summary>The end of the chain an operation is the receiver of: <c>builder</c> in <c>builder.Services.AddCors()</c> ends at <c>AddCors()</c>.</summary>
    private static IOperation ChainEnd(IOperation operation)
    {
        var current = operation;
        while (current.Parent is { } parent)
        {
            if (parent is IConversionOperation
                || (parent is IPropertyReferenceOperation property && property.Instance == current)
                || (parent is IInvocationOperation invocation && invocation.Instance == current))
            {
                current = parent;
            }
            else if (parent is IArgumentOperation { Parameter.Ordinal: 0, Parent: IInvocationOperation { TargetMethod.IsExtensionMethod: true } extension })
            {
                current = extension;
            }
            else
            {
                break;
            }
        }
        return current;
    }

    /// <summary>
    /// Where an operation hands the builder, its services or another surface of registration
    /// (<see cref="IsSurface"/>) to anything but the chain of calls it is the receiver of, as said
    /// in a message: as an argument, an element, or into a variable; null where it does not. With
    /// <paramref name="root"/>, the references of that local or parameter are followed; without,
    /// every value of such a type.
    /// </summary>
    private static string? Escapes(IOperation operation, ISymbol? root)
        => EscapeOf(operation, root) is { } end ? Escaped(end) : null;

    /// <summary>The message of a surface of registration handed on (<see cref="EscapeOf"/>).</summary>
    private static string Escaped(IOperation end) => $"{Describe(end.Syntax)} before AddProblemDetails() is handed on, where code can register anything on it";

    /// <summary>The end of the chain that hands a surface of registration on (<see cref="Escapes"/>), or null.</summary>
    private static IOperation? EscapeOf(IOperation operation, ISymbol? root)
    {
        foreach (var node in operation.DescendantsAndSelf())
        {
            var anchor = root is null
                ? IsSurface(node.Type) && node is ILocalReferenceOperation or IParameterReferenceOperation or IPropertyReferenceOperation or IFieldReferenceOperation or IInvocationOperation
                : (node is ILocalReferenceOperation local && SymbolEqualityComparer.Default.Equals(local.Local, root))
                  || (node is IParameterReferenceOperation parameter && SymbolEqualityComparer.Default.Equals(parameter.Parameter, root));
            if (!anchor)
                continue;
            var end = ChainEnd(node);
            if (!IsSurface(end.Type) || (root is not null && end == operation) || end.Parent is null or IExpressionStatementOperation or IReturnOperation or IBlockOperation)
                continue;
            return end;
        }
        return null;
    }

    /// <summary>
    /// Whether a statement before the deciding call is of a kind that is read, as said in a
    /// message where it is not (#383): a call on the builder or its services
    /// (<paramref name="root"/>: the builder, or the collection a helper is handed), itself or in
    /// a chain, or an assignment to a member of it; a declaration of a simple value (a constant, a
    /// string, a number, a <c>bool</c>, an enum, or a delegate that is not called); an
    /// <c>if</c> of such statements; and in a helper <c>return</c>. What each does must be
    /// understood as well (<see cref="Understood"/>, <see cref="Escapes"/>).
    /// </summary>
    private static string? Shape(IOperation operation, ISymbol root)
    {
        switch (operation)
        {
            case IExpressionStatementOperation { Operation: IThrowOperation }:
                return null;
            case IExpressionStatementOperation statement:
                return OnRoot(statement.Operation);
            case IVariableDeclarationGroupOperation group:
                foreach (var declarator in group.Declarations.SelectMany(d => d.Declarators))
                {
                    if (declarator.GetVariableInitializer()?.Value is { } value && !IsSimpleValue(value))
                        return $"{Describe(operation.Syntax)} before AddProblemDetails() declares {declarator.Symbol.Name}, which is no simple value";
                }
                return null;
            case IConditionalOperation { WhenTrue: var yes, WhenFalse: var no } when operation.Syntax is IfStatementSyntax:
                return Shape(yes, root) ?? (no is null ? null : Shape(no, root));
            case IBlockOperation block:
                return block.Operations.Select(o => Shape(o, root)).FirstOrDefault(w => w is not null);
            case IReturnOperation { ReturnedValue: var returned }:
                return returned is null ? null : OnRoot(returned);
            case IThrowOperation:
                // Registers nothing: what follows runs only where it does not throw.
                return null;
            case { Syntax: not StatementSyntax }:
                return OnRoot(operation);
            default:
                return $"{Describe(operation.Syntax)} before AddProblemDetails() is a statement of a kind that is not read there (a call on the builder or its services, a declaration of a simple value, an if)";
        }

        string? OnRoot(IOperation expression)
        {
            var value = expression is IAssignmentOperation assignment ? assignment.Target : expression;
            return Rooted(value) ? null : $"{Describe(expression.Syntax)} before AddProblemDetails() is no call on the builder or its services";
        }

        bool Rooted(IOperation value)
        {
            while (true)
            {
                while (value is IConversionOperation conversion)
                    value = conversion.Operand;
                switch (value)
                {
                    case IInvocationOperation { Instance: { } instance }:
                        value = instance;
                        continue;
                    case IInvocationOperation { TargetMethod.IsExtensionMethod: true } extension when extension.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0) is { } receiver:
                        value = receiver.Value;
                        continue;
                    case IPropertyReferenceOperation { Instance: { } owner }:
                        value = owner;
                        continue;
                    case ILocalReferenceOperation local:
                        return SymbolEqualityComparer.Default.Equals(local.Local, root);
                    case IParameterReferenceOperation parameter:
                        return SymbolEqualityComparer.Default.Equals(parameter.Parameter, root);
                    default:
                        return false;
                }
            }
        }

    }

    /// <summary>A constant, a string, a number, a <c>bool</c>, a <c>char</c>, an enum (or one of them nullable), or a delegate that is not called.</summary>
    private static bool IsSimpleValue(IOperation value)
    {
        while (value is IConversionOperation { Operand: var operand } conversion && conversion.Type?.TypeKind != TypeKind.Delegate)
            value = operand;
        return value.ConstantValue.HasValue || value is IAnonymousFunctionOperation or IDelegateCreationOperation || IsSimpleType(value.Type);
    }

    /// <summary>A string, a number, a <c>bool</c>, a <c>char</c>, an enum, or one of them nullable.</summary>
    private static bool IsSimpleType(ITypeSymbol? type)
    {
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
            type = nullable.TypeArguments[0];
        return type is not null && (type.TypeKind == TypeKind.Enum || type.SpecialType is SpecialType.System_String or SpecialType.System_Boolean or SpecialType.System_Char
            or SpecialType.System_Byte or SpecialType.System_SByte or SpecialType.System_Int16 or SpecialType.System_UInt16 or SpecialType.System_Int32 or SpecialType.System_UInt32
            or SpecialType.System_Int64 or SpecialType.System_UInt64 or SpecialType.System_Single or SpecialType.System_Double or SpecialType.System_Decimal);
    }

    /// <summary>Whether a type is an expression tree, <c>Expression&lt;TDelegate&gt;</c>.</summary>
    private static bool IsExpressionTree(ITypeSymbol? type)
        => type?.OriginalDefinition.ToDisplayString() == "System.Linq.Expressions.Expression<TDelegate>";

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
        {
            // TryAddSingleton<KioskOptions>(), RemoveAll<IFoo>(): the service type is seen. A
            // descriptor or a Type as an argument (TryAddEnumerable, Replace, TryAdd(…)) says nothing.
            return method.Parameters.Any(p => p.Type.ToDisplayString() is "System.Type" or "Microsoft.Extensions.DependencyInjection.ServiceDescriptor"
                    || p.Type is INamedTypeSymbol { TypeArguments: [{ } item] } && item.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.ServiceDescriptor")
                || method.TypeArguments is not [var seen, ..]
                || seen is ITypeParameterSymbol
                || seen.ToDisplayString() is WriterInterface or ServiceInterface;
        }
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
