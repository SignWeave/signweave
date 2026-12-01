using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #44 / ADR 0018: 401/403 arms derived from authorization metadata — the responses the
/// authentication/authorization middleware produces before the action runs.
/// </summary>
public sealed class AuthDerivedArmsTests
{
    private static RestResource Extract(string source)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Dto(int X);
            {{source}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var controller = Assert.Single(Discovery.Run(compilation).Controllers);
        return RestExtractor.Extract(controller, new TypeRegistry(), new FilterContext("typescript", null))!;
    }

    /// <summary>
    /// The statuses of an operation's arms. Checks on the way that the operation's authorization
    /// and its derived arms agree (#266): it is anonymous exactly when it has no 401 arm, and has
    /// requirements exactly when it has a 403 arm, unless the action declares that arm itself.
    /// </summary>
    private static IEnumerable<int> Statuses(RestResource resource, string operation, bool own401 = false, bool own403 = false)
    {
        var op = resource.Operations.Single(o => o.Name == operation);
        var statuses = op.Responses.Select(r => r.StatusCode).ToList();
        if (op.Authorization is not null || !own401)
            Assert.Equal(op.Authorization is not null, statuses.Contains(401));
        if (op.Authorization is { Requirements.Count: > 0 } || !own403)
            Assert.Equal(op.Authorization is { Requirements.Count: > 0 }, statuses.Contains(403));
        return statuses;
    }

    /// <summary>The operation's authorization in words: null for an anonymous one.</summary>
    private static string? Describe(RestResource resource, string operation)
        => resource.Operations.Single(o => o.Name == operation).Authorization is { } authorization
            ? "authenticated" + string.Concat(authorization.Requirements.Select(r => "; " + r))
            : null;

