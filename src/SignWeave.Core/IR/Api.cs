namespace SignWeave.Core.IR;

// ── REST ──

/// <summary>A REST controller as an addressable resource group.</summary>
public sealed record RestResource
{
    public required string Name { get; init; }

    /// <summary>Prefix from <c>[Route("...")]</c> at the controller level.</summary>
    public required string RoutePrefix { get; init; }

    public required IReadOnlyList<RestOperation> Operations { get; init; }

    public required FilterMetadata Filter { get; init; }
}

public sealed record RestOperation
{
    public required string Name { get; init; }

    public required RestMethod Method { get; init; }

    /// <summary>
    /// Whether the operation is a query or a mutation (ADR 0039): <c>[ClientQuery]</c> or
    /// <c>[ClientMutation]</c> on the action, else a pattern of <c>operations</c> in
    /// <c>signweave.yaml</c>, else what <see cref="Method"/> says
    /// (<see cref="OperationKinds.ByMethod"/>). Where it is not set, it is what the method says.
    /// </summary>
    public OperationKind Kind
    {
        get => _kind ?? OperationKinds.ByMethod(Method);
        init => _kind = value;
    }

    private readonly OperationKind? _kind;

    /// <summary>
    /// Path relative to the resource prefix, e.g. <c>"history/{roomId}"</c> — or, when it starts with
    /// <c>/</c>, an absolute path that replaces the prefix (an action template starting with
    /// <c>/</c> or <c>~/</c> in ASP.NET attribute routing), e.g. <c>"/orders/{id}/note"</c>.
    /// </summary>
    public required string Path { get; init; }

    public required IReadOnlyList<RestParameter> Parameters { get; init; }

    public RestBody? Body { get; init; }

    /// <summary>A <c>multipart/form-data</c> body (ADR 0026); set instead of <see cref="Body"/>.</summary>
    public RestForm? Form { get; init; }

    public required IReadOnlyList<RestResponse> Responses { get; init; }

    public string? XmlDoc { get; init; }

    /// <summary>Set when the source action is <c>[Obsolete]</c>.</summary>
    public Obsolescence? Obsolete { get; init; }

    /// <summary>
    /// What calling the operation requires (ADR 0018, addendum of #266): the authorization
    /// attributes of the action, the controller and its base classes, a
    /// <c>MapControllers().RequireAuthorization(…)</c> convention, else the app's fallback policy
    /// (ADR 0032). Null where it requires nothing: the operation is <b>anonymous</b>, which is
    /// exactly when no 401 arm is derived from authorization for it. The derived 401 and 403
    /// arms are made from this value: 401 where it is set, 403 as well where it has
    /// <see cref="Authorization.Requirements"/>.
    /// </summary>
    public Authorization? Authorization { get; init; }

    /// <summary>
    /// Whether the action visibly streams its response (#268, <c>SW2019</c>). No client can call
    /// such an operation; the TypeScript family gives it a member that has only its URL (#272,
    /// addendum of ADR 0021). It carries what forms the URL, its path and query parameters, and
    /// nothing else: no body, form, header or cookie parameter, no response and no authorization.
    /// A target that has no URL member for an operation leaves it out.
    /// </summary>
    public bool IsStreaming { get; init; }

    public required FilterMetadata Filter { get; init; }
}

/// <summary>
/// What an operation does to the server's state (ADR 0039). The HTTP method is only the default:
/// an action that only reads may take a POST, and a GET may change something.
/// </summary>
public enum OperationKind
{
    /// <summary>The operation only reads: a client may send it again by itself, and keep and share its result.</summary>
    Query,

    /// <summary>The operation changes something: a client sends it when the caller asks, once.</summary>
    Mutation,
}

/// <summary>The default classification of operations (ADR 0039).</summary>
public static class OperationKinds
{
    /// <summary>
    /// What the HTTP method says: the safe methods <c>GET</c>, <c>HEAD</c> and <c>OPTIONS</c> are
    /// queries, every other method is a mutation.
    /// </summary>
    public static OperationKind ByMethod(RestMethod method)
        => method is RestMethod.Get or RestMethod.Head or RestMethod.Options ? OperationKind.Query : OperationKind.Mutation;

