using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using TestAuthentication;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #119: an attribute that only carries authorization requirements
/// (<c>IAuthorizationRequirementData</c>, since ASP.NET Core 8) guards an action like
/// <c>[Authorize]</c> with a policy does, and so does an attribute that implements
/// <c>IAuthorizeData</c> without deriving from <c>AuthorizeAttribute</c>. The first tests ask a
/// real pipeline hosting <see cref="InlineBackends.RequirementData"/>; the others hold the
/// generated .NET client to it.
/// </summary>
public sealed class RequirementDataAuthorizationTests
{
    private static Task<InlineBackend> HostAsync()
        => InlineBackend.HostAsync(InlineBackends.RequirementData, services =>
        {
            services.AddAuthentication(HeaderAuthentication.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
            services.AddAuthorization();
        });

    [Theory]
    // An attribute that carries its requirement: nobody 401, the wrong caller 403.
    [InlineData("/api/perm", null, null, 401)]
    [InlineData("/api/perm", "ann", null, 403)]
    [InlineData("/api/perm", "ann", "writer", 200)]
    // On the controller it guards every action.
    [InlineData("/api/whole/inherited", null, null, 401)]
    [InlineData("/api/whole/inherited", "ann", null, 403)]
    [InlineData("/api/whole/inherited", "ann", "writer", 200)]
    // IAuthorizeData of the backend's own, with a role and without anything.
    [InlineData("/api/staff", null, null, 401)]
    [InlineData("/api/staff", "ann", null, 403)]
    [InlineData("/api/staff", "ann", "staff", 200)]
    [InlineData("/api/signed", null, null, 401)]
    [InlineData("/api/signed", "ann", null, 200)]
    // [AllowAnonymous] wins over all of them.
    [InlineData("/api/open", null, null, 200)]
    [InlineData("/api/whole/open", null, null, 200)]
    [InlineData("/api/free", null, null, 200)]
    public async Task The_Middleware_Enforces_Requirement_Data_Like_A_Policy(string url, string? user, string? roles, int status)
    {
        await using var backend = await HostAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (user is not null)
            request.Headers.Add("X-User", user);
        if (roles is not null)
            request.Headers.Add("X-Roles", roles);

        using var response = await backend.Http.SendAsync(request);

        Assert.Equal(status, (int)response.StatusCode);
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.RequirementData));

    [Theory]
    [InlineData("GuardedPermResult")]
    [InlineData("GuardedStaffResult")]
    [InlineData("WholeInheritedResult")]
    // What a custom IAuthorizeData requires is in its code: both arms, as for a policy (ADR 0018).
    [InlineData("GuardedSignedResult")]
    public void A_Guarded_Operation_Has_The_401_And_The_403_Arm(string result)
    {
        Assert.Contains($"public sealed record Unauthorized() : {result}(401);", Client.Value.RestClients);
        Assert.Contains($"public sealed record Forbidden() : {result}(403);", Client.Value.RestClients);
    }

    [Fact]
    public void AllowAnonymous_Leaves_The_Value()
    {
        Assert.Equal("string[]", Client.Value.Success("GuardedOpenResult"));
        Assert.Equal("string[]", Client.Value.Success("GuardedFreeResult"));
        Assert.Equal("string[]", Client.Value.Success("WholeOpenResult"));
        Assert.DoesNotContain("record Unauthorized() : GuardedOpenResult", Client.Value.RestClients);
        Assert.DoesNotContain("record Unauthorized() : WholeOpenResult", Client.Value.RestClients);
    }

    [Theory]
    [InlineData("GuardedClient", "PermAsync", "GET /api/perm → Unauthorized { }")]
    [InlineData("WholeClient", "InheritedAsync", "GET /api/whole/inherited → Unauthorized { }")]
    [InlineData("WholeClient", "OpenAsync", "GET /api/whole/open → Open")]
    public async Task The_Client_Reads_The_Middlewares_Answer_In_Its_Arm(string client, string method, string answer)
    {
        await using var backend = await HostAsync();

        Assert.Equal(answer, await Client.Value.CallAsync(backend, client, method));
    }
}
