using SignWeave.Config;
using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;
using OperationKind = SignWeave.Core.IR.OperationKind;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #335: an action that answers with a redirect, a challenge, a sign-in or a sign-out keeps its
/// method, arms and signature, gets <c>SW2028</c> wherever its return type shows such a result, and
/// is a mutation by default on a safe method where it answers with nothing else on success: the
/// TanStack Query building blocks give it no query. A pattern of <c>operations.queries</c> and
/// <c>[ClientQuery]</c> still make it one; <c>[ClientMutation]</c> and a pattern of
/// <c>operations.mutations</c> pin it, and none of them is reported as without effect.
/// </summary>
public sealed class NavigationResultTests
{
    private const string Source = """
        using System.Reflection;
        using System.Security.Claims;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Http.Metadata;
        using Microsoft.AspNetCore.Mvc;
        using SignWeave;

        namespace App.Api
        {
            public sealed record Lantern(int Id, string Name);

            // A redirect of the backend's own that declares a 200 with a Lantern (#333).
            public sealed class LanternRedirect : RedirectResult, IEndpointMetadataProvider
            {
                public LanternRedirect(string url) : base(url) { }
                public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder)
                    => builder.Metadata.Add(new ProducesResponseTypeMetadata(200, typeof(Lantern), ["application/json"]));
            }

            [ApiController, Route("handoff")]
            public sealed class HandoffController : ControllerBase
            {
                // Only navigations and errors on a GET: a mutation, with SW2028.
                [HttpGet("challenge")]
                public Results<ChallengeHttpResult, NotFound> Handoff() => TypedResults.Challenge();

                // An annotation of a 3xx is no success: still a mutation; the warning names the arm.
                [HttpGet("annotated"), ProducesResponseType(302)]
                public Results<ChallengeHttpResult, NotFound> Annotated() => TypedResults.Challenge();

                // The type itself, also in a Task or a ValueTask, and nested in Results<…>.
                [HttpGet("direct")] public RedirectHttpResult Direct() => TypedResults.Redirect("/");
                [HttpGet("task")] public Task<SignOutHttpResult> InTask() => Task.FromResult(TypedResults.SignOut());
                [HttpGet("value-task")] public ValueTask<RedirectHttpResult> InValueTask() => ValueTask.FromResult(TypedResults.Redirect("/"));
                [HttpGet("nested")]
                public Results<Results<RedirectHttpResult, NotFound>, ProblemHttpResult> Nested() => (Results<RedirectHttpResult, NotFound>)TypedResults.Redirect("/");
                [HttpGet("route")] public RedirectToRouteHttpResult ToRoute() => TypedResults.RedirectToRoute("x");
                [HttpGet("both")] public Results<SignInHttpResult, SignOutHttpResult> Both() => TypedResults.SignOut();

                // HEAD and OPTIONS are safe methods as GET is.
                [HttpHead("head")] public RedirectHttpResult Head() => TypedResults.Redirect("/");
                [HttpOptions("options")] public RedirectHttpResult Options() => TypedResults.Redirect("/");

                // An MVC class as the return type.
                [HttpGet("mvc")] public RedirectResult Mvc() => Redirect("/");
                [HttpGet("mvc-challenge")] public Task<ChallengeResult> MvcChallenge() => Task.FromResult(Challenge());

                // A success beside it: the query stays, the warning comes.
                [HttpGet("mixed")]
                public Results<Ok<Lantern>, RedirectHttpResult> Mixed() => TypedResults.Ok(new Lantern(1, "a"));

                // A success by an annotation: the query stays.
                [HttpGet("annotated-ok"), ProducesResponseType<Lantern>(200)]
                public Results<ChallengeHttpResult, NotFound> AnnotatedOk() => TypedResults.Challenge();

                // A success by the redirect type itself: the query stays.
                [HttpGet("own-redirect")] public LanternRedirect OwnRedirect() => new("/");

                // A success by an API convention: the query stays.
                [HttpGet("convention/{id}"), ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Get))]
                public RedirectHttpResult Convention(int id) => TypedResults.Redirect("/");

                // A result whose status only the action knows could be a success: the query stays.
                [HttpGet("json")]
                public Results<JsonHttpResult<Lantern>, RedirectHttpResult> Json() => TypedResults.Redirect("/");

                // [ClientQuery] makes it a query again, and is no SW2034.
                [HttpGet("explicit"), ClientQuery]
                public Results<ChallengeHttpResult, NotFound> Explicit() => TypedResults.Challenge();

                // [ClientMutation] pins what the navigations say: no SW2034.
                [HttpGet("pinned"), ClientMutation]
                public Results<ChallengeHttpResult, NotFound> Pinned() => TypedResults.Challenge();

                // A sign-in POST: a mutation by its method, with SW2028.
                [HttpPost("sign-in")]
                public SignInHttpResult Enter() => TypedResults.SignIn(new ClaimsPrincipal());

                // Not recognisable from the return type: no SW2028, the query stays.
                [HttpGet("untyped")] public IActionResult Untyped() => Redirect("/");

                // A forbid is the 403 arm: no SW2028.
                [HttpGet("forbid")] public Results<Ok<Lantern>, ForbidHttpResult> Refused() => TypedResults.Forbid();

                // Nothing of it: no SW2028.
                [HttpGet("plain")] public Lantern Plain() => new(1, "a");
            }

            // A success annotation of the controller: the query stays.
            [ApiController, Route("annotated"), ProducesResponseType<Lantern>(200)]
            public sealed class AnnotatedController : ControllerBase
            {
                [HttpGet("go")] public RedirectHttpResult Go() => TypedResults.Redirect("/");
            }

            // One action under two controllers: classified under each.
            public abstract class HandoffBase : ControllerBase
            {
                [HttpGet("go")] public RedirectHttpResult BaseGo() => TypedResults.Redirect("/");
            }

            [ApiController, Route("derived-a"), ProducesResponseType<Lantern>(200)]
            public sealed class DerivedAController : HandoffBase { }

            [ApiController, Route("derived-b")]
            public sealed class DerivedBController : HandoffBase { }

            // An action of a generic base class.
            public abstract class GenericHandoff<T> : ControllerBase
            {
                [HttpGet("go")] public RedirectHttpResult GenGo() => TypedResults.Redirect("/");
            }

            [ApiController, Route("gen")]
            public sealed class GenController : GenericHandoff<Lantern> { }

            // Without [ApiController], a cookie scheme redirects a challenge.
            [Route("front")]
            public sealed class FrontController : ControllerBase
            {
                [HttpGet("challenge"), ProducesResponseType(302)]
                public ChallengeHttpResult Handoff() => TypedResults.Challenge();
            }
        }
        """;