    /// <summary>
    /// Whether a client's cache can keep the operation's result under a key made of its
    /// parameters (ADR 0041): not where the operation streams its response, answers a success
    /// with a file, or takes a file (a form field that is a file or a collection of files, or a
    /// whole form). The TanStack Query building blocks give such a query no entry.
    /// </summary>
    public static bool IsCacheable(RestOperation operation)
        => !operation.IsStreaming
            && !operation.Responses.Any(r => r.StatusCode is >= 200 and < 300 && r.BodyTypes.Any(t => t is BinaryRef))
            && operation.Form is not { IsRaw: true }
            && !(operation.Form?.Fields ?? []).Any(f => HasFile(f.Type))
            && !operation.Parameters.Any(p => HasFile(p.Type) || (p.QueryMembers is { } members && HasFile(members)));

    private static bool HasFile(TypeRef type) => type switch
    {
        BinaryRef => true,
        ArrayTypeRef array => HasFile(array.Element),
        ListTypeRef list => HasFile(list.Element),
        _ => false,
    };

    private static bool HasFile(IReadOnlyList<RestQueryMember> members)
        => members.Any(m => HasFile(m.Type) || (m.Members is { } nested && HasFile(nested)));
}

/// <summary>What a client method of an operation returns (ADR 0013; ADR 0038, addendum of #269).</summary>
public static class RestResults
{
    /// <summary>
    /// Whether the method returns a status-discriminated result, and not its body itself. A
    /// method returns its body itself only where the operation has exactly one success form and
    /// no other arm: one arm, of a status below 400, with at most one body, where a file counts as
    /// the form of its arm (an arm with a file is read as a file, whatever else it declares).
    /// Several arms, an only arm that is an error status (which a bare value would throw for on
    /// every call), and an only arm with several bodies and no file (which a bare value has no
    /// place to tell apart) make a result.
    /// </summary>
    public static bool IsResult(RestOperation operation)
        => operation.Responses.Count >= 2
            || operation.Responses is [{ StatusCode: >= 400 }]
            || (operation.Responses is [{ BodyTypes.Count: >= 2 } only] && !only.BodyTypes.Any(t => t is BinaryRef));
}

public enum RestMethod
{
    Get,
    Post,
    Put,
    Patch,
    Delete,
    Head,
    Options,
}

public sealed record RestParameter
{
    /// <summary>The parameter's name in the action, which names it in the client method too.</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The name model binding reads the parameter under when an attribute gives it another one
    /// than <see cref="Name"/> (<c>[FromQuery(Name = …)]</c>, <c>[FromRoute(Name = …)]</c>,
    /// <c>[FromHeader(Name = …)]</c>, <c>[ModelBinder(Name = …)]</c>; #209): the query key, the
    /// route placeholder or the header. Null when it is <see cref="Name"/>. A client sends the
    /// value under <c>BinderName ?? Name</c>.
    /// </summary>
    public string? BinderName { get; init; }

    /// <summary>
    /// For a parameter that is not a path parameter: the name of a route placeholder no path
    /// parameter fills and that has this parameter's name or binder name (#209). The request
    /// does not reach the route without a value there, so a client writes the parameter's value
    /// into that placeholder besides sending it where the action reads it. Null otherwise.
    /// </summary>
    public string? FillsPlaceholder { get; init; }

    public required TypeRef Type { get; init; }

    public required RestParameterLocation Location { get; init; }

    /// <summary>
    /// Whether the server refuses a request without the parameter's key (#275): a collection in the
    /// query with <c>[BindRequired]</c>. A client cannot send an empty collection, which is no key,
    /// so it refuses an empty one where this is set. Any other collection parameter is an empty one
    /// without its key.
    /// </summary>
    public bool IsRefusedWithoutKey { get; init; }

    public bool IsRequired { get; init; }

    /// <summary>
    /// Orthogonal to <see cref="IsRequired"/> — same two-axes rationale as
    /// <see cref="FieldShape.IsNullable"/>.
    /// </summary>
    public bool IsNullable { get; init; }

    public object? DefaultValue { get; init; }

    /// <summary>
    /// What the action's <c>&lt;param&gt;</c> says about the parameter, as plain text, or null
    /// (ADR 0044). The TypeScript family writes it on the member of the method's params object.
    /// </summary>
    public string? XmlDoc { get; init; }

    /// <summary>
    /// Set for a query object (ADR 0031): an object the action binds from the query with
    /// <c>[FromQuery]</c>. The parameter stays one parameter of the client method, typed by
    /// <see cref="Type"/>; the client sends one query value per member listed here, and nothing
    /// under the parameter's own name. Null for a parameter that is one value.
    /// </summary>
    public IReadOnlyList<RestQueryMember>? QueryMembers { get; init; }

