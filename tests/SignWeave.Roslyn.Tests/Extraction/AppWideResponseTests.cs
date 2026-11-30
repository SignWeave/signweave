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
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using Microsoft.Extensions.DependencyInjection;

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
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = yaml is null ? null : ConfigLoader.Parse(yaml),
        });
    }

    private static Microsoft.CodeAnalysis.CSharp.CSharpCompilation Compile(string? library, string source)
        => library is null ? CompilationFixture.Build(source) : CompilationFixture.BuildWithProjectReference(library, source);

    /// <summary>The arms of an operation as <c>status:Body</c>, <c>?</c> behind an optional body.</summary>
    private static string[] Arms(ExtractionResult result, string operation)
        => result.Model.Rest.Single().Operations.Single(o => o.Name == operation).Responses
            .Select(r => r.BodyTypes.Count == 0
                ? r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : $"{r.StatusCode}:{string.Join("|", r.BodyTypes.Select(t => ((NamedTypeRef)t).Target.Value.Split('.')[^1]))}{(r.IsBodyOptional ? "?" : "")}")
            .ToArray();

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
    public void A_Fallback_Policy_Built_Elsewhere_Warns_Instead_Of_Guessing(string setup)
    {
        var result = Extract(setup, helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Equal(["responses.fallbackAuthorization"], Unreadable(result));
    }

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
    [InlineData("app.MapDefaultControllerRoute().RequireAuthorization();")]
    public void RequireAuthorization_On_The_Controllers_Derives_401(string setup)
    {
        var result = Extract(setup);

        Assert.Equal(["200:Order", "401"], Arms(result, "Plain"));
        Assert.Equal(["200:Order"], Arms(result, "Open"));
        Assert.Equal(["200:Order", "401", "403"], Arms(result, "Admin"));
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
    public void RequireAuthorization_With_A_Policy_Built_Elsewhere_Warns_Instead_Of_Guessing()
    {
        var result = Extract(
            "app.MapControllers().RequireAuthorization(Build());",
            helpers: "private static AuthorizationPolicy Build() => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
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

    [Fact]
    public void Controllers_Mapped_On_A_Route_Group_That_Cannot_Be_Followed_Warn()
    {
        // The group comes from elsewhere: whether it requires authorization is not visible here.
        var result = Extract("Map(app.MapGroup(\"api\").RequireAuthorization());", helpers: "private static void Map(RouteGroupBuilder group) => group.MapControllers();");

        Assert.Equal(["200:Order"], Arms(result, "Plain"));
        Assert.Equal(["responses.controllerAuthorization"], Unreadable(result));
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
}