    private const string Common = "A client that follows redirects, as fetch and HttpClient do by default, gets what the target answers, which the generated client cannot type. ";
    private const string Url = " To navigate to the operation, open its URL: url on the TypeScript member, the …Url method in .NET.";
    private const string NoQuery = " It answers with nothing else on success, so it is a mutation, not a query: the TanStack Query building blocks give it no query, which would send it again on every mount, "
        + "focus and retry. To keep it a query, list it in operations.queries of signweave.yaml, or put [ClientQuery] on the action.";

    private static ExtractionResult Extract(string? yaml = null, bool explain = false, string target = "typescript", string source = Source)
    {
        var compilation = CompilationFixture.Build(source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "App",
            Target = target,
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
            Explain = explain,
        });
    }

    private static RestOperation Operation(ExtractionResult result, string label)
    {
        var (resource, name) = (label[..label.IndexOf('.')], label[(label.IndexOf('.') + 1)..]);
        return result.Model.Rest.Single(r => r.Name == resource).Operations.Single(o => o.Name == name);
    }

    private static Dictionary<string, OperationKind> Kinds(ExtractionResult result)
        => result.Model.Rest.SelectMany(r => r.Operations.Select(o => (Label: $"{r.Name}.{o.Name}", o.Kind))).ToDictionary(x => x.Label, x => x.Kind);

    private static Dictionary<string, string> Warnings(ExtractionResult result, DiagnosticDescriptor? descriptor = null)
        => result.Diagnostics.Where(d => d.Descriptor == (descriptor ?? DiagnosticCatalog.NavigationResult)).ToDictionary(d => d.Subject, d => d.Message);

    [Fact]
    public void A_Safe_Method_That_Answers_Only_With_Navigations_Is_A_Mutation()
    {
        var kinds = Kinds(Extract());

        string[] mutations =
        [
            "Handoff.Handoff", "Handoff.Annotated", "Handoff.Direct", "Handoff.InTask", "Handoff.InValueTask", "Handoff.Nested", "Handoff.ToRoute", "Handoff.Both",
            "Handoff.Head", "Handoff.Options", "Handoff.Mvc", "Handoff.MvcChallenge", "Handoff.Pinned", "Handoff.Enter",
            "DerivedB.BaseGo", "Gen.GenGo", "Front.Handoff",
        ];
        string[] queries =
        [
            "Handoff.Mixed", "Handoff.AnnotatedOk", "Handoff.OwnRedirect", "Handoff.Convention", "Handoff.Json", "Handoff.Explicit", "Handoff.Untyped", "Handoff.Refused", "Handoff.Plain",
            "Annotated.Go", "DerivedA.BaseGo",
        ];
        Assert.All(mutations, label => Assert.Equal((label, OperationKind.Mutation), (label, kinds[label])));
        Assert.All(queries, label => Assert.Equal((label, OperationKind.Query), (label, kinds[label])));
        Assert.Equal(mutations.Length + queries.Length, kinds.Count);
    }

    [Fact]
    public void The_Arms_Stay_What_They_Were()
    {
        var result = Extract();

        // The navigation is no arm: a 404 alone, a 302 from the annotation, any 2xx for the type itself.
        Assert.Equal([404], Operation(result, "Handoff.Handoff").Responses.Select(r => r.StatusCode));
        Assert.Equal([302, 404], Operation(result, "Handoff.Annotated").Responses.Select(r => r.StatusCode));
        Assert.True(Assert.Single(Operation(result, "Handoff.Direct").Responses).TakesAnySuccessStatus);
        Assert.True(Assert.Single(Operation(result, "Handoff.Enter").Responses).TakesAnySuccessStatus);
        Assert.Equal([200], Operation(result, "Handoff.Mixed").Responses.Select(r => r.StatusCode));
        // What the own redirect declares is its arm (#333), so it is no navigation only.
        Assert.Equal([200], Operation(result, "Handoff.OwnRedirect").Responses.Select(r => r.StatusCode));
    }

    [Fact]
    public void Every_Operation_That_Can_Answer_With_A_Navigation_Is_SW2028()
    {
        var warnings = Warnings(Extract());

        Assert.Equal(
            ["Annotated.Go", "DerivedA.BaseGo", "DerivedB.BaseGo", "Front.Handoff", "Gen.GenGo",
             "Handoff.Annotated", "Handoff.AnnotatedOk", "Handoff.Both", "Handoff.Convention", "Handoff.Direct", "Handoff.Enter", "Handoff.Explicit", "Handoff.Handoff",
             "Handoff.Head", "Handoff.InTask", "Handoff.InValueTask", "Handoff.Json", "Handoff.Mixed", "Handoff.Mvc", "Handoff.MvcChallenge", "Handoff.Nested",
             "Handoff.Options", "Handoff.OwnRedirect", "Handoff.Pinned", "Handoff.ToRoute"],
            warnings.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_Message_Says_What_Each_Kind_Answers_How_To_Navigate_And_Why_There_Is_No_Query()
    {
        var warnings = Warnings(Extract());

        const string ApiChallenge = "a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a challenge of a cookie scheme answers 401 with Location to its login page under [ApiController]). " + Common + "The method still sends the request." + Url;
        const string Redirect = "a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a redirect is a 302 with Location). " + Common + "The method still sends the request." + Url;

        Assert.Equal("The action answers with a challenge (ChallengeHttpResult): " + ApiChallenge + NoQuery, warnings["Handoff.Handoff"]);
        // Under [ApiController] a challenge is a 401, not the annotated 302.
        Assert.Equal(
            "The action answers with a challenge (ChallengeHttpResult): " + ApiChallenge
            + " The 302 arm that an annotation declares is not what a challenge answers here: a challenge arrives as 401, and the 302 arm only from a redirect, "
            + "through an HttpAdapter or an HttpClient that does not follow redirects." + NoQuery,
            warnings["Handoff.Annotated"]);
        // Without [ApiController] the challenge is the redirect the 302 arm stands for.
        Assert.Equal(
            "The action answers with a challenge (ChallengeHttpResult): a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a challenge of a cookie scheme redirects to its login page). " + Common + "The method still sends the request." + Url
            + " The 302 arm that an annotation declares arrives only through an HttpAdapter or an HttpClient that does not follow redirects." + NoQuery,
            warnings["Front.Handoff"]);
        Assert.Equal("The action answers with a redirect (RedirectHttpResult): " + Redirect, warnings["Handoff.Mixed"]);
        Assert.Equal("The action answers with a redirect (RedirectResult): " + Redirect + NoQuery, warnings["Handoff.Mvc"]);
        Assert.Equal(
            "The action answers with a sign-in (SignInHttpResult): a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a sign-in without a redirect URI is a 200 with Set-Cookie, with one a 302 with Set-Cookie). " + Common
            + "The method still sends the request, and a sign-in by it still sets its cookie where the client keeps cookies." + Url,
            warnings["Handoff.Enter"]);
        Assert.Equal(
            "The action answers with a sign-out (SignOutHttpResult): a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a sign-out without a redirect URI is a 200 with Set-Cookie, with one a 302 with Set-Cookie). " + Common
            + "The method still sends the request, and a sign-out by it still clears its cookie where the client keeps cookies." + Url + NoQuery,
            warnings["Handoff.InTask"]);
        Assert.Equal(
            "The action answers with a sign-in or a sign-out (SignInHttpResult, SignOutHttpResult): a navigation, whose response is decided at run time, by the redirect or by the authentication scheme "
            + "(a sign-in or a sign-out without a redirect URI is a 200 with Set-Cookie, with one a 302 with Set-Cookie). " + Common
            + "The method still sends the request, and a sign-in or a sign-out by it still sets or clears its cookie where the client keeps cookies." + Url + NoQuery,
            warnings["Handoff.Both"]);
        // Explicitly a query, or a mutation by its attribute: nothing about a query.
        Assert.Equal("The action answers with a challenge (ChallengeHttpResult): " + ApiChallenge, warnings["Handoff.Explicit"]);
        Assert.Equal("The action answers with a challenge (ChallengeHttpResult): " + ApiChallenge, warnings["Handoff.Pinned"]);
    }

    [Fact]
    public void A_Navigation_As_The_Return_Type_Is_No_SW2006()
    {
        var unknown = Warnings(Extract(), DiagnosticCatalog.UnknownSuccessResponse);

        // SW2028 says what such a result answers; a success annotation is no remedy for it.
        Assert.DoesNotContain("Handoff.Mvc", unknown.Keys);
        Assert.DoesNotContain("Handoff.MvcChallenge", unknown.Keys);
        // An IActionResult keeps it.
        Assert.Contains("Handoff.Untyped", unknown.Keys);
    }

    [Fact]
    public void ClientQuery_And_ClientMutation_On_It_Are_No_SW2034()
    {
        var result = Extract();

        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.ClassificationRepeatsMethod);
        Assert.Equal(OperationKind.Query, Operation(result, "Handoff.Explicit").Kind);
        Assert.Equal(OperationKind.Mutation, Operation(result, "Handoff.Pinned").Kind);
    }

    [Fact]
    public void ClientMutation_Pins_The_Kind_Where_An_Annotation_Would_Make_It_A_Query()
    {
        // The remedy of SW2006, a success annotation, takes the navigation rule away; the attribute keeps the mutation.
        var result = Extract(source: Source.Replace("[HttpGet(\"pinned\"), ClientMutation]", "[HttpGet(\"pinned\"), ClientMutation, ProducesResponseType<Lantern>(200)]", StringComparison.Ordinal));

        Assert.Equal(OperationKind.Mutation, Operation(result, "Handoff.Pinned").Kind);
        Assert.DoesNotContain(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.ClassificationRepeatsMethod && d.Subject == "Handoff.Pinned");
    }

    [Fact]
    public void A_Pattern_Of_Queries_Makes_It_A_Query_And_One_Of_Mutations_Pins_It_Without_A_Warning()
    {
        var result = Extract("""
            operations:
              queries:
                - App.Api.HandoffController.Handoff
              mutations:
                - App.Api.HandoffController.Direct
                - App.Api.FrontController.*
            """);

        Assert.Equal(OperationKind.Query, Operation(result, "Handoff.Handoff").Kind);
        Assert.Equal(OperationKind.Mutation, Operation(result, "Handoff.Direct").Kind);
        Assert.Equal(OperationKind.Mutation, Operation(result, "Front.Handoff").Kind);
        Assert.DoesNotContain(
            result.Diagnostics,
            d => d.Descriptor == DiagnosticCatalog.OperationPatternRepeatsMethod || d.Descriptor == DiagnosticCatalog.OperationPatternPartlyRepeatsMethod);
        // Without the navigation rule the message has no word about a query.
        Assert.DoesNotContain("TanStack", Warnings(result)["Handoff.Handoff"], StringComparison.Ordinal);
    }

    [Fact]
    public void A_Wildcard_Of_Mutations_Counts_Only_What_Its_Method_Makes_A_Mutation()
    {
        var result = Extract("""
            operations:
              mutations:
                - App.Api.HandoffController.*
            """);

        // Enter (POST) repeats its method; the navigations are pinned, not counted.
        var partly = Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.OperationPatternPartlyRepeatsMethod);
        Assert.StartsWith("1 of the ", partly.Message, StringComparison.Ordinal);
        Assert.EndsWith(" actions the pattern classifies is a mutation by its HTTP method already: App.Api.HandoffController.Enter (POST).", partly.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Texts_For_Operations_Without_Navigations_Are_Unchanged()
    {
        const string Shelf = """
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            namespace App.Api
            {
                public sealed record Lantern(int Id, string Name);

                [ApiController, Route("shelf")]
                public sealed class ShelfController : ControllerBase
                {
                    [HttpGet("list")] public Lantern[] List() => [];
                    [HttpPost("add")] public Lantern Add(Lantern lantern) => lantern;
                    [HttpGet("peek"), ClientQuery] public Lantern Peek() => new(1, "a");
                }

                [ApiController, Route("crate")]
                public sealed class CrateController : ControllerBase
                {
                    [HttpPost("add")] public Lantern Add(Lantern lantern) => lantern;
                    [HttpGet("one")] public Lantern One() => new(1, "a");
                }
            }
            """;
        var result = Extract(
            """
            operations:
              queries:
                - App.Api.ShelfController.*
                - App.Api.CrateController.One
              mutations:
                - App.Api.CrateController.Add
            """,
            source: Shelf);

        // As on main before #335, word for word.
        Assert.Equal(
            "[ClientQuery] has no effect: a GET action is a query by default. Remove the attribute.",
            Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.ClassificationRepeatsMethod).Message);
        Assert.Equal(
            [
                ("operations.mutations[App.Api.CrateController.Add]", "has no effect: App.Api.CrateController.Add (POST) is a mutation by its HTTP method already. Delete the entry."),
                ("operations.queries[App.Api.CrateController.One]", "has no effect: App.Api.CrateController.One (GET) is a query by its HTTP method already. Delete the entry."),
            ],
            result.Diagnostics.Where(d => d.Descriptor == DiagnosticCatalog.OperationPatternRepeatsMethod).Select(d => (d.Subject, d.Message)).Order());
        Assert.Equal(
            "1 of the 2 actions the pattern classifies is a query by its HTTP method already: App.Api.ShelfController.List (GET).",
            Assert.Single(result.Diagnostics, d => d.Descriptor == DiagnosticCatalog.OperationPatternPartlyRepeatsMethod).Message);
    }

    [Fact]
    public void The_Explanation_Says_Why_It_Is_A_Mutation()
    {
        var result = Extract(explain: true);

        var challenge = Assert.Single(Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.HandoffController.Handoff").Operations!);
        Assert.Equal(("mutation", "GET", "Navigation"), (challenge.Kind, challenge.Method, challenge.Rule));
        Assert.Equal(
            "GET is a safe HTTP method, but the action answers only with a redirect, a challenge, a sign-in or a sign-out (SW2028), so it is a mutation by default: "
            + "a client does not send it again by itself. A pattern of operations.queries in signweave.yaml, or [ClientQuery] on the action, makes it a query.",
            challenge.Because);
        var mixed = Assert.Single(Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.HandoffController.Mixed").Operations!);
        Assert.Equal(("query", "Default"), (mixed.Kind, mixed.Rule));
        var pinned = Assert.Single(Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.HandoffController.Pinned").Operations!);
        Assert.EndsWith(" Without it, the action would be a mutation: it answers only with a redirect, a challenge, a sign-in or a sign-out (SW2028).", pinned.Because, StringComparison.Ordinal);
        // One action, two controllers, two classifications.
        var baseGo = Assert.Single(result.Explanation!.Symbols, s => s.Symbol == "App.Api.HandoffBase.BaseGo").Operations!;
        Assert.Equal(
            [("App.Api.DerivedAController", "query", "Default"), ("App.Api.DerivedBController", "mutation", "Navigation")],
            baseGo.Select(o => (o.Controller, o.Kind, o.Rule)));
    }

    [Theory]
    [InlineData("typescript")]
    [InlineData("vue")]
    [InlineData("react")]
    [InlineData("dotnet")]
    public void Every_Target_Has_The_Same_Kinds_And_Warnings(string target)
    {
        var reference = Extract();
        var result = Extract(target: target);

        Assert.Equal(Warnings(reference), Warnings(result));
        Assert.Equal(Kinds(reference), Kinds(result));
    }
}