    /// <summary>
    /// The members of <see cref="QueryMembers"/> are sent as the fields of a form body, under the
    /// same keys, and not in the query (#230): an object that names no source, on a controller
    /// without <c>[ApiController]</c> and a method that has a body. Model binding reads a form
    /// like the query, and before it. False for a query object.
    /// </summary>
    public bool MembersInForm { get; init; }
}

/// <summary>
/// One member of a query object (ADR 0031): a field of the object's record and the query key
/// model binding reads it from. A member is a value, a collection of values, or a nested object
/// with <see cref="Members"/> of its own. Members a flat query cannot carry are not listed.
/// </summary>
public sealed record RestQueryMember
{
    /// <summary>The <see cref="FieldShape.Name"/> of the field on the record that holds the member.</summary>
    public required string Field { get; init; }

    /// <summary>
    /// The whole query key, as model binding reads it: the property name or its explicit binder
    /// name, behind the keys of the objects around it and behind the parameter's prefix where it
    /// needs one, e.g. <c>Page</c>, <c>Sort.Field</c>, <c>filter.Page</c>. It is not the JSON
    /// wire name. For a nested object it is the prefix of its members' keys.
    /// </summary>
    public required string Key { get; init; }

    public required TypeRef Type { get; init; }

    /// <summary>Whether the member may be null in the object the caller passes; a null member is not sent.</summary>
    public bool IsNullable { get; init; }

    /// <summary>The members of a nested object; null for a value or a collection of values.</summary>
    public IReadOnlyList<RestQueryMember>? Members { get; init; }

    /// <summary>
    /// Whether the server refuses a request without the member's key (#275), as on
    /// <see cref="RestFormField.IsRefusedWithoutKey"/>.
    /// </summary>
    public bool IsRefusedWithoutKey { get; init; }
}

public enum RestParameterLocation
{
    Path,
    Query,
    Header,
    Cookie,
}

public sealed record RestBody
{
    public required TypeRef Type { get; init; }

    public required string ContentType { get; init; }

    /// <summary>
    /// Whether the server accepts a request without a body (ADR 0002, addendum of #337): the
    /// action gets null then, or the default of its parameter. A client lets the caller leave the
    /// body out or pass null, and sends neither a body nor a content type for both. There is no
    /// flag for a JSON <c>null</c>: no client sends one for an optional body, and a body that is
    /// not optional has no null in the client's types.
    /// </summary>
    public bool IsOptional { get; init; }
}

/// <summary>
/// A <c>multipart/form-data</c> request body (ADR 0026): one field per form value, in declaration
/// order, or a whole form the caller builds (<see cref="IsRaw"/>).
/// </summary>
public sealed record RestForm
{
    public IReadOnlyList<RestFormField> Fields { get; init; } = [];

    /// <summary>The action binds the whole form (<c>IFormCollection</c>), so the client takes a form as is.</summary>
    public bool IsRaw { get; init; }
}

public sealed record RestFormField
{
    /// <summary>
    /// The field's name, e.g. <c>file</c> or <c>title</c>: the form key the server binds, unless
    /// <see cref="Key"/> says otherwise.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// The form key where it is not <see cref="Name"/>: the name behind the prefix model binding
    /// reads the DTO under (#294), as <c>filter.year</c> for <c>[FromForm] Report filter</c> once
    /// a key of the form is under <c>filter</c>, or behind an explicit name of the parameter
    /// (<c>[FromForm(Name = "p")]</c>). Null where the key is <see cref="Name"/>. The members of
    /// <see cref="Members"/> have the prefix in their keys already.
    /// </summary>
    public string? Key { get; init; }

    /// <summary>
    /// The member's name in a client that has a form type of its own, from a
    /// <c>[ClientRename]</c> on the property of the form's DTO (#56); null where the member is
    /// named after the form key. The form key is <see cref="Name"/> either way.
    /// </summary>
    public string? ClientName { get; init; }

    /// <summary>
    /// <see cref="BinaryRef"/> for a file, an <see cref="ArrayTypeRef"/> of it for several files,
    /// otherwise a scalar or a collection of scalars.
    /// </summary>
    public required TypeRef Type { get; init; }

    public bool IsRequired { get; init; }

