using AppWideResponsesBackend;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using TestAuthentication;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #53, the premises of ADR 0032 about settings in <c>Program.cs</c> that change what every
/// action answers: a fallback policy, an authorization convention on <c>MapControllers()</c>,
/// and status code pages with ProblemDetails. No generated client is involved: the requests are
/// written by hand, against a real pipeline.
/// </summary>
public sealed class AppWideResponsesTests
{
    private sealed record Answer(int Status, string? MediaType, string Body);

    private static async Task<WebApplication> StartAsync(
        Action<IServiceCollection> services,
        Action<WebApplication>? beforeAuthorization = null,
        Action<WebApplication>? afterAuthorization = null,
        Action<ControllerActionEndpointConventionBuilder>? controllers = null,
        Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
        {
            parts.ApplicationParts.Clear();
            parts.ApplicationParts.Add(new AssemblyPart(typeof(AppWideController).Assembly));
        });
        builder.Services.AddAuthentication(HeaderAuthentication.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, HeaderAuthentication>(HeaderAuthentication.SchemeName, null);
        services(builder.Services);

        var app = builder.Build();
        beforeAuthorization?.Invoke(app);
        app.UseAuthentication();
        app.UseAuthorization();
        afterAuthorization?.Invoke(app);
        if (map is not null)
        {
            map(app);
        }
        else
        {
            var mapped = app.MapControllers();
            controllers?.Invoke(mapped);
        }
        await app.StartAsync();
        return app;
    }

    private static async Task<Answer> Get(WebApplication app, string path, string? user = null, string? roles = null, string? accept = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/appwide/" + path);
        if (user is not null)
            request.Headers.Add("X-User", user);
        if (roles is not null)
            request.Headers.Add("X-Roles", roles);
        if (accept is not null)
            request.Headers.Add("Accept", accept);
        using var response = await app.GetTestClient().SendAsync(request);
        return new Answer((int)response.StatusCode, response.Content.Headers.ContentType?.MediaType, await response.Content.ReadAsStringAsync());
    }

    private static async Task<int> Status(WebApplication app, string path, string? user = null, string? roles = null)
        => (await Get(app, path, user, roles)).Status;

    // ── A fallback policy ──

    [Fact]
    public async Task A_Fallback_Policy_Guards_The_Actions_Without_Authorization_Metadata()
    {
        await using var app = await StartAsync(s => s.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build()));

