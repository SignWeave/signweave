using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #46: the effective authorization of a hub (what connecting requires) and of its methods (what
/// an invocation requires), as <c>HubAuthorizationPremiseTests</c> pins it against a hosted hub
/// (ADR 0018, addendum).
/// </summary>
public sealed class HubAuthorizationTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;
        using SignWeave;

        namespace Test;

        public interface INone { }

        public sealed class AdminOnlyAttribute : AuthorizeAttribute
        {
            public AdminOnlyAttribute() => Policy = "admins";
        }

        """;

    private static IReadOnlyList<HubContract> Hubs(string source)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            Config = SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model.Hubs;
    }

    private static string? Describe(HubAuthorization? authorization)
        => authorization is null ? null : "authenticated" + string.Concat(authorization.Requirements.Select(r => "; " + r));

    [Fact]
    public void Authorize_On_The_Hub_Is_What_Connecting_And_Every_Invocation_Requires()
    {
        var hub = Hubs("""
            [Authorize, HubReceiver(typeof(INone))]
            public class SecureHub : Hub
            {
                public string Who() => "";
                [Authorize(Roles = "admin,ops")] public string Admin() => "";
                [Authorize(Policy = "Editors")] public string Edit() => "";
                [Authorize("Readers")] public string Read() => "";
                [AdminOnly] public string Custom() => "";
                [AllowAnonymous] public string Open() => "";
            }
            """).Single();

        Assert.Equal("authenticated", Describe(hub.Authorization));
        Assert.Equal(
            [
                ("Admin", "authenticated; one of the roles \"admin\", \"ops\""),
                ("Custom", "authenticated; [AdminOnly]"),
                ("Edit", "authenticated; the policy \"Editors\""),
                ("Open", null),
                ("Read", "authenticated; the policy \"Readers\""),
                ("Who", "authenticated"),
            ],
            hub.ServerMethods.Select(m => (m.Name, Describe(m.Authorization))).OrderBy(m => m.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void A_Base_Hubs_Attribute_Counts_And_A_Hub_Without_One_Requires_Nothing()
    {
        var hubs = Hubs("""
            [Authorize(Roles = "admin")]
            public abstract class AdminBase : Hub { }

            [HubReceiver(typeof(INone))]
            public class AdminHub : AdminBase
            {
                public string Ping() => "";
            }

            [HubReceiver(typeof(INone))]
            public class OpenHub : Hub
            {
                public string Ping() => "";
                [Authorize] public string Secret() => "";
            }
            """);

        var admin = hubs.Single(h => h.Name == "Admin");
        Assert.Equal("authenticated; the role \"admin\"", Describe(admin.Authorization));
        Assert.Equal("authenticated; the role \"admin\"", Describe(admin.ServerMethods.Single().Authorization));
        var open = hubs.Single(h => h.Name == "Open");
        Assert.Null(open.Authorization);
        Assert.Null(open.ServerMethods.Single(m => m.Name == "Ping").Authorization);
        Assert.Equal("authenticated", Describe(open.ServerMethods.Single(m => m.Name == "Secret").Authorization));
    }

    [Fact]
    public void A_Fallback_Policy_Guards_Connecting_To_A_Hub_Without_Attributes()
    {
        var hubs = Hubs("""
            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                    => services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
            }

            [HubReceiver(typeof(INone))]
            public class PlainHub : Hub
            {
                public string Ping() => "";
            }

            [AllowAnonymous, HubReceiver(typeof(INone))]
            public class PublicHub : Hub
            {
                public string Ping() => "";
            }
            """);

        Assert.Equal("authenticated", Describe(hubs.Single(h => h.Name == "Plain").Authorization));
        // The fallback policy guards the endpoint; an invocation is checked against the attributes alone.
        Assert.Null(hubs.Single(h => h.Name == "Plain").ServerMethods.Single().Authorization);
        Assert.Null(hubs.Single(h => h.Name == "Public").Authorization);
    }
}
