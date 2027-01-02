using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #475: controllers on a route group that a method of the backend returns, secures or is given.
/// A hosted backend answers a caller who is not signed in; the client has the 401 arm exactly
/// where that answer is a 401.
/// </summary>
public sealed class ControllerGroupTests
{
    private const string Group = "public static RouteGroupBuilder Api(this IEndpointRouteBuilder e) => e.MapGroup(\"\").RequireAuthorization();";

    [Theory]
    [InlineData("app.Api().MapControllers();", Group, true)]
    [InlineData("var v1 = app.Api().MapGroup(\"\").WithTags(\"v1\"); v1.MapControllers();", Group, true)]
    [InlineData("app.MapGroup(\"\").Secured().MapControllers();", "public static T Secured<T>(this T g) where T : IEndpointConventionBuilder { g.RequireAuthorization(); return g; }", true)]
    [InlineData("var g = app.MapGroup(\"\"); Routes.Secure(g); g.MapControllers();", "public static void Secure(RouteGroupBuilder g) => g.WithTags(\"x\").RequireAuthorization();", true)]
    [InlineData("var g = app.MapGroup(\"\"); g.MapControllers(); g.RequireAuthorization();", "", true)]
    [InlineData("app.MapControllers().Secured();", "public static void Secured(this IEndpointConventionBuilder e) => e.RequireAuthorization();", true)]
    [InlineData("app.Mapped().RequireAuthorization();", "public static ControllerActionEndpointConventionBuilder Mapped(this IEndpointRouteBuilder e) => e.MapControllers();", true)]
    [InlineData("Routes.Map(app.MapGroup(\"\").RequireAuthorization());", "public static void Map(IEndpointRouteBuilder e) { e.MapControllers(); }", true)]
    [InlineData("Routes.Map(app.MapGroup(\"\"));", "public static void Map(RouteGroupBuilder g) { g.RequireAuthorization(); g.MapControllers(); }", true)]
    [InlineData("Routes.Map(app);", "public static void Map(IEndpointRouteBuilder e) { e.MapControllers(); }", false)]
    [InlineData("var g = app.MapGroup(\"\"); g.MapGroup(\"admin\").RequireAuthorization(); g.MapControllers();", "", false)]
    [InlineData("var g = app.MapGroup(\"\"); g.MapGet(\"/health\", () => \"ok\").RequireAuthorization(); g.MapControllers();", "", false)]
    [InlineData("app.MapGroup(\"\").RequireAuthorization().Map();", "public static void Map(this IEndpointRouteBuilder e) => e.MapControllers();", true)]
    [InlineData("app.MapApi().RequireAuthorization();", "public static RouteGroupBuilder MapApi(this IEndpointRouteBuilder e) { var g = e.MapGroup(\"\"); g.MapControllers(); return g; }", true)]
    [InlineData("var g = app.MapGroup(\"\").RequireAuthorization(); g = g.MapGroup(\"\"); g = g.MapGroup(\"\"); g.MapControllers();", "", true)]
    [InlineData("RouteGroupBuilder Api() => app.MapGroup(\"\").RequireAuthorization(); Api().MapControllers();", "", true)]
    [InlineData("app.Api().MapControllers();", "public static IEndpointRouteBuilder Api(this IEndpointRouteBuilder e) => e.MapGroup(\"\").RequireAuthorization();", true)]
    [InlineData("app.MapGroup(\"\").Secured().MapControllers();", "extension(RouteGroupBuilder g) { public RouteGroupBuilder Secured() => g.RequireAuthorization(); }", true)]
    [InlineData("app.Group(\"\", g => g.MapControllers());", "public static void Group(this IEndpointRouteBuilder e, string prefix, System.Action<RouteGroupBuilder> map) => map(e.MapGroup(prefix).RequireAuthorization());", true)]
    [InlineData("new Routes.Module(app.MapGroup(\"\").RequireAuthorization()).Map();", "public sealed class Module(IEndpointRouteBuilder e) { public void Map() => e.MapControllers(); }", true)]
    [InlineData("foreach (var module in new Routes.IModule[] { new Routes.Api() }) module.Map(app);", "public interface IModule { void Map(IEndpointRouteBuilder e); } public sealed class Api : IModule { public void Map(IEndpointRouteBuilder e) => e.MapGroup(\"\").RequireAuthorization().MapControllers(); }", true)]
    [InlineData("app.Admin(true).MapControllers();", "public static IEndpointRouteBuilder Admin(this IEndpointRouteBuilder e, bool on) { if (!on) return e; e.MapGroup(\"admin\").RequireAuthorization().MapGet(\"/stats\", () => 1); return e; }", false)]
    [InlineData("app.MapGroup(\"\").Tagged().MapControllers();", "extension(RouteGroupBuilder g) { public RouteGroupBuilder Tagged() => g.WithTags(\"x\"); public RouteGroupBuilder Secured() => g.RequireAuthorization(); }", false)]
    [InlineData("app.MapControllers();", "public static void Unused(WebApplication app) => app.MapGroup(\"\").RequireAuthorization().MapControllers();", false)]
    [InlineData("app.MapGroup(\"\").RequireAuthorization().MapGroup(\"\").AllowAnonymous().MapControllers();", "", false)]
    [InlineData("foreach (var g in new List<RouteGroupBuilder> { app.MapGroup(\"\").RequireAuthorization() }) g.MapControllers();", "", true)]
    [InlineData("var api = app.MapGroup(\"\"); var all = new List<RouteGroupBuilder>(); all.Add(api); all.Add(app.MapGroup(\"/admin\")); foreach (var g in all) g.RequireAuthorization(); api.MapControllers();", "", true)]
    [InlineData("var api = app.MapGroup(\"\"); var all = new Dictionary<string, RouteGroupBuilder> { [\"api\"] = api }; foreach (var (name, g) in all) g.RequireAuthorization(); api.MapControllers();", "", true)]
    [InlineData("app.ApiAsync().GetAwaiter().GetResult().MapControllers();", "public static Task<RouteGroupBuilder> ApiAsync(this WebApplication app) => Task.FromResult(app.MapGroup(\"\").RequireAuthorization());", true)]
    [InlineData("foreach (var m in new Routes.IModule[] { new Routes.Api() }) m.Map(app);", "public interface IModule { Action<IEndpointRouteBuilder> Map { get; } } public sealed class Api : IModule { public Action<IEndpointRouteBuilder> Map { get; } = e => e.MapControllers().RequireAuthorization(); }", true)]
    [InlineData("foreach (var m in new Routes.IModule[] { new Routes.Api() }) { var g = app.MapGroup(\"\"); if (m.Secured) g.RequireAuthorization(); g.MapControllers(); }", "public interface IModule { bool Secured => false; } public sealed class Api : IModule { public bool Secured => true; }", true)]
    [InlineData("Routes.Module m = new Routes.Open(); var g = app.MapGroup(\"\"); if (m.Secured) g.RequireAuthorization(); g.MapControllers();", "public class Module { public virtual bool Secured => true; } public sealed class Open : Module { public override bool Secured => false; }", false)]
    [InlineData("var api = app.MapGroup(\"\").RequireAuthorization(); api.OpenInDevelopment(app.Environment); api.MapControllers();", "public static void OpenInDevelopment(this RouteGroupBuilder g, IHostEnvironment env) { if (!env.IsDevelopment()) return; g.AllowAnonymous(); }", true)]
    [InlineData("var c = app.MapControllers(); _ = app.Environment.IsDevelopment() ? c.AllowAnonymous() : c.RequireAuthorization();", "", true)]
    [InlineData("var c = app.MapControllers(); _ = app.Environment.EnvironmentName switch { \"Development\" => c.AllowAnonymous(), _ => c.RequireAuthorization() };", "", true)]
    [InlineData("var api = app.MapGroup(\"\").RequireAuthorization(); try { Routes.Open(api, app.Environment); } catch (InvalidOperationException) { } api.MapControllers();", "public static void Open(RouteGroupBuilder g, IHostEnvironment env) { if (!env.IsDevelopment()) throw new InvalidOperationException(); g.AllowAnonymous(); }", true)]
    [InlineData("var api = app.MapGroup(\"\").RequireAuthorization(); var health = app.MapGroup(\"/health\"); (app.Environment.IsDevelopment() ? api : health).AllowAnonymous(); api.MapControllers();", "", true)]
    [InlineData("var g = app.MapGroup(\"\").RequireAuthorization(); app.When(app.Environment.IsDevelopment(), () => g = app.MapGroup(\"\")); g.MapControllers();", "public static void When(this WebApplication app, bool condition, Action then) { if (condition) then(); }", true)]
    [InlineData("foreach (var (prefix, secured) in new[] { (\"\", true), (\"open\", false) }) { var g = app.MapGroup(prefix); if (secured) g.RequireAuthorization(); if (secured) g.MapControllers(); }", "", true)]
    [InlineData("foreach (var (prefix, tag) in new[] { (\"\", \"a\") }) { var g = app.MapGroup(prefix); g.WithTags(tag); g.MapControllers(); }", "", false)]
    [InlineData("unchecked { app.MapGroup(\"\").MapControllers(); } app.MapGroup(\"/a\").RequireAuthorization().MapGet(\"/b\", () => 1);", "", false)]
    [InlineData("for (var version = 1; version <= 2; version++) { var g = app.MapGroup(version == 1 ? \"old\" : \"\"); if (version == 2) { g.RequireAuthorization(); g.MapControllers(); } }", "", true)]
    [InlineData("var first = true; foreach (var p in new[] { \"old\", \"\" }) { var g = app.MapGroup(p); if (!first) { g.RequireAuthorization(); g.MapControllers(); } first = false; }", "", true)]
    [InlineData("app.Grp(a => a.Grp(b => b.Grp(c => c.Grp(d => d.Grp(f => f.MapControllers())))));", "public static void Grp(this IEndpointRouteBuilder e, Action<RouteGroupBuilder> map) { var g = e.MapGroup(\"\").RequireAuthorization(); map(g); }", true)]
    [InlineData("app.MapApi();", "public static void MapApi(this IEndpointRouteBuilder e) { (e as RouteGroupBuilder)?.RequireAuthorization(); e.MapControllers(); }", false)]
    [InlineData("app.MapApi();", "public static void MapApi(this IEndpointRouteBuilder e) { if (e is IEndpointConventionBuilder c) c.RequireAuthorization(); e.MapControllers(); }", false)]
    [InlineData("var c = new Routes.Context(app); foreach (var s in new Routes.IStep[] { new Routes.Secure(), new Routes.MapApi() }) s.Run(c);", "public sealed class Context(IEndpointRouteBuilder e) { public IEndpointRouteBuilder Current { get; set; } = e; } public interface IStep { void Run(Context c); } public sealed class MapApi : IStep { public void Run(Context c) => c.Current.MapControllers(); } public sealed class Secure : IStep { public void Run(Context c) => c.Current = c.Current.MapGroup(\"\").RequireAuthorization(); }", true)]
    [InlineData("new Routes.Router(app).Run();", "public sealed class Router(WebApplication app) { private IEndpointRouteBuilder _current = app; public void Run() { foreach (var step in new[] { \"secure\", \"map\" }) { if (step == \"map\") _current.MapControllers(); else _current = _current.MapGroup(\"\").RequireAuthorization(); } } }", true)]
    [InlineData("Routes.Hooks.Secure(app.MapControllers());", "public static class Hooks { public static readonly Action<IEndpointConventionBuilder> Secure; static Hooks() { Secure = c => c.RequireAuthorization(); } }", true)]
    [InlineData("var b = new Routes.ApiBuilder(); b.Mapped += c => c.RequireAuthorization(); b.Build(app);", "public sealed class ApiBuilder { public event Action<IEndpointConventionBuilder>? Mapped; public void Build(WebApplication app) => Mapped?.Invoke(app.MapControllers()); }", true)]
    [InlineData("var (api, admin) = Routes.Groups(app); api.MapControllers(); admin.RequireAuthorization().MapGet(\"/x\", () => 1);", "public static (RouteGroupBuilder Api, RouteGroupBuilder Admin) Groups(WebApplication app) => (app.MapGroup(\"\"), app.MapGroup(\"admin\"));", false)]
    [InlineData("foreach (var (name, b) in new (string, IEndpointConventionBuilder)[] { (\"api\", app.MapControllers()), (\"ping\", app.MapGet(\"/ping\", () => \"pong\")) }) b.RequireAuthorization();", "", true)]
    [InlineData("var m = new { Controllers = app.MapControllers(), Ping = app.MapGet(\"/ping\", () => \"pong\") }; m.Controllers.RequireAuthorization();", "", true)]
    [InlineData("var m = new { Controllers = app.MapControllers(), Ping = app.MapGet(\"/ping\", () => \"pong\") }; m.Ping.RequireAuthorization();", "", false)]
    [InlineData("Routes.MapAll(app, out var all); all.RequireAuthorization();", "public static void MapAll(WebApplication app, out ControllerActionEndpointConventionBuilder all) { all = app.MapControllers(); app.MapGet(\"/ping\", () => \"pong\"); }", true)]
    [InlineData("var groups = new List<IEndpointRouteBuilder>(); Routes.AddApi(app, groups); foreach (var g in groups) g.MapControllers();", "public static void AddApi(WebApplication app, List<IEndpointRouteBuilder> groups) => groups.Add(app.MapGroup(\"\").RequireAuthorization());", true)]
    [InlineData("var all = new[] { \"open\", \"\" }.Select(p => app.MapGroup(p).RequireAuthorization()).ToArray(); all[0].AllowAnonymous(); foreach (var g in all) g.MapControllers();", "", true)]
    [InlineData("app.MapGroup(\"\").Secured().MapControllers();", "public static RouteGroupBuilder Secured(this RouteGroupBuilder g, params string[] policies) { if (policies.Length == 0) g.RequireAuthorization(); else g.RequireAuthorization(policies); return g; }", true)]
    [InlineData("app.MapGroup(\"\").Secured().MapControllers();", "public static RouteGroupBuilder Secured(this RouteGroupBuilder g, params string[] policies) { foreach (var p in policies) g.RequireAuthorization(p); return g; }", false)]
    [InlineData("app.MapDefaultControllerRoute().RequireAuthorization();", "", false)]
    [InlineData("app.MapEndpoint<Routes.Controllers>(); app.MapGroup(\"/posts\").RequireAuthorization().MapEndpoint<Routes.Posts>();", "public static void MapEndpoint<T>(this IEndpointRouteBuilder e) where T : IEndpoint => T.Map(e); public interface IEndpoint { static abstract void Map(IEndpointRouteBuilder e); } public sealed class Posts : IEndpoint { public static void Map(IEndpointRouteBuilder e) => e.MapPost(\"/\", () => 1); } public sealed class Controllers : IEndpoint { public static void Map(IEndpointRouteBuilder e) => e.MapControllers(); }", false)]
    [InlineData("var h = new Routes.Holder(); h.Api = app.MapGroup(\"\"); h.Api.MapControllers();", "public sealed class Holder { private IEndpointRouteBuilder? _api; public IEndpointRouteBuilder Api { get => _api!; set { _api = value; ((RouteGroupBuilder)value).RequireAuthorization(); } } }", true)]
    [InlineData("_ = new Routes.Registry(app) { new Routes.Api() };", "public sealed class Api { public void Map(IEndpointRouteBuilder e) => e.MapControllers(); } public sealed class Registry(WebApplication app) : System.Collections.IEnumerable { private readonly RouteGroupBuilder _api = app.MapGroup(\"\").RequireAuthorization(); public void Add(Api m) => m.Map(_api); public System.Collections.IEnumerator GetEnumerator() => throw new NotSupportedException(); }", true)]
    [InlineData("_ = new Routes.Route(app.MapGroup(\"\").RequireAuthorization()) + (e => e.MapControllers());", "public sealed class Route(RouteGroupBuilder g) { private RouteGroupBuilder Group => g; public static Route operator +(Route r, Action<IEndpointRouteBuilder> map) { map(r.Group); return r; } }", true)]
    [InlineData("var c = app.MapControllers(); switch (Routes.Mode) { case \"jwt\": Console.Write(\"\"); goto case \"any\"; case \"any\": c.RequireAuthorization(); break; }", "public const string Mode = \"jwt\";", true)]
    [InlineData("var m = (Routes.IModule)Activator.CreateInstance(typeof(Routes.Secure), new Routes.Settings())!; m.Configure(app.MapControllers());", "public sealed class Settings; public interface IModule { void Configure(IEndpointConventionBuilder c); } public sealed class Secure(Settings s) : IModule { public Settings S => s; public void Configure(IEndpointConventionBuilder c) => c.RequireAuthorization(); }", true)]
    [InlineData("app.Configuration[\"Auth:Enabled\"] = \"true\"; var o = new Routes.Options(); app.Configuration.GetSection(\"Auth\").Bind(o); o.Apply(app.MapControllers());", "public sealed class Options { public bool Enabled { get; init; } public void Apply(IEndpointConventionBuilder c) { if (Enabled) c.RequireAuthorization(); } }", true)]
    [InlineData("var g = app.MapGroup(\"\").RequireAuthorization(); Routes.OpenInDebug(g); g.MapControllers();", "[System.Diagnostics.Conditional(\"DEBUG\")] public static void OpenInDebug(RouteGroupBuilder g) => g.AllowAnonymous();", true)]
    public async Task The_Client_Has_The_401_Arm_Where_The_Server_Answers_One(string map, string helper, bool secured)
    {
        var source = Backend.Replace("MAP", map, StringComparison.Ordinal).Replace("HELPER", helper, StringComparison.Ordinal);
        var client = InlineDotNetClient.Generate(source);
        await using var backend = await InlineBackend.HostAsync(source, ownMapping: true);

        Assert.Equal(secured ? "401" : "200 [\"plain\"]", await backend.SendAsync("GET", "/plain"));
        Assert.Equal(secured, client.RestClients.Contains("record Unauthorized", StringComparison.Ordinal));
        Assert.Equal(secured ? "GET /plain → Unauthorized { }" : "GET /plain → plain", await client.CallAsync(backend, "PlainClient", "GetAsync"));
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2009");
    }

    private const string Backend = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Text.Encodings.Web;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Authentication;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Routing;
        using Microsoft.Extensions.Configuration;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.Extensions.Hosting;
        using Microsoft.Extensions.Logging;
        using Microsoft.Extensions.Options;

        namespace Backend;

        public sealed class NobodyIsSignedIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
        {
            protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
        }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddAuthentication("None").AddScheme<AuthenticationSchemeOptions, NobodyIsSignedIn>("None", null);
                services.AddAuthorization();
                services.AddControllers();
            }

            // The test's host calls Map; of a startup class the code runs that ASP.NET Core calls: its Configure… methods.
            public static void Map(WebApplication app) => ConfigureEndpoints(app);

            private static void ConfigureEndpoints(WebApplication app)
            {
                MAP
            }
        }

        public static class Routes
        {
            HELPER
        }

        [ApiController, Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpGet] public ActionResult<string[]> Get() => new[] { "plain" };
        }
        """;
}