        Assert.Equal(401, await Status(app, "plain"));
        Assert.Equal(200, await Status(app, "plain", user: "ann"));
        // Anonymous access still wins.
        Assert.Equal(200, await Status(app, "open"));
    }

    [Fact]
    public async Task A_Fallback_Policy_With_A_Requirement_Answers_403_And_Leaves_Actions_With_Their_Own_Metadata_Alone()
    {
        await using var app = await StartAsync(s => s.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireRole("staff").Build()));

        Assert.Equal(401, await Status(app, "plain"));
        Assert.Equal(403, await Status(app, "plain", user: "ann"));
        Assert.Equal(200, await Status(app, "plain", user: "ann", roles: "staff"));
        Assert.Equal(200, await Status(app, "open"));
        // [Authorize] and [Authorize(Roles = "admin")]: the fallback policy is not evaluated for them.
        Assert.Equal(200, await Status(app, "mine", user: "ann"));
        Assert.Equal(200, await Status(app, "admin", user: "ann", roles: "admin"));
    }

    // ── MapControllers().RequireAuthorization(…) ──

    [Fact]
    public async Task RequireAuthorization_On_The_Controllers_Requires_An_Authenticated_Caller()
    {
        await using var app = await StartAsync(s => s.AddAuthorization(), controllers: c => c.RequireAuthorization());

        Assert.Equal(401, await Status(app, "plain"));
        Assert.Equal(200, await Status(app, "plain", user: "ann"));
        Assert.Equal(200, await Status(app, "open"));
    }

    [Fact]
    public async Task RequireAuthorization_With_A_Policy_Applies_To_Every_Action_Also_Next_To_Its_Own_Metadata()
    {
        await using var app = await StartAsync(
            s => s.AddAuthorization(o => o.AddPolicy("staff", p => p.RequireRole("staff"))),
            controllers: c => c.RequireAuthorization("staff"));

        Assert.Equal(401, await Status(app, "plain"));
        Assert.Equal(403, await Status(app, "plain", user: "ann"));
        // Unlike a fallback policy, the convention is metadata of every endpoint: an action
        // under a plain [Authorize], which alone never answers 403, answers 403 here.
        Assert.Equal(403, await Status(app, "mine", user: "ann"));
        Assert.Equal(200, await Status(app, "mine", user: "ann", roles: "staff"));
        Assert.Equal(200, await Status(app, "open"));
    }

    [Fact]
    public async Task RequireAuthorization_On_A_Route_Group_Applies_To_The_Controllers_Mapped_On_It()
    {
        await using var app = await StartAsync(s => s.AddAuthorization(), map: a =>
        {
            var api = a.MapGroup("").RequireAuthorization();
            api.MapControllers();
        });

        Assert.Equal(401, await Status(app, "plain"));
        Assert.Equal(200, await Status(app, "plain", user: "ann"));
        Assert.Equal(200, await Status(app, "open"));
    }

    // ── AddProblemDetails() with UseStatusCodePages() ──

    [Fact]
    public async Task Status_Code_Pages_With_ProblemDetails_Fill_Every_Empty_Error_Response()
    {
        await using var app = await StartAsync(
            s => { s.AddAuthorization(); s.AddProblemDetails(); },
            beforeAuthorization: a => a.UseStatusCodePages());

        // An action's 404 without a body.
        var missing = await Get(app, "missing");
        Assert.Equal((404, "application/problem+json"), (missing.Status, missing.MediaType));
        Assert.Contains("\"status\":404", missing.Body);
        // The 401 and the 403 of the authorization middleware.
        Assert.Equal((401, "application/problem+json"), await StatusAndType(app, "mine"));
        Assert.Equal((403, "application/problem+json"), await StatusAndType(app, "admin", user: "ann"));
        // A path no action has.
        Assert.Equal((404, "application/problem+json"), await StatusAndType(app, "nowhere"));
    }

    [Fact]
    public async Task Status_Code_Pages_Leave_An_Error_Response_With_A_Body_Alone()
    {
        await using var app = await StartAsync(
            s => { s.AddAuthorization(); s.AddProblemDetails(); },
            beforeAuthorization: a => a.UseStatusCodePages());

        Assert.Equal(new Answer(404, "application/json", "\"gone\""), await Get(app, "missing-with-body"));
    }

    [Theory]
    [InlineData("application/json")]
    [InlineData("text/html")]
    [InlineData("application/xml")]
    [InlineData("image/png")]
    public async Task The_ProblemDetails_Body_Is_Written_Whatever_The_Request_Accepts(string accept)
    {
        await using var app = await StartAsync(
            s => { s.AddAuthorization(); s.AddProblemDetails(); },
            beforeAuthorization: a => a.UseStatusCodePages());

        Assert.Equal("application/problem+json", (await Get(app, "missing", accept: accept)).MediaType);
    }

    [Fact]
    public async Task Status_Code_Pages_Only_See_What_Runs_After_Them_In_The_Pipeline()
    {
        // Registered behind the authorization middleware, they fill an action's empty 404 but
        // never see the 401 that middleware answers. SignWeave does not read the order of the
        // pipeline, which is one reason why the body it adds is optional (ADR 0032).
        await using var app = await StartAsync(
            s => { s.AddAuthorization(); s.AddProblemDetails(); },
            afterAuthorization: a => a.UseStatusCodePages());

        Assert.Equal((404, "application/problem+json"), await StatusAndType(app, "missing"));
        Assert.Equal((401, null), await StatusAndType(app, "mine"));
    }

    [Fact]
    public async Task One_Of_The_Two_Calls_Alone_Writes_No_ProblemDetails()
    {
        await using (var pagesOnly = await StartAsync(s => s.AddAuthorization(), beforeAuthorization: a => a.UseStatusCodePages()))
            Assert.Equal((404, "text/plain"), await StatusAndType(pagesOnly, "missing"));

        await using (var problemDetailsOnly = await StartAsync(s => { s.AddAuthorization(); s.AddProblemDetails(); }))
            Assert.Equal(new Answer(404, null, ""), await Get(problemDetailsOnly, "missing"));
    }

    private static async Task<(int, string?)> StatusAndType(WebApplication app, string path, string? user = null)
    {
        var answer = await Get(app, path, user);
        return (answer.Status, answer.MediaType);
    }
}
