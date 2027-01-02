using SignWeave.Config;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #53, ADR 0032: settings in <c>Program.cs</c> that change what every action answers.
/// <c>AddProblemDetails()</c> with <c>UseStatusCodePages()</c> gives every error arm without a
/// body an optional ProblemDetails body; a fallback policy and
/// <c>MapControllers().RequireAuthorization(…)</c> derive 401/403 arms without an attribute.
/// </summary>
public sealed class AppWideResponseTests
{
    private const string Controller = """
        [ApiController, Route("orders")]
        public sealed class OrdersController : ControllerBase
        {
            [HttpGet("plain")] public ActionResult<Order> Plain() => default!;
            [HttpGet("open"), AllowAnonymous] public ActionResult<Order> Open() => default!;
            [HttpGet("{id:int}")] public Results<Ok<Order>, NotFound> Get(int id) => default!;
            [HttpGet("own/{id:int}")] public Results<Ok<Order>, NotFound<OwnError>> Own(int id) => default!;
            [HttpGet("mine"), Authorize] public ActionResult<Order> Mine() => default!;
            [HttpGet("admin"), Authorize(Roles = "admin")] public ActionResult<Order> Admin() => default!;
            [HttpGet("session"), Authorize] public Results<Ok<Order>, UnauthorizedHttpResult> Session() => default!;
        }
        """;