    [Fact]
    public void No_Authorization_Metadata_Derives_Nothing()
    {
        var resource = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet] public Results<Ok<Dto>, NotFound> Get() => default!; }
            """);

        Assert.Equal([200, 404], Statuses(resource, "Get"));
    }

    [Fact]
    public void Bare_Authorize_On_The_Action_Derives_401_Only()
    {
        var resource = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [Authorize, HttpGet] public Results<Ok<Dto>, NotFound> Get() => default!; }
            """);

        Assert.Equal([200, 401, 404], Statuses(resource, "Get"));
        var unauthorized = resource.Operations.Single().Responses.Single(r => r.StatusCode == 401);
        Assert.Empty(unauthorized.BodyTypes);
    }

    [Fact]
    public void Authorize_On_The_Controller_Applies_To_Every_Action()
    {
        var resource = Extract("""
            [ApiController, Authorize, Route("t")] public sealed class TController : ControllerBase
            {
                [HttpGet] public Ok<Dto> Get() => default!;
                [HttpDelete] public NoContent Delete() => default!;
            }
            """);

        Assert.Equal([200, 401], Statuses(resource, "Get"));
        Assert.Equal([204, 401], Statuses(resource, "Delete"));
    }

    [Fact]
    public void Authorize_On_An_Abstract_Base_Controller_Is_Inherited()
    {
        var resource = Extract("""
            [ApiController, Authorize(AuthenticationSchemes = "Bearer")] public abstract class SecuredControllerBase : ControllerBase { }
            [Route("t")] public sealed class TController : SecuredControllerBase
            { [HttpGet] public Ok<Dto> Get() => default!; }
            """);

        Assert.Equal([200, 401], Statuses(resource, "Get"));
    }

    [Theory]
    [InlineData("[Authorize(Policy = \"Verified\")]")]
    [InlineData("[Authorize(\"Verified\")]")]
    [InlineData("[Authorize(Roles = \"Admin\")]")]
    [InlineData("[RequirePermission(\"orders.edit\")]")]
    public void An_Authorization_Requirement_Also_Derives_403(string attribute)
    {
        var resource = Extract($$"""
            public sealed class RequirePermissionAttribute : AuthorizeAttribute
            { public RequirePermissionAttribute(string permission) { Policy = "Permission:" + permission; } }
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { {{attribute}} [HttpGet] public Ok<Dto> Get() => default!; }
            """);

        Assert.Equal([200, 401, 403], Statuses(resource, "Get"));
    }

    [Fact]
    public void A_Requirement_On_The_Controller_Combines_With_A_Bare_Authorize_On_The_Action()
    {
        var resource = Extract("""
            [ApiController, Authorize(Roles = "Admin"), Route("t")] public sealed class TController : ControllerBase
            { [Authorize, HttpGet] public Ok<Dto> Get() => default!; }
            """);

        Assert.Equal([200, 401, 403], Statuses(resource, "Get"));
    }

    [Theory]
    [InlineData("[ApiController, Authorize, Route(\"t\")]", "[AllowAnonymous, HttpGet]")]
    [InlineData("[ApiController, AllowAnonymous, Route(\"t\")]", "[Authorize(Policy = \"Verified\"), HttpGet]")]
    public void AllowAnonymous_Anywhere_Wins(string controllerAttributes, string actionAttributes)
    {
        var resource = Extract($$"""
            {{controllerAttributes}} public sealed class TController : ControllerBase
            { {{actionAttributes}} public Ok<Dto> Get() => default!; }
            """);

        Assert.Equal([200], Statuses(resource, "Get"));
    }

    [Fact]
    public void Handler_ForbidHttpResult_And_Derived_403_Become_One_Bodyless_Arm()
    {
        var resource = Extract("""
            [ApiController, Route("t")] public sealed class TController : ControllerBase
            { [Authorize(Policy = "Verified"), HttpGet] public Results<Ok<Dto>, ForbidHttpResult> Get() => default!; }
            """);

        Assert.Equal([200, 401, 403], Statuses(resource, "Get", own403: true));
        var forbidden = Assert.Single(resource.Operations.Single().Responses, r => r.StatusCode == 403);
        Assert.Empty(forbidden.BodyTypes);
        Assert.False(forbidden.IsBodyOptional);
    }

    [Fact]
    public void Anonymous_Endpoint_That_Authenticates_Itself_Keeps_Its_Handler_401()
    {
        var resource = Extract("""
            [ApiController, Route("auth")] public sealed class AuthController : ControllerBase
            { [AllowAnonymous, HttpPost("refresh")] public Results<Ok<Dto>, UnauthorizedHttpResult> Refresh() => default!; }
            """);

        Assert.Equal([200, 401], Statuses(resource, "Refresh", own401: true));
        // Its own 401 is no requirement: the operation is anonymous.
        Assert.Null(Describe(resource, "Refresh"));
    }

    private const string OwnAttributes = """
        public sealed class RequirePermissionAttribute(string permission)
            : System.Attribute, IAuthorizationRequirementData, IAuthorizationRequirement
        {
            public string Permission { get; } = permission;
            public System.Collections.Generic.IEnumerable<IAuthorizationRequirement> GetRequirements() { yield return this; }
        }
        public sealed class StaffOnlyAttribute : System.Attribute, IAuthorizeData
        {
            public string? Policy { get; set; }
            public string? Roles { get; set; } = "staff";
            public string? AuthenticationSchemes { get; set; }
        }
        """;

    [Theory]
    // #119: an attribute that only carries requirements, on the action and on the controller …
    [InlineData("", "RequirePermission(\"items.delete\"), ")]
    [InlineData("RequirePermission(\"items.delete\"), ", "")]
    // … next to a bare [Authorize] …
    [InlineData("Authorize, ", "RequirePermission(\"items.delete\"), ")]
    // … and an IAuthorizeData that is no AuthorizeAttribute.
    [InlineData("", "StaffOnly, ")]
    [InlineData("StaffOnly, ", "")]
    public void An_Attribute_That_Is_No_AuthorizeAttribute_Derives_401_And_403(string controllerAttributes, string actionAttributes)
    {
        var resource = Extract(OwnAttributes + $$"""
            [{{controllerAttributes}}ApiController, Route("t")] public sealed class TController : ControllerBase
            { [{{actionAttributes}}HttpDelete] public Results<NoContent, NotFound> Delete() => default!; }
            """);

        Assert.Equal([204, 401, 403, 404], Statuses(resource, "Delete"));
    }

    [Fact]
    public void AllowAnonymous_Wins_Over_Requirement_Data()
    {
        var resource = Extract(OwnAttributes + """
            [RequirePermission("items.delete"), ApiController, Route("t")] public sealed class TController : ControllerBase
            { [AllowAnonymous, HttpDelete] public Results<NoContent, NotFound> Delete() => default!; }
            """);

        Assert.Equal([204, 404], Statuses(resource, "Delete"));
    }

    [Fact]
    public void Single_Response_Operation_Becomes_Multi_Status_When_Authentication_Is_Required()
    {
        var resource = Extract("""
            [ApiController, Authorize, Route("t")] public sealed class TController : ControllerBase
            { [HttpGet] public ActionResult<Dto> Get() => default!; }
            """);

        var responses = resource.Operations.Single().Responses;
        Assert.Equal([200, 401], responses.Select(r => r.StatusCode));
        Assert.Equal(new TypeId("Test.Dto"), Assert.IsType<NamedTypeRef>(responses[0].Type).Target);
    }

    [Theory]
    // #266: the operation carries the authorization its arms are derived from.
    [InlineData("", "", null)]
    [InlineData("", "Authorize, ", "authenticated")]
    [InlineData("Authorize, ", "", "authenticated")]
    [InlineData("Authorize(AuthenticationSchemes = \"Bearer\"), ", "", "authenticated")]
    [InlineData("", "Authorize(\"Verified\"), ", "authenticated; the policy \"Verified\"")]
    // White space is no policy, as ASP.NET Core reads it; a named Policy replaces the positional one.
    [InlineData("", "Authorize(Policy = \" \"), ", "authenticated")]
    [InlineData("", "Authorize(\"Admin\", Policy = \"\"), ", "authenticated")]
    [InlineData("Authorize(Roles = \"admin, ops\"), ", "Authorize, ", "authenticated; one of the roles \"admin\", \"ops\"")]
    [InlineData("Authorize(Roles = \"admin\"), ", "Authorize(Policy = \"Editors\"), ", "authenticated; the policy \"Editors\"; the role \"admin\"")]
    [InlineData("", "RequirePermission(\"items.delete\"), ", "authenticated; [RequirePermission]")]
    [InlineData("StaffOnly, ", "", "authenticated; [StaffOnly]")]
    [InlineData("Authorize(Roles = \"admin\"), ", "AllowAnonymous, ", null)]
    [InlineData("AllowAnonymous, ", "Authorize(Policy = \"Editors\"), ", null)]
    public void The_Operation_Says_What_It_Requires_And_Its_Arms_Agree(string controllerAttributes, string actionAttributes, string? expected)
    {
        var resource = Extract(OwnAttributes + $$"""
            [{{controllerAttributes}}ApiController, Route("t")] public sealed class TController : ControllerBase
            { [{{actionAttributes}}HttpGet] public Results<Ok<Dto>, NotFound> Get() => default!; }
            """);

        Assert.Equal(expected, Describe(resource, "Get"));
        Statuses(resource, "Get");
    }

    [Theory]
    [InlineData("[Authorize] public abstract class SecuredBase : ControllerBase { }", "SecuredBase", "authenticated")]
    [InlineData("[Authorize(Roles = \"admin\")] public abstract class SecuredBase : ControllerBase { }", "SecuredBase", "authenticated; the role \"admin\"")]
    [InlineData("[AllowAnonymous] public abstract class OpenBase : ControllerBase { }", "OpenBase", null)]
    public void A_Base_Class_Hands_Its_Authorization_Down(string baseClass, string baseName, string? expected)
    {
        var resource = Extract($$"""
            {{baseClass}}
            [ApiController, Authorize, Route("t")] public sealed class TController : {{baseName}}
            { [HttpGet] public Ok<Dto> Get() => default!; }
            """);

        Assert.Equal(expected, Describe(resource, "Get"));
        Statuses(resource, "Get");
    }
}