    /// <summary>Orthogonal to <see cref="IsRequired"/>, as on <see cref="FieldShape.IsNullable"/>.</summary>
    public bool IsNullable { get; init; }

    /// <summary>
    /// Whether the server refuses a form without the key (#275): <c>[BindRequired]</c>, or a member
    /// that is null without its key and that model validation demands (<c>[Required]</c>, a
    /// reference annotated as never null). A client cannot send an empty collection, which is no
    /// key, so it refuses an empty one where this is set. Independent of <see cref="IsRequired"/>,
    /// which says what the client asks for. Set for a collection of values, and for a dictionary
    /// parameter with <c>[BindRequired]</c>, which the server refuses even as <c>map=</c> (#290):
    /// the two cases a client refuses an empty value for. A dictionary member is sent as
    /// <c>Tags=</c> when it is empty, which the server accepts, so it is not set for one.
    /// </summary>
    public bool IsRefusedWithoutKey { get; init; }

    /// <summary>
    /// The members of an object the form carries member by member (#294), with keys such as
    /// <c>in.X</c> and <c>in.Deep.Y</c>, as for a query object; null for a value, a collection of
    /// values, a dictionary and a file. <see cref="Type"/> is then the object's record.
    /// </summary>
    public IReadOnlyList<RestQueryMember>? Members { get; init; }
}

/// <summary>
/// One response arm of an operation: a status code and the body that may accompany it.
/// The extractor merges every arm of one status into a single <see cref="RestResponse"/>
/// (ADR 0017), so an operation never lists a status twice.
/// </summary>
public sealed record RestResponse
{
    public required int StatusCode { get; init; }

    /// <summary>
    /// The possible body types. Empty: no body. More than one: the merged arms declared
    /// different bodies for this status.
    /// </summary>
    public IReadOnlyList<TypeRef> BodyTypes { get; init; } = [];

    /// <summary>
    /// True when the body may be absent on the wire although <see cref="BodyTypes"/> is not
    /// empty (some merged arm had no body). Independent of the body being <c>null</c>.
    /// </summary>
    public bool IsBodyOptional { get; init; }

    /// <summary>
    /// True when the body may be <c>null</c> (#246): the action's return type is a nullable
    /// value type, an annotated reference type, or a reference type of code without nullable
    /// annotations. The server then answers 204, an empty body or the JSON <c>null</c> for it,
    /// depending on the result type and the backend's formatters, and a client reads each as
    /// <c>null</c>. Independent of <see cref="IsBodyOptional"/>, as on <see cref="FieldShape"/>.
    /// </summary>
    public bool IsBodyNullable { get; init; }

    /// <summary>
    /// Convenience view for the common single-body case: the only body type, or <c>null</c>
    /// when there is none or more than one. Setting it replaces <see cref="BodyTypes"/>.
    /// Emitters read <see cref="BodyTypes"/>.
    /// </summary>
    public TypeRef? Type
    {
        get => BodyTypes.Count == 1 ? BodyTypes[0] : null;
        init => BodyTypes = value is null ? [] : [value];
    }

    public string? ContentType { get; init; }

    /// <summary>
    /// For an arm of several bodies that a client can tell apart (ADR 0038): the forms in the
    /// order a client tests a body that arrived, the last one without a test. Null for an arm
    /// with one body, and for one whose bodies cannot be told apart (warning <c>SW2004</c>).
    /// </summary>
    public IReadOnlyList<BodyForm>? Forms { get; init; }

    /// <summary>
    /// True for the success of an action whose return type says nothing about it, and no
    /// annotation either (<c>IActionResult</c>, <c>IResult</c>, <c>ObjectResult</c>, warning
    /// <c>SW2006</c>; ADR 0040). Nothing says 200, so a client may take every 2xx status as this
    /// arm, with the status that arrived. <see cref="StatusCode"/> is 200 all the same. False for a
    /// result class that says its status (<c>CreatedResult</c>: 201).
    /// </summary>
    public bool TakesAnySuccessStatus { get; init; }
}

// ── SignalR ──

/// <summary>A SignalR hub with its mapped route and method sets.</summary>
public sealed record HubContract
{
    public required string Name { get; init; }

    /// <summary>
    /// The path from the application's root that <c>MapHub&lt;T&gt;(…)</c> maps the hub at, with a
    /// leading <c>/</c>, its route groups' prefixes included; <c>/hubs/{name}</c> when no call is
    /// found. Null when a call is found whose path cannot be read (#64): a client then has no
    /// URL for the hub of its own.
    /// </summary>
    public required string? RoutePath { get; init; }