    private static ExtractionResult Extract(string setup, string? yaml = null, string helpers = "", string? library = null)
    {
        var compilation = Compile(library, $$"""
            using System;
            using System.Linq;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.Authorization;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;

            namespace Test;

            public sealed record ErrorInfo(string Code);
            public sealed record OwnError(int Reason);
            public sealed record Order(int Id);

            public static class Startup
            {
                public static void Configure(IServiceCollection services, WebApplication app)
                {
                    services.AddControllers();
                    {{setup}}
                }

                {{helpers}}
            }

            {{Controller}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compile(string? library, string source)
        => library is not null
            ? CompilationFixture.BuildWithProjectReference(library, source)
            : CompilationFixture.Build("").RemoveAllSyntaxTrees().AddSyntaxTrees( // C# 14 for extension blocks.
                Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, new Microsoft.CodeAnalysis.CSharp.CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp14)));

    /// <summary>The arms of an operation as <c>status:Body</c>, <c>?</c> behind an optional body.</summary>
    /// <remarks>
    /// Checks on the way that the operation's authorization and its derived arms agree (#266): no
    /// action here declares a 401 or a 403 of its own without <c>[Authorize]</c>, so the operation
    /// is anonymous exactly when it has no 401 arm, and has requirements exactly when it has a 403 arm.
    /// </remarks>
    private static string[] Arms(ExtractionResult result, string operation)
    {
        var op = result.Model.Rest.Single().Operations.Single(o => o.Name == operation);
        Assert.Equal(op.Authorization is not null, op.Responses.Any(r => r.StatusCode == 401));
        Assert.Equal(op.Authorization is { Requirements.Count: > 0 }, op.Responses.Any(r => r.StatusCode == 403));
        return op.Responses
            .Select(r => r.BodyTypes.Count == 0
                ? r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(t => ((NamedTypeRef)t).Target.Value.Split('.')[^1]))}{(r.IsBodyOptional ? "?" : "")}")
            .ToArray();
    }

    /// <summary>The operation's authorization in words: null for an anonymous one.</summary>
    private static string? Requires(ExtractionResult result, string operation)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Authorization is { } authorization
            ? "authenticated" + string.Concat(authorization.Requirements.Select(r => "; " + r))
            : null;

    private static IEnumerable<string> Unreadable(ExtractionResult result)
        => result.Diagnostics.Where(d => d.Code == "SW2009").Select(d => d.Subject);

    // ── AddProblemDetails() with UseStatusCodePages() ──

    private const string ProblemDetailsPages = "services.AddProblemDetails(); app.UseStatusCodePages();";

    [Fact]
    public void Status_Code_Pages_With_ProblemDetails_Give_Every_Empty_Error_Arm_An_Optional_Body()
    {
        var result = Extract(ProblemDetailsPages);

        // A handler arm and derived arms alike.
        Assert.Equal(["200:Order", "404:ProblemDetails?"], Arms(result, "Get"));
        Assert.Equal(["200:Order", "401:ProblemDetails?"], Arms(result, "Mine"));
        Assert.Equal(["200:Order", "401:ProblemDetails?", "403:ProblemDetails?"], Arms(result, "Admin"));
        Assert.Contains(result.Model.Types, t => t.Name == "ProblemDetails");
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void An_Arm_With_A_Body_And_An_Operation_Without_An_Error_Arm_Stay_As_They_Are()
    {
        var result = Extract(ProblemDetailsPages);

        Assert.Equal(["200:Order", "404:OwnError"], Arms(result, "Own"));
        // No error arm is declared, so none is added: the operation still returns its value.
        Assert.Equal(["200:Order"], Arms(result, "Plain"));
    }

    [Theory]
    [InlineData("services.AddProblemDetails();")]
    [InlineData("app.UseStatusCodePages();")]
    [InlineData("")]
    // Without AddProblemDetails() nothing suggests that such pages write a ProblemDetails, and
    // an arm without a body does not read what they write: nothing to decide, nothing to warn.
    [InlineData("app.UseStatusCodePagesWithReExecute(\"/errors/{0}\");")]
    [InlineData("app.UseStatusCodePages(\"text/plain\", \"Status {0}\");")]
    public void One_Of_The_Two_Calls_Alone_Changes_Nothing(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "404"], Arms(result, "Get"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("app.UseStatusCodePages(async context => { await context.HttpContext.Response.WriteAsync(\"x\"); });")]
    [InlineData("app.UseStatusCodePages(\"text/plain\", \"Status {0}\");")]
    [InlineData("app.UseStatusCodePagesWithReExecute(\"/errors/{0}\");")]
    [InlineData("app.UseStatusCodePagesWithRedirects(\"/errors/{0}\");")]
    public void Status_Code_Pages_That_Write_Something_Of_Their_Own_Warn_Instead_Of_Guessing(string pages)
    {
        var result = Extract("services.AddProblemDetails(); " + pages);

        Assert.Equal(["200:Order", "404"], Arms(result, "Get"));
        Assert.Equal(["responses.emptyErrorBody"], Unreadable(result));
    }

    [Fact]
    public void An_Arm_From_A_Global_Declaration_Wins_And_An_Own_Empty_Arm_Still_Gets_The_Body()
    {
        var result = Extract(ProblemDetailsPages + """
            services.Configure<MvcOptions>(o =>
            {
                o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401));
                o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(404));
                o.Filters.Add(new ProducesResponseTypeAttribute(typeof(void), 409));
            });
            """);

        // 401 is typed by the global declaration, 403 by the status code pages; a global arm
        // declared without a body stays without one.
        Assert.Equal(["200:Order", "401:ErrorInfo", "403:ProblemDetails?", "404:ErrorInfo", "409"], Arms(result, "Admin"));
        // The action's own empty 404 still gets the ProblemDetails the status code pages write
        // into it, and is joined with the global body the middleware writes (#261): both,
        // optional.
        Assert.Equal(["200:Order", "404:ProblemDetails|ErrorInfo?", "409"], Arms(result, "Get"));
        // An arm of the action with a body of its own keeps it, next to the global body.
        Assert.Equal(["200:Order", "404:OwnError|ErrorInfo", "409"], Arms(result, "Own"));
    }

    [Fact]
    public void The_Config_Key_Declares_The_Empty_Error_Body_And_Replaces_Detection()
    {
        var declared = Extract("", "responses:\n  emptyErrorBody: problemDetails");
        Assert.Equal(["200:Order", "404:ProblemDetails?"], Arms(declared, "Get"));

        var denied = Extract(ProblemDetailsPages, "responses:\n  emptyErrorBody: none");
        Assert.Equal(["200:Order", "404"], Arms(denied, "Get"));

        // The key says what the handler writes, so there is nothing left to warn about.
        var custom = Extract("services.AddProblemDetails(); app.UseStatusCodePagesWithReExecute(\"/errors/{0}\");", "responses:\n  emptyErrorBody: none");
        Assert.Empty(Unreadable(custom));
    }

    [Fact]
    public void An_Empty_401_Of_The_Action_Shares_The_Derived_Arm_With_The_Global_Body()
    {
        // Not the optional ProblemDetails: the middleware's 401 for this operation carries the
        // global type (ADR 0032), and the action's own empty 401 declares no other body.
        var compilation = Extract(ProblemDetailsPages + "services.Configure<MvcOptions>(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401)));");

        Assert.Equal(["200:Order", "401:ErrorInfo"], Arms(compilation, "Session"));
    }

    // ── A fallback policy ──

    [Theory]
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());")]
    [InlineData("services.AddAuthorization(o => { o.FallbackPolicy = o.DefaultPolicy; });")]
    [InlineData("services.AddAuthorizationBuilder().SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());")]
    [InlineData("services.Configure<AuthorizationOptions>(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().AddAuthenticationSchemes(\"Bearer\").RequireAuthenticatedUser().Build());")]
    [InlineData("services.AddAuthorization(o => SetFallback(o));")]
    // A scheme named by a constant, as in new AuthorizationPolicyBuilder(JwtBearerDefaults.AuthenticationScheme).
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder(Schemes.Bearer).RequireAuthenticatedUser().Build());")]
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().AddAuthenticationSchemes(Schemes.Bearer).RequireAuthenticatedUser().Build());")]
    public void A_Fallback_Policy_For_Authenticated_Users_Derives_401_Where_Nothing_Else_Is_Declared(string setup)
    {
        var result = Extract(setup, helpers: """
            private static void SetFallback(AuthorizationOptions options) => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            private static class Schemes { public const string Bearer = "Bearer"; }
            """);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Equal(["200:Order", "401", "404"], Arms(result, "Get"));
        // [AllowAnonymous] still wins.
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        // Operations with their own authorization metadata are as before.
        Assert.Equal(["200:Order", "401"], Arms(result, "Mine"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build()")]
    [InlineData("new AuthorizationPolicyBuilder().RequireAuthenticatedUser().RequireClaim(\"scope\", \"orders\").Build()")]
    [InlineData("new AuthorizationPolicyBuilder().RequireAssertion(c => c.User.Identity != null).Build()")]
    public void A_Fallback_Policy_With_A_Requirement_Derives_401_And_403(string policy)
    {
        var result = Extract($"services.AddAuthorization(o => o.FallbackPolicy = {policy});");

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        // A plain [Authorize] is not under the fallback policy: 401 only.
        Assert.Equal(["200:Order", "401"], Arms(result, "Mine"));
    }

    [Theory]
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = Build());")]
    [InlineData("var policy = Build(); services.AddAuthorization(o => o.FallbackPolicy = policy);")]
    [InlineData("services.AddAuthorizationBuilder().SetFallbackPolicy(Build());")]
    public void A_Fallback_Policy_Built_Elsewhere_Warns_And_Counts_As_A_Policy_Of_Unknown_Content(string setup)
    {
        var result = Extract(setup, helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        // #266: the server answers 401 there; what else the policy requires is not known, so 403 as well.
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        Assert.Equal(["200:Order", "401", "403", "404"], Arms(result, "Get"));
        Assert.Equal(UnknownFallback, Requires(result, "Plain"));
        // [AllowAnonymous] still wins.
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Null(Requires(result, "Open"));
        // A fallback policy does not apply to an operation with authorization metadata of its own.
        Assert.Equal(["200:Order", "401"], Arms(result, "Mine"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
        Assert.Equal(["responses.fallbackAuthorization"], Unreadable(result));
    }

    private const string UnknownFallback = "authenticated; the fallback policy, which could not be read";

    private const string UnknownControllers = "authenticated; the authorization of every controller, which could not be read";

    [Fact]
    public void A_Fallback_Policy_Set_To_Null_Is_None()
    {
        var result = Extract("services.AddAuthorization(o => o.FallbackPolicy = null);");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void A_Default_Policy_Set_In_The_Source_Is_What_The_Fallback_Refers_To()
    {
        var result = Extract("""
            services.AddAuthorization(o =>
            {
                o.DefaultPolicy = new AuthorizationPolicyBuilder().RequireRole("staff").Build();
                o.FallbackPolicy = o.DefaultPolicy;
            });
            """);

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
    }

    // ── MapControllers().RequireAuthorization(…) ──

    [Theory]
    [InlineData("app.MapControllers().RequireAuthorization();")]
    [InlineData("var controllers = app.MapControllers(); controllers.RequireAuthorization();")]
    [InlineData("app.MapControllers().RequireAuthorization(p => p.RequireAuthenticatedUser());")]
    [InlineData("app.MapControllers().RequireAuthorization(new AuthorizeAttribute());")]
    [InlineData("app.MapDefaultControllerRoute(); app.MapControllers().RequireAuthorization();")]
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().MapDefaultControllerRoute();")]
    public void RequireAuthorization_On_The_Controllers_Derives_401(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("app.MapDefaultControllerRoute().RequireAuthorization();")]
    [InlineData("app.MapControllers(); app.MapAreaControllerRoute(\"admin\", \"Admin\", \"admin/{controller}/{action}\").RequireAuthorization(\"staff\");")]
    public void RequireAuthorization_On_A_Conventional_Route_Says_Nothing_About_The_Actions_With_A_Route_Of_Their_Own(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("app.MapControllers().RequireAuthorization(\"staff\");")]
    [InlineData("app.MapControllers().RequireAuthorization(\"staff\", \"night\");")]
    [InlineData("app.MapControllers().RequireAuthorization(p => p.RequireRole(\"staff\"));")]
    [InlineData("app.MapControllers().RequireAuthorization(new AuthorizeAttribute { Roles = \"staff\" });")]
    [InlineData("app.MapControllers().RequireAuthorization(new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build());")]
    public void RequireAuthorization_With_A_Policy_Derives_401_And_403_For_Every_Operation(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        // The convention is metadata of every endpoint, next to the action's own [Authorize].
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
    }

    [Fact]
    public void RequireAuthorization_With_A_Policy_Built_Elsewhere_Warns_And_Counts_As_A_Policy_Of_Unknown_Content()
    {
        var result = Extract(
            "app.MapControllers().RequireAuthorization(Build());",
            helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        Assert.Equal(UnknownControllers, Requires(result, "Plain"));
        // The convention is metadata of every endpoint, next to the action's own [Authorize].
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Equal(["responses.controllerAuthorization"], Unreadable(result));
    }

    [Theory]
    [InlineData("var api = app.MapGroup(\"\").RequireAuthorization(); api.MapControllers();", "401")]
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().MapControllers();", "401")]
    [InlineData("var api = app.MapGroup(\"api\"); api.RequireAuthorization(\"staff\"); api.MapControllers();", "401,403")]
    [InlineData("var secured = app.MapGroup(\"\").RequireAuthorization(\"staff\"); var api = secured.MapGroup(\"api\"); api.MapControllers();", "401,403")]
    public void RequireAuthorization_On_A_Route_Group_The_Controllers_Are_Mapped_On_Counts(string setup, string derived)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", .. derived.Split(',')], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Empty(Unreadable(result));
    }

    private const string Group = "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization();";

    /// <summary>
    /// Controllers on a group a method of the backend returns, secures or is given (#475). The
    /// routing answers all of them with 401; <c>ControllerGroupTests</c> asks a hosted backend.
    /// </summary>
    [Theory]
    // The method returns the group.
    [InlineData("app.Api().MapControllers();", Group, "401")]
    [InlineData("var api = app.Api(); api.MapControllers();", Group, "401")]
    [InlineData("Api(app).MapControllers();", Group, "401")]
    [InlineData("app.Api().MapGroup(\"v1\").WithTags(\"v1\").MapControllers();", Group, "401")]
    [InlineData("app.Api().MapControllers();", "private static RouteGroupBuilder Api(this WebApplication e) { var g = e.MapGroup(\"api\"); g.RequireAuthorization(\"staff\"); return g; }", "401,403")]
    [InlineData("app.Api().MapControllers();", "private static IEndpointRouteBuilder Api(this IEndpointRouteBuilder e) { return e.MapGroup(\"api\").RequireAuthorization(); }", "401")]
    [InlineData("app.Outer().MapControllers();", "private static RouteGroupBuilder Outer(this IEndpointRouteBuilder e) => e.Api().MapGroup(\"v1\");\n" + Group, "401")]
    [InlineData("RouteGroupBuilder Local() => app.MapGroup(\"api\").RequireAuthorization(); Local().MapControllers();", "", "401")]
    [InlineData("RouteGroupBuilder api; api = app.Api(); api.MapControllers();", Group, "401")]
    // The method secures what it is given.
    [InlineData("app.MapGroup(\"api\").Secured().MapControllers();", "private static RouteGroupBuilder Secured(this RouteGroupBuilder g) => g.RequireAuthorization();", "401")]
    [InlineData("app.MapGroup(\"api\").Secured().MapControllers();", "private static T Secured<T>(this T g) where T : IEndpointConventionBuilder { g.RequireAuthorization(); return g; }", "401")]
    [InlineData("var g = app.MapGroup(\"api\"); Secure(g); g.MapControllers();", "private static void Secure(RouteGroupBuilder g) { g.WithTags(\"x\").RequireAuthorization(); }", "401")]
    [InlineData("var g = app.MapGroup(\"api\"); Outer(g); g.MapControllers();", "private static void Outer(RouteGroupBuilder g) => Inner(2, g); private static void Inner(int n, RouteGroupBuilder g) => g.RequireAuthorization();", "401")]
    [InlineData("app.MapControllers().Secured();", "private static void Secured(this IEndpointConventionBuilder e) => e.RequireAuthorization();", "401")]
    [InlineData("var c = app.MapControllers(); Secured(c);", "private static void Secured(IEndpointConventionBuilder e) => e.RequireAuthorization();", "401")]
    [InlineData("app.Mapped().RequireAuthorization();", "private static ControllerActionEndpointConventionBuilder Mapped(this IEndpointRouteBuilder e) => e.MapControllers();", "401")]
    // The method maps the controllers on what it is given.
    [InlineData("Map(app.MapGroup(\"api\").RequireAuthorization());", "private static void Map(RouteGroupBuilder g) => g.MapControllers();", "401")]
    [InlineData("Map(app.MapGroup(\"api\").RequireAuthorization());", "private static void Map(IEndpointRouteBuilder e) { e.MapControllers(); }", "401")]
    [InlineData("Map(app.Api());", "private static void Map(IEndpointRouteBuilder e) { e.MapControllers(); }\n" + Group, "401")]
    [InlineData("Map(app.MapGroup(\"api\"));", "private static void Map(RouteGroupBuilder g) { g.RequireAuthorization(); g.MapControllers(); }", "401")]
    // In the code itself, where the chain is not one expression.
    [InlineData("var g = app.MapGroup(\"api\"); g.WithTags(\"x\").RequireAuthorization(); g.MapControllers();", "", "401")]
    [InlineData("var g = app.MapGroup(\"api\"); var same = g.WithTags(\"x\"); same.RequireAuthorization(); g.MapControllers();", "", "401")]
    [InlineData("((IEndpointRouteBuilder)app.MapGroup(\"api\").RequireAuthorization()).MapControllers();", "", "401")]
    // The same as extension methods, and what the caller does with the result.
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().Map();", "private static void Map(this IEndpointRouteBuilder e) => e.MapControllers();", "401")]
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().Outer();", "private static void Outer(this IEndpointRouteBuilder e) => e.Inner(); private static void Inner(this IEndpointRouteBuilder e) => e.MapControllers();", "401")]
    [InlineData("app.MapApi().RequireAuthorization();", "private static RouteGroupBuilder MapApi(this IEndpointRouteBuilder e) { var g = e.MapGroup(\"api\"); g.MapControllers(); return g; }", "401")]
    [InlineData("var api = MapApi(app.MapGroup(\"api\")); api.RequireAuthorization();", "private static RouteGroupBuilder MapApi(RouteGroupBuilder g) { g.MapControllers(); return g; }", "401")]
    [InlineData("app.Mapped().RequireAuthorization();", "private static ControllerActionEndpointConventionBuilder Mapped(this IEndpointRouteBuilder e) { var c = e.MapControllers(); c.WithTags(\"x\"); return c; }", "401")]
    // An extension block.
    [InlineData("app.MapGroup(\"api\").Secured().MapControllers();", "extension(RouteGroupBuilder g) { public RouteGroupBuilder Secured() => g.RequireAuthorization(); }", "401")]
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().Map();", "extension(IEndpointRouteBuilder e) { public void Map() { e.MapControllers(); } }", "401")]
    [InlineData("app.Api.MapControllers();", "extension(IEndpointRouteBuilder e) { public RouteGroupBuilder Api => e.MapGroup(\"api\").RequireAuthorization(); }", "401")]
    [InlineData("Secured(app.MapGroup(\"api\")).MapControllers();", "extension(RouteGroupBuilder g) { public RouteGroupBuilder Secured() => g.RequireAuthorization(); }", "401")]
    // A variable that is assigned again, also a parameter.
    [InlineData("var g = app.MapGroup(\"api\").RequireAuthorization(); g = g.MapGroup(\"v1\"); g.MapControllers();", "", "401")]
    [InlineData("var g = app.MapGroup(\"api\").RequireAuthorization(); g = g.MapGroup(\"a\"); g = g.MapGroup(\"b\"); g = g.MapGroup(\"c\"); g.MapControllers();", "", "401")]
    [InlineData("Map(app.MapGroup(\"api\"));", "private static void Map(RouteGroupBuilder g) { g = g.MapGroup(\"v1\").RequireAuthorization(); g.MapControllers(); }", "401")]
    [InlineData("foreach (var part in new[] { \"a\", \"b\" }) { var g = app.MapGroup(part); g.RequireAuthorization(); g.MapControllers(); }", "", "401")]
    // A field, a property, a constructor, an object that is passed on.
    [InlineData("Routes.MapApi(app.MapGroup(\"api\").RequireAuthorization());", "public static class Routes { private static RouteGroupBuilder? _group; public static void MapApi(RouteGroupBuilder group) { _group = group; Map(); } private static void Map() => _group!.MapControllers(); }", "401")]
    [InlineData("new Routes(app.MapGroup(\"api\").RequireAuthorization()).Map();", "public sealed class Routes(IEndpointRouteBuilder e) { public void Map() => e.MapControllers(); }", "401")]
    [InlineData("new Routes(app).Map();", "public class Base(RouteGroupBuilder g) { public void Map() => g.MapControllers(); } public sealed class Routes(IEndpointRouteBuilder e) : Base(e.MapGroup(\"api\").RequireAuthorization());", "401")]
    [InlineData("new Routes(app).Map();", "public class Base { private readonly RouteGroupBuilder _g; public Base(RouteGroupBuilder g) { _g = g; } public void Map() => _g.MapControllers(); } public sealed class Routes : Base { public Routes(IEndpointRouteBuilder e) : base(e.MapGroup(\"api\").RequireAuthorization()) { } }", "401")]
    [InlineData("var c = new Context(app.MapGroup(\"api\").RequireAuthorization()); c.Api.MapControllers();", "public sealed record Context(RouteGroupBuilder Api);", "401")]
    [InlineData("var c = new Context { Api = app.MapGroup(\"api\").RequireAuthorization() }; c.Api.MapControllers();", "public sealed class Context { public RouteGroupBuilder? Api { get; set; } }", "401")]
    [InlineData("Routes.App = app; Routes.Api.MapControllers();", "public static class Routes { public static WebApplication? App; private static RouteGroupBuilder? _api; public static RouteGroupBuilder Api => _api ??= App!.MapGroup(\"api\").RequireAuthorization(); }", "401")]
    // A lambda, a delegate, a local function.
    [InlineData("app.Group(\"api\", g => g.MapControllers());", "private static void Group(this IEndpointRouteBuilder e, string prefix, Action<RouteGroupBuilder> map) => map(e.MapGroup(prefix).RequireAuthorization());", "401")]
    [InlineData("app.Group(\"a\", a => a.Group(\"b\", b => b.MapControllers()));", "private static void Group(this IEndpointRouteBuilder e, string prefix, Action<RouteGroupBuilder> map) { var g = e.MapGroup(prefix); if (prefix == \"a\") g.RequireAuthorization(); map(g); }", "401")]
    [InlineData("Apply(app.MapGroup(\"api\"), Secure).MapControllers();", "private static RouteGroupBuilder Apply(RouteGroupBuilder g, Func<RouteGroupBuilder, RouteGroupBuilder> with) => with(g); private static RouteGroupBuilder Secure(RouteGroupBuilder g) => g.RequireAuthorization();", "401")]
    [InlineData("var g = app.MapGroup(\"api\"); void Secure() => g.RequireAuthorization(); Secure(); g.MapControllers();", "", "401")]
    [InlineData("app.UseEndpoints(e => { var g = e.MapGroup(\"api\"); g.RequireAuthorization(); g.MapControllers(); });", "", "401")]
    // An interface, an abstract method.
    [InlineData("foreach (var module in new IModule[] { new Api(), new Health() }) module.Map(app);", "public interface IModule { void Map(IEndpointRouteBuilder e); } public sealed class Api : IModule { public void Map(IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization().MapControllers(); } public sealed class Health : IModule { public void Map(IEndpointRouteBuilder e) => e.MapGet(\"/health\", () => \"ok\"); }", "401")]
    [InlineData("new Api().Map(app);", "public abstract class Module { protected abstract RouteGroupBuilder Group(IEndpointRouteBuilder e); public void Map(IEndpointRouteBuilder e) => Group(e).MapControllers(); } public sealed class Api : Module { protected override RouteGroupBuilder Group(IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization(); }", "401")]
    // One of several: what may apply does.
    [InlineData("app.Api(DateTime.Now.Year > 1).MapControllers();", "private static IEndpointRouteBuilder Api(this IEndpointRouteBuilder e, bool on) { if (on) return e.MapGroup(\"api\").RequireAuthorization(); return e; }", "401")]
    [InlineData("IEndpointRouteBuilder g = DateTime.Now.Year > 1 ? app : app.MapGroup(\"api\").RequireAuthorization(); g.MapControllers();", "", "401")]
    [InlineData("Map(app, app.MapGroup(\"api\").RequireAuthorization());", "private static void Map(IEndpointRouteBuilder e, RouteGroupBuilder? g = null) => (g ?? e).MapControllers();", "401")]
    [InlineData("var c = app.MapControllers(); if (DateTime.Now.Year > 1) c.AllowAnonymous(); c.RequireAuthorization();", "", "401")]
    // A tuple, an out argument, a list that a method fills.
    [InlineData("var (api, _) = Groups(app); api.MapControllers();", "private static (RouteGroupBuilder, RouteGroupBuilder) Groups(IEndpointRouteBuilder e) => (e.MapGroup(\"api\").RequireAuthorization(), e.MapGroup(\"open\"));", "401")]
    [InlineData("Map((app.MapGroup(\"api\").RequireAuthorization(), 1));", "private static void Map((RouteGroupBuilder Group, int Version) api) => api.Group.MapControllers();", "401")]
    [InlineData("Make(app, out var api); api.MapControllers();", "private static void Make(IEndpointRouteBuilder e, out RouteGroupBuilder group) => group = e.MapGroup(\"api\").RequireAuthorization();", "401")]
    // Conventions add up, and a policy's name can come through a parameter.
    [InlineData("app.Api().MapControllers().RequireAuthorization(\"staff\");", "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization();", "401,403")]
    [InlineData("app.Api(\"staff\").MapControllers();", "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e, string policy) => e.MapGroup(\"api\").RequireAuthorization(policy);", "401,403")]
    public void A_Group_Is_Followed_Through_The_Methods_Of_The_Backend(string setup, string helpers, string derived)
    {
        var result = Extract(setup, helpers: helpers);

        Assert.Equal(["200:Order", .. derived.Split(',')], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    // No authorization anywhere.
    [InlineData("app.Api().MapControllers();", "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e) => e.MapGroup(\"api\");")]
    [InlineData("Map(app);", "private static void Map(IEndpointRouteBuilder e) { e.MapControllers(); }")]
    [InlineData("Map(app.MapGroup(\"api\"));", "private static void Map(RouteGroupBuilder g) => g.MapControllers();")]
    // The authorization is that of another group or of another endpoint.
    [InlineData("var api = app.MapGroup(\"api\"); api.MapGroup(\"admin\").RequireAuthorization(); api.MapControllers();", "")]
    [InlineData("var api = app.MapGroup(\"api\"); var admin = api.MapGroup(\"admin\"); Secure(admin); api.MapControllers();", "private static void Secure(RouteGroupBuilder g) => g.RequireAuthorization();")]
    [InlineData("var api = app.MapGroup(\"api\"); api.MapGet(\"/health\", () => \"ok\").RequireAuthorization(); api.MapControllers();", "")]
    [InlineData("app.Api().MapGet(\"/health\", () => \"ok\"); app.MapControllers();", Group)]
    [InlineData("Health(app.MapGroup(\"health\").RequireAuthorization()); app.MapControllers();", "private static void Health(RouteGroupBuilder g) => g.MapGet(\"/\", () => \"ok\");")]
    // The authorization is on a path the program does not take.
    [InlineData("app.Admin(true).MapControllers();", "private static IEndpointRouteBuilder Admin(this IEndpointRouteBuilder e, bool on) { if (!on) return e; e.MapGroup(\"admin\").RequireAuthorization().MapGet(\"/stats\", () => 1); return e; }")]
    [InlineData("app.MapGroup(\"api\").Tagged().MapControllers();", "extension(RouteGroupBuilder g) { public RouteGroupBuilder Tagged() => g.WithTags(\"x\"); public RouteGroupBuilder Secured() => g.RequireAuthorization(); }")]
    [InlineData("app.Api().MapControllers();", "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e, bool secured = false) { var g = e.MapGroup(\"api\"); if (secured) g.RequireAuthorization(); return g; }")]
    [InlineData("app.Api().MapControllers();", "private static RouteGroupBuilder Api(this IEndpointRouteBuilder e, string? policy = null) { var g = e.MapGroup(\"api\"); if (policy is not null) g.RequireAuthorization(policy); return g; }")]
    [InlineData("var g = app.MapGroup(\"api\"); g.MapControllers(); g = app.MapGroup(\"admin\").RequireAuthorization(); g.MapGet(\"/\", () => \"ok\");", "")]
    [InlineData("var g = app.MapGroup(\"api\"); void Secure() => g.RequireAuthorization(); g.MapControllers();", "")]
    [InlineData("app.MapControllers();", "private static class Unused { public static void Map(WebApplication app) => app.MapGroup(\"api\").RequireAuthorization().MapControllers(); }")]
    [InlineData("Base m = new Derived(); m.Group(app).MapControllers();", "public class Base { public virtual RouteGroupBuilder Group(IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization(); } public sealed class Derived : Base { public override RouteGroupBuilder Group(IEndpointRouteBuilder e) => e.MapGroup(\"api\"); }")]
    [InlineData("Nest(app, 2); app.MapGroup(\"admin\").RequireAuthorization();", "private static void Nest(IEndpointRouteBuilder e, int depth) { if (depth > 0) Nest(e.MapGroup(\"x\"), depth - 1); else e.MapControllers(); }")]
    [InlineData("var (api, admin) = Groups(app); api.MapControllers(); admin.RequireAuthorization();", "private static (RouteGroupBuilder Api, RouteGroupBuilder Admin) Groups(IEndpointRouteBuilder e) => (e.MapGroup(\"api\"), e.MapGroup(\"admin\"));")]
    // AllowAnonymous() wins over it.
    [InlineData("app.MapGroup(\"api\").RequireAuthorization().MapGroup(\"open\").AllowAnonymous().MapControllers();", "")]
    [InlineData("app.MapControllers().RequireAuthorization().AllowAnonymous();", "")]
    public void A_Group_Without_Authorization_Of_Its_Own_Derives_Nothing_And_Does_Not_Warn(string setup, string helpers)
    {
        var result = Extract(setup, helpers: helpers);

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Null(Requires(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("var mode = app.Configuration[\"Mode\"] ?? \"none\"; var c = app.MapControllers(); if (mode == \"jwt\") c.RequireAuthorization();")]
    [InlineData("var on = false; if (app.Environment.IsProduction()) on = app.Configuration.GetValue<bool>(\"On\"); var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    [InlineData("var on = app.Environment.IsDevelopment() ? false : app.Configuration.GetValue<bool>(\"On\"); var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    [InlineData("var c = app.MapControllers(); if (IsOn(app.Configuration)) c.RequireAuthorization();")]
    [InlineData("var on = false; bool.TryParse(app.Configuration[\"On\"], out on); var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    [InlineData("var on = false; on |= app.Environment.IsProduction(); var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    [InlineData("var auth = app.Configuration.GetSection(\"Auth\").Get<Auth>() ?? new Auth(); var c = app.MapControllers(); if (auth.On) c.RequireAuthorization();")]
    [InlineData("var auth = new Auth(); app.Configuration.GetSection(\"Auth\").Bind(auth); var c = app.MapControllers(); if (auth.On) c.RequireAuthorization();")]
    [InlineData("var count = 0; foreach (var p in app.Configuration.GetSection(\"Auth\").GetChildren()) count++; var c = app.MapControllers(); if (count != 0) c.RequireAuthorization();")]
    [InlineData("var on = false; try { on = bool.Parse(app.Configuration[\"On\"]!); } catch (FormatException) { } var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    [InlineData("Features.Load(app.Configuration); var c = app.MapControllers(); if (Features.On) c.RequireAuthorization();")]
    [InlineData("var on = app.Configuration[\"Mode\"] switch { \"none\" => false, var m => m!.Length > 0 }; var c = app.MapControllers(); if (on) c.RequireAuthorization();")]
    public void Authorization_Behind_A_Setting_Is_Assumed(string setup)
    {
        // The setting may switch it on: a value the code starts from does not decide.
        const string Helpers = """
            private static bool IsOn(IConfiguration c) { var v = c["On"]; if (string.IsNullOrEmpty(v)) return false; return bool.Parse(v); }
            public sealed class Auth { public bool On { get; set; } = false; }
            public static class Features { public static bool On { get; private set; } = false; public static void Load(IConfiguration c) { if (c["On"] is { } v) On = bool.Parse(v); } }
            """;

        var result = Extract(setup, helpers: Helpers);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void Startup_Code_That_Is_Not_Followed_To_Its_End_Warns_Where_It_Requires_Authorization()
    {
        // Every step calls the next one twice: more calls than are followed.
        static string Steps(string last) => string.Concat(Enumerable.Range(0, 20).Select(i => $"private static void S{i}(WebApplication app, int n) {{ S{i + 1}(app, n * 2); S{i + 1}(app, n * 2 + 1); }} ")) + $"private static void S20(WebApplication app, int n) {{ app.MapGet(\"/s\" + n, () => n){last}; }}";

        var result = Extract("S0(app, 1); app.MapGroup(\"api\").RequireAuthorization().MapControllers();", helpers: Steps(""));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");

        Assert.Contains("too long or nested too deeply", warning.Message, StringComparison.Ordinal);
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        // Nothing of it requires authorization: nothing is in doubt.
        Assert.Empty(Unreadable(Extract("S0(app, 1); app.MapControllers();", helpers: Steps(""))));
    }

    [Fact]
    public void A_Backend_With_A_Class_For_Each_Endpoint_Is_Followed_To_Its_End()
    {
        // 1,200 classes with three helpers on two secured groups: many calls, but each only a few times.
        const int Classes = 1_200;
        var helpers = """
            public interface IEndpoint { void Map(IEndpointRouteBuilder app); }
            private static void MapAll(WebApplication app, IEndpointRouteBuilder group) { foreach (var e in app.Services.GetServices<IEndpoint>()) e.Map(group); }
            private static RouteHandlerBuilder Guarded(RouteHandlerBuilder b) => Described(b.RequireAuthorization("staff"));
            private static RouteHandlerBuilder Documented(RouteHandlerBuilder b) => Described(b.WithSummary("s"));
            private static RouteHandlerBuilder Described(RouteHandlerBuilder b) => b.WithDescription("d");
            """ + string.Concat(Enumerable.Range(0, Classes).Select(i => $"public sealed class E{i} : IEndpoint {{ public void Map(IEndpointRouteBuilder app) => Described(Documented(Guarded(app.MapPost(\"/e{i}\", () => {i})))); }} "));

        var result = Extract("MapAll(app, app.MapGroup(\"/v1\").RequireAuthorization()); MapAll(app, app.MapGroup(\"/v2\").RequireAuthorization()); app.MapControllers();", helpers: helpers);

        Assert.Empty(Unreadable(result));
        Assert.Equal(["200:Order"], Arms(result, "Plain"));
    }

    [Fact]
    public void The_Handlers_Of_A_Secured_Group_Are_Not_Startup_Code()
    {
        // 40 endpoints with five layers behind each, every method of which calls four of the next one.
        const int Layers = 5, Services = 8;
        var services = string.Concat(Enumerable.Range(0, Layers).SelectMany(l => Enumerable.Range(0, Services).Select(s =>
            $"public sealed class S{l}_{s} {{ public int Run(int id, System.Threading.CancellationToken ct) => id"
            + (l + 1 < Layers ? string.Concat(Enumerable.Range(0, 4).Select(n => $" + new S{l + 1}_{(s + n) % Services}().Run(id, ct)")) : "") + "; }\n")));
        var endpoints = string.Concat(Enumerable.Range(0, 40).Select(i => $"api.MapGet(\"/e{i}\", (S0_{i % Services} s, int id, System.Threading.CancellationToken ct) => s.Run(id, ct));\n"));

        var result = Extract("app.MapControllers(); var api = app.MapGroup(\"/v1\").RequireAuthorization();\n" + endpoints, helpers: services);

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    private const string Services = "public void ConfigureServices(IServiceCollection services) => services.AddControllers();";
    private const string SecuredApi = "public static class Ext { public static void MapApi(this IEndpointRouteBuilder e) => e.MapControllers(); }";

    /// <summary>What the host makes and calls by itself: a startup class, whatever its name, and what it finds in the container.</summary>
    [Theory]
    // The class UseStartup names, that of an environment, and one that overrides a hook of its base class.
    [InlineData("UseStartup<Setup>()", "public class Setup { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => e.MapGroup(\"\").RequireAuthorization().MapApi()); } " + SecuredApi, "401")]
    [InlineData("UseStartup(\"Test\")", "public class Startup { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => e.MapControllers()); } public class StartupProduction { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => e.MapControllers().RequireAuthorization()); }", "401")]
    [InlineData("UseStartup<StartupProduction>()", "public class Startup { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(Map); protected virtual void Map(IEndpointRouteBuilder e) => e.MapControllers(); } public class StartupProduction : Startup { protected override void Map(IEndpointRouteBuilder e) => e.MapControllers().RequireAuthorization(); }", "401")]
    // A hook is called with what its base class passes, and not by the host.
    [InlineData("UseStartup<Startup>()", "public abstract class Base { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => { ConfigureApi(e.MapGroup(\"\"), secured: false); e.MapGroup(\"admin\").RequireAuthorization().MapGet(\"/\", () => 1); }); protected abstract void ConfigureApi(RouteGroupBuilder api, bool secured); } public class Startup : Base { protected override void ConfigureApi(RouteGroupBuilder api, bool secured) { api.MapControllers(); if (secured) api.RequireAuthorization(); } }", "")]
    [InlineData("UseStartup<Startup>()", "public abstract class Base(IConfiguration c, bool secured) { " + Services + " public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => { var all = e.MapControllers(); if (secured) all.RequireAuthorization(); }); public IConfiguration C => c; } public class Startup(IConfiguration c) : Base(c, secured: false);", "")]
    // ConfigureServices runs before Configure, wherever it is written.
    [InlineData("UseStartup<Startup>()", "public class Startup { private Action<IEndpointConventionBuilder>? _secure; public void Configure(IApplicationBuilder app) => app.UseEndpoints(e => _secure?.Invoke(e.MapControllers())); public void ConfigureServices(IServiceCollection services) { services.AddControllers(); _secure = c => c.RequireAuthorization(); } }", "401")]
    // Nobody calls the methods of a static class but the source.
    [InlineData("Configure(app => ApiStartup.MapOpen(app))", "public static class ApiStartup { public static void MapOpen(IApplicationBuilder app) => app.UseEndpoints(e => e.MapControllers()); public static void MapSecured(IApplicationBuilder app) => app.UseEndpoints(e => e.MapControllers().RequireAuthorization()); }", "")]
    [InlineData("ConfigureServices(s => s.AddTransient<IStartupFilter, ApiFilter>())", "public class ApiFilter : IStartupFilter { public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => { app.UseEndpoints(e => e.MapGroup(\"\").RequireAuthorization().MapApi()); next(app); }; } " + SecuredApi, "401")]
    [InlineData("ConfigureServices(s => s.AddHostedService<ApiHost>())", "public class ApiHost(WebApplication app) : BackgroundService { protected override System.Threading.Tasks.Task ExecuteAsync(System.Threading.CancellationToken ct) { app.MapGroup(\"\").RequireAuthorization().MapApi(); return System.Threading.Tasks.Task.CompletedTask; } } " + SecuredApi, "401")]
    public void What_The_Host_Calls_Is_Startup_Code(string host, string types, string derived)
    {
        var compilation = Compile(library: null, $$"""
            using System;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Hosting;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.Configuration;
            using Microsoft.Extensions.DependencyInjection;
            using Microsoft.Extensions.Hosting;

            namespace Test;

            public sealed record OwnError(int Reason);
            public sealed record Order(int Id);

            public static class Program
            {
                public static void Main(string[] args) => Host.CreateDefaultBuilder(args).ConfigureWebHostDefaults(web => web.{{host}}).Build().Run();
            }

            {{types}}

            {{Controller}}
            """);
        compilation = compilation.WithOptions(compilation.Options.WithOutputKind(Microsoft.CodeAnalysis.OutputKind.ConsoleApplication));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));

        var result = SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test", Target = "typescript" });

        Assert.Equal(["200:Order", .. derived.Split(',', StringSplitOptions.RemoveEmptyEntries)], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void A_Method_Of_The_Startup_Class_That_Nothing_Calls_Says_Nothing()
    {
        var result = Extract("app.MapControllers();", helpers: "public static void Secure(WebApplication app) => app.MapControllers().RequireAuthorization();");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    /// <summary>The group comes from an indexer, which is not followed.</summary>
    private const string GroupFromIndexer = "public sealed class Routes(RouteGroupBuilder group) { public RouteGroupBuilder this[int version] => group; public static void MapApi(RouteGroupBuilder group) => new Routes(group)[1].MapControllers(); }";

    [Theory]
    [InlineData("Routes.MapApi(app.MapGroup(\"api\").RequireAuthorization());", GroupFromIndexer)]
    [InlineData("foreach (var g in from p in new[] { \"a\", \"b\" } select app.MapGroup(p).RequireAuthorization()) g.MapControllers();", "")]
    // What the container or reflection calls may be given the group that requires authorization, or the controllers.
    [InlineData("var api = app.MapGroup(\"api\").RequireAuthorization(); typeof(Routes).GetMethod(\"Map\")!.Invoke(null, [api]);", "public static class Routes { public static void Map(IEndpointRouteBuilder e) => e.MapControllers(); }")]
    [InlineData("services.AddSingleton<Action<IEndpointRouteBuilder>>(e => e.MapControllers()); foreach (var map in app.Services.GetServices<Action<IEndpointRouteBuilder>>()) map(app.MapGroup(\"api\").RequireAuthorization());", "")]
    [InlineData("services.AddSingleton<Action<IEndpointConventionBuilder>>(c => c.RequireAuthorization()); app.Services.GetRequiredService<Action<IEndpointConventionBuilder>>()(app.MapControllers());", "")]
    public void Controllers_Mapped_On_A_Route_Group_That_Cannot_Be_Followed_Warn(string setup, string helpers)
    {
        // Whether the group requires authorization is not visible here.
        var result = Extract(setup, helpers: helpers);

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Equal(["responses.controllerAuthorization"], Unreadable(result));
    }

    [Fact]
    public void A_Method_That_Returns_A_Builder_And_Cannot_Be_Read_Says_Nothing_Without_Authorization_In_Sight()
    {
        // The type does not say that it is a group: with no RequireAuthorization on one there is nothing to doubt.
        var result = Extract("Pick(app, app.MapGroup(\"api\")).Item1.MapControllers();", helpers: "private static (IEndpointRouteBuilder, int) Pick(IEndpointRouteBuilder e, IEndpointRouteBuilder g) => (g, 1);");

        Assert.Empty(Unreadable(result));
        Assert.Equal(["200:Order"], Arms(result, "Plain"));
    }

    [Fact]
    public void Controllers_Mapped_By_A_Method_Of_A_Referenced_Project_Are_Found()
    {
        const string Library = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            namespace Platform;

            public static class Endpoints
            {
                public static void MapPlatform(this WebApplication app) => app.MapGroup("api").RequireAuthorization().MapControllers();
            }
            """;

        var result = Extract("Platform.Endpoints.MapPlatform(app);", library: Library);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
        // Never called, it maps nothing.
        Assert.Equal(["200:Order"], Arms(Extract("app.MapControllers();", library: Library), "Plain"));
    }

    [Fact]
    public void Controllers_That_No_Visible_Code_Maps_Have_The_Conventions_Of_Their_MapControllers()
    {
        // Reflection calls the module: a MapControllers() the walk does not reach counts where it reaches none.
        const string Module = "public sealed class Module { public void Map(IEndpointRouteBuilder e) => e.MapGroup(\"api\").RequireAuthorization().MapControllers(); }";

        Assert.Equal(["200:Order", "401"], Arms(Extract("typeof(Module).GetMethod(\"Map\")!.Invoke(Activator.CreateInstance(typeof(Module)), [app]);", helpers: Module), "Plain"));
    }

    [Fact]
    public void A_Group_That_Cannot_Be_Followed_Next_To_Authorization_That_Is_Read_Says_Nothing()
    {
        // The operations have their 401 from the convention on the controllers.
        var result = Extract(
            "new Routes(app.MapGroup(\"api\"))[1].MapControllers().RequireAuthorization();",
            helpers: GroupFromIndexer);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void A_Helper_That_Maps_On_A_Group_And_Is_Never_Called_Says_Nothing()
    {
        // The server never runs it: the operations are anonymous, as it answers them.
        var result = Extract("", helpers: GroupFromIndexer);

        Assert.Empty(Unreadable(result));
        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Null(Requires(result, "Plain"));
    }

    [Fact]
    public void A_Group_That_Cannot_Be_Followed_Without_RequireAuthorization_In_Sight_Assumes_Nothing()
    {
        // No authorization is seen anywhere: the warning says what could not be followed, and
        // the operations stay as their attributes make them.
        var result = Extract("Routes.MapApi(app.MapGroup(\"api\"));", helpers: GroupFromIndexer);

        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("responses.controllerAuthorization", warning.Subject);
        Assert.Contains("nothing is assumed", warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("unknown content", warning.Message, StringComparison.Ordinal);
        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Null(Requires(result, "Plain"));
        Assert.Equal(["200:Order", "401"], Arms(result, "Mine"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
    }

    [Fact]
    public void A_Group_That_Cannot_Be_Followed_With_RequireAuthorization_In_Sight_Is_Of_Unknown_Content()
    {
        var result = Extract("Routes.MapApi(app.MapGroup(\"api\").RequireAuthorization(\"staff\"));", helpers: GroupFromIndexer);

        Assert.Equal(["responses.controllerAuthorization"], Unreadable(result));
        Assert.Equal(UnknownControllers, Requires(result, "Plain"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
    }

    [Theory]
    [InlineData("app.MapControllers();")]
    [InlineData("app.MapGroup(\"api\").MapControllers();")]
    [InlineData("app.UseEndpoints(endpoints => { endpoints.MapControllers(); });")]
    public void Controllers_Mapped_Without_A_Convention_Derive_Nothing_And_Do_Not_Warn(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Fact]
    public void RequireAuthorization_On_Other_Endpoints_Says_Nothing_About_Controllers()
    {
        var result = Extract("app.MapControllers(); app.MapGet(\"/health\", () => \"ok\").RequireAuthorization();");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
    }

    [Fact]
    public void The_Convention_Hides_A_Fallback_Policy()
    {
        // Every controller endpoint has authorization metadata then, so the fallback policy is
        // never evaluated for one.
        var result = Extract("""
            services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole("staff").Build());
            app.MapControllers().RequireAuthorization();
            """);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
    }

    // ── Config overrides, and the settings together ──

    [Fact]
    public void The_Config_Keys_Declare_The_Authorization_And_Replace_Detection()
    {
        Assert.Equal(["200:Order", "401"], Arms(Extract("", "responses:\n  fallbackAuthorization: authenticated"), "Plain"));
        Assert.Equal(["200:Order", "401", "403"], Arms(Extract("", "responses:\n  fallbackAuthorization: policy"), "Plain"));

        var denied = Extract(
            "services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());",
            "responses:\n  fallbackAuthorization: none");
        Assert.Equal(["200:Order"], Arms(denied, "Plain"));

        var convention = Extract("", "responses:\n  controllerAuthorization: policy");
        Assert.Equal(["200:Order", "401", "403"], Arms(convention, "Mine"));
        Assert.Equal(["200:Order"], Arms(convention, "Open"));

        // A key that is present ends the warning about what could not be read.
        var unreadable = Extract(
            "services.AddAuthorization(o => o.FallbackPolicy = Build());",
            "responses:\n  fallbackAuthorization: authenticated",
            helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");
        Assert.Empty(Unreadable(unreadable));
        Assert.Equal(["200:Order", "401"], Arms(unreadable, "Plain"));
    }

    [Fact]
    public void A_Derived_Arm_From_A_Fallback_Policy_Takes_A_Global_Body_Or_The_ProblemDetails()
    {
        const string Fallback = "services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build());";

        var global = Extract(Fallback + "services.Configure<MvcOptions>(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401)));" + ProblemDetailsPages);

        Assert.Equal(["200:Order", "401:ErrorInfo", "403:ProblemDetails?"], Arms(global, "Plain"));
    }

    [Fact]
    public void Nothing_Is_Read_For_A_Backend_Without_Controllers_Or_Without_These_Calls()
    {
        Assert.DoesNotContain(Extract("").Diagnostics, d => d.Code == "SW2009");
    }

    [Theory]
    // Review of #194: a policy set by a helper of a referenced project is in a syntax tree of
    // another compilation, which has to be asked for its semantic model.
    [InlineData("services.AddAuthorization(o => Shared.Policies.Fallback(o));")]
    [InlineData("services.AddAuthorization(o => Shared.Policies.WithScheme(o));")]
    public void A_Fallback_Policy_Set_By_A_Helper_Of_A_Referenced_Project_Is_Read(string setup)
    {
        var result = Extract(setup, library: """
            using Microsoft.AspNetCore.Authorization;

            namespace Shared;

            public static class Policies
            {
                private const string Scheme = "Bearer";

                public static void Fallback(AuthorizationOptions options)
                    => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

                public static void WithScheme(AuthorizationOptions options)
                    => options.FallbackPolicy = new AuthorizationPolicyBuilder(Scheme).RequireAuthenticatedUser().Build();
            }
            """);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    // #486: the whole registration is in a referenced project, and the startup code calls it.
    [InlineData("services.AddAuthorizationBuilder().SetFallbackPolicy(Authenticated.Build());")]
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());")]
    [InlineData("services.Configure<AuthorizationOptions>(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());")]
    [InlineData("services.AddAuthorization(Apply);")]
    [InlineData("services.AddAuthorization(o => o.FallbackPolicy = o.DefaultPolicy);")]
    [InlineData("Inner(services);")]
    [InlineData("void Local() => Inner(services); Local();")]
    public void A_Fallback_Policy_Registered_By_A_Referenced_Project_Is_Read(string registration)
    {
        var library = $$"""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.Extensions.DependencyInjection;

            namespace Platform;

            public static class AuthSetup
            {
                public static IServiceCollection AddAppAuth(this IServiceCollection services)
                {
                    {{(registration.Contains("Authenticated.Build", StringComparison.Ordinal)
                        ? registration.Replace("Authenticated.Build()", "new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()", StringComparison.Ordinal)
                        : registration)}}
                    return services;
                }

                private static void Apply(AuthorizationOptions options)
                    => options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

                private static void Inner(IServiceCollection services) => services.AddAuthorization(o => Apply(o));
            }
            """;

        var result = Extract("Platform.AuthSetup.AddAppAuth(services);", library: library);
        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Empty(Unreadable(result));

        // A setup method that nobody calls says nothing about this backend.
        var uncalled = Extract("", library: library);
        Assert.Equal(["200:Order"], Arms(uncalled, "Plain"));
        Assert.Empty(Unreadable(uncalled));
    }

    [Fact]
    public void The_Default_Policy_And_A_Global_Filter_Of_A_Referenced_Project_Are_Read()
    {
        const string Library = """
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Mvc.Authorization;
            using Microsoft.Extensions.DependencyInjection;

            namespace Platform;

            public static class AuthSetup
            {
                public static void AddStaff(IServiceCollection services)
                    => services.AddAuthorizationBuilder().SetDefaultPolicy(new AuthorizationPolicyBuilder().RequireRole("staff").Build());

                public static void AddFilter(IServiceCollection services) => services.AddControllers(o => o.Filters.Add(new AuthorizeFilter()));

                public static void AddBuilt(IServiceCollection services, AuthorizationPolicy policy)
                    => services.AddAuthorizationBuilder().SetFallbackPolicy(policy);
            }
            """;

        // The default policy is what RequireAuthorization() requires: a role, so 403 as well.
        Assert.Equal(
            ["200:Order", "401", "403"],
            Arms(Extract("Platform.AuthSetup.AddStaff(services); app.MapControllers().RequireAuthorization();", library: Library), "Plain"));
        Assert.Equal(
            ["200:Order", "401"],
            Arms(Extract("app.MapControllers().RequireAuthorization();", library: Library), "Plain"));

        var filter = Extract("Platform.AuthSetup.AddFilter(services);", library: Library);
        Assert.Equal(["200:Order", "401"], Arms(filter, "Plain"));
        Assert.Empty(Unreadable(filter));
        Assert.Equal(["200:Order"], Arms(Extract("", library: Library), "Plain"));

        // A policy that is built elsewhere is reported as one of the backend's own project is.
        var built = Extract("Platform.AuthSetup.AddBuilt(services, null!);", library: Library);
        Assert.Equal(["200:Order", "401", "403"], Arms(built, "Plain"));
        Assert.Equal(["responses.fallbackAuthorization"], Unreadable(built));
    }

    // ── The operation's authorization (#266) ──

    [Fact]
    public void A_Detected_Fallback_Policy_Is_The_Authorization_Of_The_Operations_Without_Their_Own()
    {
        var authenticated = Extract("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());");
        Assert.Equal("authenticated", Requires(authenticated, "Plain"));
        Assert.Null(Requires(authenticated, "Open"));
        Assert.Equal("authenticated", Requires(authenticated, "Mine"));
        Assert.Equal("authenticated; the role \"admin\"", Requires(authenticated, "Admin"));

        var policy = Extract("services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build());");
        Assert.Equal("authenticated; the fallback policy", Requires(policy, "Plain"));
        Assert.Null(Requires(policy, "Open"));
        Assert.Equal("authenticated", Requires(policy, "Mine"));
    }

    [Fact]
    public void A_Configured_Fallback_Policy_Is_The_Authorization_Too()
    {
        Assert.Equal("authenticated", Requires(Extract("", "responses:\n  fallbackAuthorization: authenticated"), "Plain"));
        Assert.Equal("authenticated; the fallback policy", Requires(Extract("", "responses:\n  fallbackAuthorization: policy"), "Plain"));
        Assert.Null(Requires(Extract("", "responses:\n  fallbackAuthorization: none"), "Plain"));
    }

    [Fact]
    public void An_Unreadable_Fallback_Policy_Takes_The_Global_Bodies_Of_401_And_403()
    {
        var result = Extract(
            "services.AddAuthorization(o => o.FallbackPolicy = Build()); services.Configure<MvcOptions>(o => o.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(401)));",
            helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        Assert.Equal(["responses.fallbackAuthorization"], Unreadable(result));
        Assert.Equal(["200:Order", "401:ErrorInfo", "403"], Arms(result, "Plain"));
    }

    [Fact]
    public void Unreadable_Authorization_Of_The_Controllers_Hides_A_Fallback_Policy_As_A_Readable_One_Does()
    {
        var result = Extract(
            "services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build()); app.MapControllers().RequireAuthorization(Build());",
            helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        Assert.Equal(UnknownControllers, Requires(result, "Plain"));
    }

    [Fact]
    public void A_Fallback_Policy_Still_Applies_Next_To_An_Unreadable_Global_AuthorizeFilter()
    {
        var result = Extract("""
            var filter = new AuthorizeFilter();
            services.AddControllers(o => o.Filters.Add(filter));
            services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole("staff").Build());
            """);

        Assert.Equal("authenticated; the fallback policy; the authorization of every controller, which could not be read", Requires(result, "Plain"));
        Assert.Equal(UnknownControllers, Requires(result, "Mine"));
        Assert.Null(Requires(result, "Open"));
    }

    [Fact]
    public void A_Convention_On_The_Controllers_Is_Part_Of_Every_Operations_Authorization()
    {
        var authenticated = Extract("app.MapControllers().RequireAuthorization();");
        Assert.Equal("authenticated", Requires(authenticated, "Plain"));
        Assert.Null(Requires(authenticated, "Open"));
        Assert.Equal("authenticated; the role \"admin\"", Requires(authenticated, "Admin"));

        var policy = Extract("app.MapControllers().RequireAuthorization(\"staff\");");
        Assert.Equal("authenticated; the policy of the controllers' RequireAuthorization", Requires(policy, "Plain"));
        Assert.Equal("authenticated; the policy of the controllers' RequireAuthorization", Requires(policy, "Mine"));
        Assert.Null(Requires(policy, "Open"));
    }

    // ── A global AuthorizeFilter among MVC's filters (#266) ──

    [Theory]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter()));")]
    [InlineData("services.AddMvc(o => o.Filters.Add(new AuthorizeFilter()));")]
    [InlineData("services.AddControllersWithViews(o => o.Filters.Add(new AuthorizeFilter()));")]
    [InlineData("services.AddControllers(o => o.Filters.Add<AuthorizeFilter>());")]
    [InlineData("services.Configure<MvcOptions>(o => o.Filters.Add(new AuthorizeFilter()));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())));")]
    public void A_Global_AuthorizeFilter_Requires_An_Authenticated_User_Of_Every_Operation(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Equal("authenticated", Requires(result, "Plain"));
        Assert.Equal(["200:Order", "401", "404"], Arms(result, "Get"));
        // [AllowAnonymous] still wins.
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Null(Requires(result, "Open"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
        Assert.Empty(Unreadable(result));
    }

    [Theory]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter(new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build())));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter(\"Staff\")));")]
    public void A_Global_AuthorizeFilter_With_A_Policy_Derives_403_As_Well(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        Assert.Equal("authenticated; the policy of the global AuthorizeFilter", Requires(result, "Plain"));
        // The filter's policy is combined with the action's own [Authorize].
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
    }

    [Fact]
    public void A_Fallback_Policy_Still_Applies_Next_To_A_Global_AuthorizeFilter()
    {
        var result = Extract("""
            services.AddControllers(o => o.Filters.Add(new AuthorizeFilter()));
            services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole("staff").Build());
            """);

        Assert.Equal("authenticated; the fallback policy", Requires(result, "Plain"));
        Assert.Equal("authenticated", Requires(result, "Mine"));
        Assert.Null(Requires(result, "Open"));
    }

    [Theory]
    [InlineData("var filter = new AuthorizeFilter(); services.AddControllers(o => o.Filters.Add(filter));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new StaffFilter()));")]
    [InlineData("services.AddControllers(o => o.Filters.Add<StaffFilter>());")]
    [InlineData("services.AddControllers(o => o.Filters.Add(Build()));")]
    [InlineData("services.AddControllers(o => o.Filters.Add(new AuthorizeFilter(Policy())));")]
    public void A_Global_AuthorizeFilter_That_Cannot_Be_Read_Warns_And_Counts_As_A_Policy_Of_Unknown_Content(string setup)
    {
        var result = Extract(setup, helpers: """
            private static AuthorizeFilter Build() => new AuthorizeFilter();
            private static AuthorizationPolicy Policy() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
            public sealed class StaffFilter : AuthorizeFilter { public StaffFilter() : base("Staff") { } }
            """);

        Assert.Equal(["responses.controllerAuthorization"], Unreadable(result));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2009" && d.Message.Contains("AuthorizeFilter", StringComparison.Ordinal));
        Assert.Equal(UnknownControllers, Requires(result, "Plain"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Plain"));
        // The filter's policy is combined with the action's own [Authorize].
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Mine"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Null(Requires(result, "Open"));
    }

    [Fact]
    public void The_Controller_Key_Replaces_Reading_The_Global_AuthorizeFilter()
    {
        var result = Extract(
            "var filter = new AuthorizeFilter(); services.AddControllers(o => o.Filters.Add(filter));",
            "responses:\n  controllerAuthorization: authenticated");

        Assert.Empty(Unreadable(result));
        Assert.Equal("authenticated", Requires(result, "Plain"));
        Assert.Null(Requires(result, "Open"));
    }

    [Fact]
    public void Other_Global_Filters_Say_Nothing_About_Authorization()
    {
        var result = Extract("services.AddControllers(o => o.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 409)));");

        Assert.Null(Requires(result, "Plain"));
        Assert.Empty(Unreadable(result));
    }

    // ── What SW2009 says about authorization it cannot read (#266) ──

    [Fact]
    public void The_Warning_Says_What_Is_Assumed_And_How_To_State_The_Truth()
    {
        var fallback = Assert.Single(
            Extract("services.AddAuthorization(o => o.FallbackPolicy = Build());", helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();").Diagnostics,
            d => d.Code == "SW2009");
        Assert.Contains(
            "It is taken as authorization of unknown content: every operation it applies to, unless it is [AllowAnonymous], gets a 401 and a 403 arm and is not anonymous, "
            + "so the TypeScript adapter calls onUnauthorized for its 401. ",
            fallback.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "Set responses.fallbackAuthorization in signweave.yaml to say what it requires: authenticated when only an authenticated user, policy when more, none when nothing.",
            fallback.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("taken as anonymous", fallback.Message, StringComparison.Ordinal);

        var controllers = Assert.Single(
            Extract("var filter = new AuthorizeFilter(); services.AddControllers(o => o.Filters.Add(filter));").Diagnostics,
            d => d.Code == "SW2009");
        Assert.Contains("It is taken as authorization of unknown content: every operation it applies to", controllers.Message, StringComparison.Ordinal);
        Assert.EndsWith(
            "Set responses.controllerAuthorization in signweave.yaml to say what it requires: authenticated when only an authenticated user, policy when more, none when nothing.",
            controllers.Message, StringComparison.Ordinal);
    }
}
