using System.Net.Http.Headers;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #266, the premise of reading a global <c>AuthorizeFilter</c>: what a backend answers whose
/// MVC options add one (<c>AddControllers(o =&gt; o.Filters.Add(new AuthorizeFilter(…)))</c>), with
/// JWT bearer tokens. The filter guards every action that is not <c>[AllowAnonymous]</c>, its policy
/// is combined with the action's attributes, and a fallback policy still applies next to it.
/// </summary>
public sealed class GlobalAuthorizeFilterPremiseTests
{
    /// <summary>The backend: <paramref name="filter"/> is added to MVC's filters, <paramref name="authorization"/> configures the authorization options.</summary>
    public static string Backend(string filter, string authorization = "") => """
        using System.Text;
        using Microsoft.AspNetCore.Authentication.JwtBearer;
        using Microsoft.AspNetCore.Authorization;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.Authorization;
        using Microsoft.Extensions.DependencyInjection;
        using Microsoft.IdentityModel.Tokens;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers(o => o.Filters.Add(FILTER));
                services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o =>
                {
                    o.MapInboundClaims = false;
                    o.TokenValidationParameters = new TokenValidationParameters
                    {
                        ValidateIssuer = false,
                        ValidateAudience = false,
                        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes("KEY")),
                        RoleClaimType = "role",
                    };
                });
                services.AddAuthorization(o => { AUTHORIZATION });
            }
        }

        [ApiController, Route("plain")]
        public sealed class PlainController : ControllerBase
        {
            [HttpGet] public string Get() => "plain";
            [HttpGet("open"), AllowAnonymous] public string Open() => "open";
            [HttpGet("admin"), Authorize(Roles = "admin")] public string Admin() => "admin";
        }
        """
        .Replace("FILTER", filter, StringComparison.Ordinal)
        .Replace("AUTHORIZATION", authorization, StringComparison.Ordinal)
        .Replace("KEY", SessionBackend.SigningKey, StringComparison.Ordinal);

    private static string TokenFor(params string[] roles)
    {
        var claims = new Dictionary<string, object> { ["sub"] = "ann" };
        if (roles.Length > 0)
            claims["role"] = roles;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(SessionBackend.SigningKey)), SecurityAlgorithms.HmacSha256),
        });
    }

    /// <summary>The status of each path of the backend, for no token, a user, a user with the role staff and one with admin.</summary>
    private static async Task<string> StatusesAsync(string source)
    {
        await using var backend = await InlineBackend.HostAsync(source);
        var lines = new List<string>();
        foreach (var path in new[] { "/plain", "/plain/open", "/plain/admin" })
        {
            var statuses = new List<int>();
            foreach (var token in new[] { null, TokenFor(), TokenFor("staff"), TokenFor("admin") })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, path);
                if (token is not null)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var response = await backend.Http.SendAsync(request);
                statuses.Add((int)response.StatusCode);
            }
            lines.Add($"{path} {string.Join(",", statuses)}");
        }
        return string.Join(" | ", lines);
    }

    [Fact]
    public async Task A_Filter_Without_A_Policy_Requires_An_Authenticated_User_Except_Where_AllowAnonymous_Is()
        => Assert.Equal(
            "/plain 401,200,200,200 | /plain/open 200,200,200,200 | /plain/admin 401,403,403,200",
            await StatusesAsync(Backend("new Microsoft.AspNetCore.Mvc.Authorization.AuthorizeFilter()")));

    [Theory]
    [InlineData("new AuthorizeFilter(new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build())", "")]
    [InlineData("new AuthorizeFilter(\"Staff\")", "o.AddPolicy(\"Staff\", p => p.RequireRole(\"staff\"));")]
    public async Task A_Filter_With_A_Policy_Forbids_A_User_That_Fails_It_And_Combines_With_The_Actions_Own(string filter, string authorization)
        => Assert.Equal(
            "/plain 401,403,200,403 | /plain/open 200,200,200,200 | /plain/admin 401,403,403,403",
            await StatusesAsync(Backend(filter, authorization)));

    [Fact]
    public async Task A_Fallback_Policy_Still_Applies_Next_To_The_Filter()
        => Assert.Equal(
            "/plain 401,403,200,403 | /plain/open 200,200,200,200 | /plain/admin 401,403,403,200",
            await StatusesAsync(Backend(
                "new AuthorizeFilter()",
                "o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole(\"staff\").Build();")));
}