    /// <summary>Methods callable from client to server (<c>invoke</c>).</summary>
    public required IReadOnlyList<HubMethod> ServerMethods { get; init; }

    /// <summary>Methods the server pushes to clients (<c>on</c>-subscriptions).</summary>
    public required IReadOnlyList<HubMethod> ReceiverMethods { get; init; }

    /// <summary>Receiver interface type (the <c>T</c> in <c>Hub&lt;T&gt;</c>), if any.</summary>
    public TypeRef? ReceiverInterface { get; init; }

    /// <summary>
    /// What connecting to the hub requires (ADR 0018, addendum): the authorization attributes of
    /// the hub class and its base classes, else the app's fallback policy. Null where it requires
    /// nothing. The server refuses a connection that fails it before one exists: the negotiation
    /// is answered 401, or 403 for an authenticated caller that fails a requirement.
    /// </summary>
    public Authorization? Authorization { get; init; }

    public required FilterMetadata Filter { get; init; }
}

public sealed record HubMethod
{
    /// <summary>The method's name in the client: the source name, or its <c>[ClientRename]</c> (#56).</summary>
    public required string Name { get; init; }

    /// <summary>
    /// The name SignalR calls the method by, where it is not <see cref="Name"/>: the source name
    /// of a renamed hub method or receiver event. Null otherwise. A client invokes and
    /// subscribes under <c>InvocationName ?? Name</c>.
    /// </summary>
    public string? InvocationName { get; init; }

    public required IReadOnlyList<HubParameter> Parameters { get; init; }

    /// <summary>Null for fire-and-forget methods (no await-able return).</summary>
    public TypeRef? ReturnType { get; init; }

    /// <summary>
    /// Whether the result may be null (<c>Task&lt;Message?&gt;</c>, <c>int?</c>), as
    /// <see cref="HubParameter.IsNullable"/> is for a parameter (#474). False for a method without a result.
    /// </summary>
    public bool IsReturnNullable { get; init; }

    /// <summary>Reserved for v2 — SignalR streaming.</summary>
    public bool IsStreaming { get; init; }

    public string? XmlDoc { get; init; }

    /// <summary>Set when the source hub/receiver method is <c>[Obsolete]</c>.</summary>
    public Obsolescence? Obsolete { get; init; }

    /// <summary>
    /// What invoking the hub method requires (ADR 0018, addendum): the authorization attributes
    /// of the method, of the hub class and of its base classes. Null where it requires nothing,
    /// and on a method with <c>[AllowAnonymous]</c>. SignalR checks it per invocation: a caller
    /// that fails it gets an error for the call, and the connection stays. Always null on a
    /// receiver event.
    /// </summary>
    public Authorization? Authorization { get; init; }

    public required FilterMetadata Filter { get; init; }
}

/// <summary>
/// An authentication requirement, with the authorization requirements beyond it, as the
/// attributes state them: what a REST operation, a hub or a hub method requires (ADR 0018 and
/// its addenda). Policies are not resolved: a policy's name is all a client is told.
/// </summary>
public sealed record Authorization
{
    /// <summary>
    /// The requirements beyond being authenticated, in words, in the order of the attributes:
    /// <c>the role "admin"</c>, <c>one of the roles "a", "b"</c>, <c>the policy "Editors"</c>,
    /// <c>[AdminOnly]</c> for an attribute of the backend's own, <c>the fallback policy</c>.
    /// Empty where an authenticated caller is enough.
    /// </summary>
    public IReadOnlyList<string> Requirements { get; init; } = [];

    /// <summary>Whether two say the same.</summary>
    public bool SameAs(Authorization? other) => other is not null && Requirements.SequenceEqual(other.Requirements, StringComparer.Ordinal);

    /// <summary>What it requires, in a sentence without a verb: <c>an authenticated user</c>, <c>an authenticated user with the role "admin"</c>.</summary>
    public string Describe() => Requirements.Count == 0 ? "an authenticated user" : "an authenticated user with " + string.Join(" and ", Requirements);
}

public sealed record HubParameter
{
    public required string Name { get; init; }

    public required TypeRef Type { get; init; }

    public bool IsNullable { get; init; }

    public bool IsRequired { get; init; } = true;
}
