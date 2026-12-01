namespace SignWeave.Core.IR;

/// <summary>
/// One body form of a response arm with several bodies that a client can tell apart at run time
/// (ADR 0038): its type, and the test that says a body is of this form. The forms of an arm are
/// tried in their order. Where the last one has no test it is the default form and takes every
/// body the others do not; where it has one, a body no test takes is none of the forms.
/// </summary>
public sealed record BodyForm
{
    /// <summary>The body's type: one of the arm's <see cref="RestResponse.BodyTypes"/>.</summary>
    public required TypeRef Type { get; init; }

    /// <summary>What every body of this form has and no body of a form after it has; null for a default form, the last.</summary>
    public BodyTest? Test { get; init; }
}

/// <summary>A test a client runs on a body that arrived, to say which form it is.</summary>
public abstract record BodyTest;

/// <summary>
/// The body's JSON kind is one of <see cref="Kinds"/>. With <see cref="JsonKinds.String"/> a body
/// that is no JSON (its content type says so) is a text of this form as well.
/// </summary>
public sealed record JsonKindTest(JsonKinds Kinds) : BodyTest;

/// <summary>
/// The body is a JSON object with a member of this wire name, whatever its case: System.Text.Json
/// on ASP.NET Core reads names that way, and a naming policy that was only guessed (SW1001) would
/// otherwise miss it.
/// </summary>
public sealed record MemberTest(string Member) : BodyTest;

/// <summary>
/// The body is a JSON object whose member of this wire name (whatever its case) has one of these values: strings
/// (an enum written by name, a discriminator) or integers (an enum written by number).
/// </summary>
public sealed record MemberValuesTest(string Member, IReadOnlyList<string> Strings, IReadOnlyList<long> Numbers) : BodyTest;

/// <summary>The response's content type is <c>application/problem+json</c>.</summary>
public sealed record ProblemContentTypeTest : BodyTest;

/// <summary>The JSON kinds a body of a type can have.</summary>
[Flags]
public enum JsonKinds
{
    None = 0,
    String = 1,
    Number = 2,
    Boolean = 4,
    Object = 8,
    Array = 16,
    Null = 32,
    Any = String | Number | Boolean | Object | Array | Null,
}
