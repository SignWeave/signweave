using Microsoft.CodeAnalysis;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Mutable map of <see cref="INamedTypeSymbol"/> to a stable <see cref="TypeId"/>,
/// plus a registry of completed <see cref="TypeDefinition"/>s.
/// </summary>
internal sealed class TypeRegistry
{
    /// <summary>
    /// The REST surface's property naming policy, which names a member without a wire name of its
    /// own where two response bodies are compared (<see cref="WireForms"/>, #273).
    /// </summary>
    public NamingConvention RestPropertyNaming { get; set; } = NamingConvention.AsWritten;

    /// <summary>
    /// The server may leave <c>errors</c> out of a validation problem it answers: an operation of
    /// the client returns <c>TypedResults.ValidationProblem</c> from a controller action of a
    /// backend that calls <c>AddProblemDetails()</c> (#343), or answers an empty 400 next to the
    /// 400 of model validation, which status code pages fill with a problem without them (#345).
    /// <see cref="WellKnownTypes"/> then defines the member optional in
    /// <c>HttpValidationProblemDetails</c>, which <c>ValidationProblemDetails</c> derives from.
    /// One flag for the client, as the types are one.
    /// </summary>
    public bool ValidationErrorsMayBeOmitted { get; set; }

    /// <summary>
    /// The references to a validation problem in a response arm whose answer may arrive without
    /// <c>errors</c>: the arm of an operation that returns <c>TypedResults.ValidationProblem</c>
    /// under the ProblemDetails service (#343). Everywhere else the member is on the wire, also
    /// where <see cref="ValidationErrorsMayBeOmitted"/> makes it optional in the type, and
    /// <see cref="BodyForms"/> takes it as evidence that tells the forms of an arm apart. By
    /// reference, as <see cref="ProblemJson"/>.
    /// </summary>
    public HashSet<TypeRef> ValidationErrorsMissing { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The <c>ProblemDetails</c> subclasses of the backend whose own members the server may leave
    /// out (#352): the body of an arm of an operation that can answer through the problem writer
    /// (<c>ProblemHttpResult</c>, <c>TypedResults.Problem</c>, <c>Results.Problem</c>) in a backend
    /// that calls <c>AddProblemDetails()</c>. <see cref="ProblemSubclassMembers"/> makes the members
    /// they and their bases declare beyond the framework's types optional.
    /// </summary>
    public HashSet<TypeId> ProblemMembersDropped { get; } = [];

    /// <summary>
    /// The references to a subclass of <see cref="ProblemMembersDropped"/> in a response arm whose
    /// answer may arrive without its own members (#352). Everywhere else the members are on the
    /// wire, also where the type has them optional, and <see cref="BodyForms"/> takes them as
    /// evidence that tells the forms of an arm apart. By reference, as <see cref="ProblemJson"/>.
    /// </summary>
    public HashSet<TypeRef> ProblemMembersMissing { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The references to the default error body of an error status declared without a type
    /// (<c>[ProducesResponseType(400)]</c>, a global filter or a convention without one; ADR 0019):
    /// the framework's problem, which covers the validation problem of model validation as well, so
    /// <see cref="ValidationArms"/> keeps such an arm as declared (#358). By reference, as <see cref="ProblemJson"/>.
    /// </summary>
    public HashSet<TypeRef> UntypedErrorBodies { get; } = new(ReferenceEqualityComparer.Instance);

    private readonly Dictionary<string, TypeId> _idsByDisplayName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TypeDefinition> _definitionsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, INamedTypeSymbol> _symbolsById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<SignWeaveDiagnostic>> _diagnosticsById = new(StringComparer.Ordinal);

    private static readonly SymbolDisplayFormat FullyQualifiedFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    public TypeId GetOrCreateId(INamedTypeSymbol symbol)
    {
        var openSymbol = symbol.OriginalDefinition;
        var display = openSymbol.ToDisplayString(FullyQualifiedFormat);

        if (_idsByDisplayName.TryGetValue(display, out var existing))
            return existing;

        var id = new TypeId(display);
        _idsByDisplayName[display] = id;
        _symbolsById[id.Value] = openSymbol;
        return id;
    }

    /// <summary>
    /// What model binding says about members of the records it binds as query objects (#242),
    /// each by its record's id and its field's name. The type graph is walked with the
    /// serializer's rules, which read none of it; <see cref="TypeDirectionAnalysis"/> applies it.
    /// <list type="bullet">
    ///   <item><see cref="BindingRequired"/>: a request without the key is refused
    ///   (<c>[BindRequired]</c>).</item>
    ///   <item><see cref="BoundNotNull"/>: the member is explicitly required and nullable; a
    ///   client cannot send a null in a query, so its type there has none.</item>
    ///   <item><see cref="NeverBound"/>: the binder does not read the member (<c>[BindNever]</c>).</item>
    ///   <item><see cref="BoundDefault"/>: a value that the binder leaves at its default when
    ///   the key is missing, and nothing refuses that (#262): a member of a value type that is
    ///   not nullable, without <c>[BindRequired]</c> and without the <c>required</c> modifier.</item>
    ///   <item><see cref="KeyDemanded"/>: an object member whose initializer creates it without
    ///   arguments (<c>= new()</c>), and whose type has a member the server demands once the object
    ///   exists (#294). A request without any key under it is refused, so the member is required.</item>
    /// </list>
    /// </summary>
    public HashSet<(string Record, string Field)> BindingRequired { get; } = [];

    /// <inheritdoc cref="BindingRequired"/>
    public HashSet<(string Record, string Field)> KeyDemanded { get; } = [];

    /// <inheritdoc cref="BindingRequired"/>
    public HashSet<(string Record, string Field)> BoundNotNull { get; } = [];

    /// <inheritdoc cref="BindingRequired"/>
    public HashSet<(string Record, string Field)> NeverBound { get; } = [];

    /// <inheritdoc cref="BindingRequired"/>
    public HashSet<(string Record, string Field)> BoundDefault { get; } = [];

    /// <summary>
    /// The members of a query object or a form object whose type is a record of the model that
    /// parses itself (#315): model binding reads them from one text, which the client sends as a
    /// <c>string</c>. <see cref="TypeDirectionAnalysis"/> decides per record what the client's
    /// type has for them.
    /// </summary>
    public HashSet<(string Record, string Field)> SentAsText { get; } = [];

    /// <summary>
    /// The members of <see cref="SentAsText"/> whose record is never a JSON payload a client
    /// sends: the request shape has them as a <c>string</c> (<see cref="FieldShape.IsSentAsText"/>).
    /// </summary>
    public HashSet<(string Record, string Field)> TextFields { get; } = [];

    /// <summary>
    /// The members of <see cref="SentAsText"/> that earlier versions sent member by member, as an
    /// object: a type whose converter only a base class declares. Such a field keeps its place in
    /// the client's type (<see cref="FieldShape.IsAddedForText"/> stays false).
    /// </summary>
    public HashSet<(string Record, string Field)> TextInPlace { get; } = [];

    /// <summary>
    /// The members of <see cref="SentAsText"/> the server refuses a request without (#315,
    /// <c>NestedMemberBindingTests</c>): <c>[BindRequired]</c>, or null without the key and
    /// demanded by <c>[Required]</c> or a reference annotated as never null.
    /// </summary>
    public HashSet<(string Record, string Field)> TextDemanded { get; } = [];

    /// <summary>
    /// The enums with a <c>[TypeConverter]</c> of their own, each with the converter's name
    /// (#311). Model binding reads such an enum through the converter, which may read neither
    /// the member name nor the number a client sends (<see cref="EnumTextCheck"/>).
    /// </summary>
    public Dictionary<TypeId, string> EnumTypeConverters { get; } = [];

    /// <summary>
    /// The form fields that are optional only because form binding leaves a missing value at its
    /// default (#262), each with the DTO it comes from. Such a field is required after all where
    /// the DTO is a JSON body as well; <see cref="TypeDirectionAnalysis"/> decides it.
    /// </summary>
    public Dictionary<RestFormField, TypeId> FormFieldDefaults { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>
    /// The body types, as the instances an arm holds, that the framework writes itself and always
    /// as <c>application/problem+json</c> (#269, <c>ProblemContentTypeTests</c>): the
    /// <c>ProblemDetails</c> of the client error mapping and of status code pages, the default
    /// error body of an annotation, the automatic validation response and a
    /// <c>ValidationProblem</c>. A <c>ProblemDetails</c> an action returns in a typed result is
    /// written as <c>application/json</c> and is not among them. <see cref="BodyForms"/> reads it.
    /// </summary>
    public HashSet<TypeRef> ProblemJson { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The diagnostic subject of each operation (<c>Orders.Get</c>), by its list of responses.</summary>
    public Dictionary<IReadOnlyList<RestResponse>, string> OperationLabels { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>A reference the framework writes as <c>application/problem+json</c> (<see cref="ProblemJson"/>).</summary>
    public TypeRef Problem(TypeRef type)
    {
        ProblemJson.Add(type);
        return type;
    }

    /// <summary>The (open) symbol an id was created for, so a missing definition can be explained.</summary>
    public INamedTypeSymbol? SymbolFor(TypeId id) => _symbolsById.GetValueOrDefault(NameOf(id));

    /// <summary>
    /// The id a reference to a collection class that holds itself has (#467). No definition ever
    /// has it, so <see cref="DanglingReferences"/> makes the reference the any-type and reports it,
    /// also where the class has a record for another reason, as a variant or a base.
    /// </summary>
    public TypeId EndlessId(INamedTypeSymbol symbol) => new(GetOrCreateId(symbol).Value + Endless);

    /// <summary>Whether the id is one of <see cref="EndlessId"/>.</summary>
    public static bool IsEndless(TypeId id) => id.Value.EndsWith(Endless, StringComparison.Ordinal);

    /// <summary>The name of the type the id stands for.</summary>
    public static string NameOf(TypeId id) => IsEndless(id) ? id.Value[..^Endless.Length] : id.Value;

    // A display name has no backtick.
    private const string Endless = "`endless";

    /// <summary>Every (open) symbol an id was created for: the types the walk reached.</summary>
    public IEnumerable<INamedTypeSymbol> Symbols => _symbolsById.Values;

    public bool IsDefined(TypeId id) => _definitionsById.ContainsKey(id.Value);

    /// <summary>The definition registered for an id, or null when the model has none for it.</summary>
    public TypeDefinition? DefinitionFor(TypeId id) => _definitionsById.GetValueOrDefault(id.Value);

    public void Register(TypeDefinition definition)
    {
        _definitionsById[definition.Id.Value] = definition;
    }

    /// <summary>Remembers what was reported while the type of <paramref name="id"/> was built.</summary>
    public void NoteDiagnostics(TypeId id, IReadOnlyCollection<SignWeaveDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return;

        if (!_diagnosticsById.TryGetValue(id.Value, out var noted))
            _diagnosticsById[id.Value] = noted = [];
        noted.AddRange(diagnostics);
    }

    /// <summary>What was noted for the type of <paramref name="id"/> while it was built.</summary>
    public IReadOnlyList<SignWeaveDiagnostic> DiagnosticsFor(TypeId id)
        => _diagnosticsById.TryGetValue(id.Value, out var noted) ? noted : [];

    /// <summary>
    /// Notes <paramref name="diagnostics"/> for the type of <paramref name="id"/> in place of what
    /// was noted before, because the type was built again (ADR 0036). Returns what was noted before.
    /// </summary>
    public IReadOnlyList<SignWeaveDiagnostic> ReplaceDiagnostics(TypeId id, IReadOnlyList<SignWeaveDiagnostic> diagnostics)
    {
        var before = _diagnosticsById.Remove(id.Value, out var noted) ? noted : [];
        if (diagnostics.Count > 0)
            _diagnosticsById[id.Value] = [.. diagnostics];
        return before;
    }

    /// <summary>
    /// Takes a definition out again, because nothing emitted references it (#176). Returns the
    /// diagnostics noted for it, which are about a type the model no longer has.
    /// </summary>
    public IReadOnlyList<SignWeaveDiagnostic> Remove(TypeId id)
    {
        _definitionsById.Remove(id.Value);
        return _diagnosticsById.Remove(id.Value, out var noted) ? noted : [];
    }

    /// <summary>
    /// Returns all registered definitions, sorted by id for deterministic output.
    /// </summary>
    public IReadOnlyList<TypeDefinition> SnapshotOrdered()
        => _definitionsById.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .ToList();
}
