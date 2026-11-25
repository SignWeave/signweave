using Microsoft.Extensions.DependencyInjection;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #229: what ASP.NET Core does with a parameter whose type is registered in the container and
/// that names no source, asked of a hosted <see cref="InlineBackends.Services"/>. ApiExplorer
/// lists the parameters a request supplies; a service is none of them.
/// </summary>
public sealed class RegisteredServiceBindingTests
{
    [Theory]
    // Registered as a service of its own type, in every form: injected, and no parameter of the request.
    [InlineData("GET api/s/clock n:Query")]
    [InlineData("POST api/s/clock item:Body")]
    [InlineData("POST api/s/typed")]
    [InlineData("POST api/s/made")]
    [InlineData("POST api/s/built")]
    [InlineData("POST api/s/tried")]
    [InlineData("POST api/s/described")]
    [InlineData("POST api/s/helper")]
    // AddHttpClient<T>() registers the typed client and HttpClient.
    [InlineData("POST api/s/api")]
    [InlineData("POST api/s/http")]
    // A generic that is registered unbound.
    [InlineData("POST api/s/repo")]
    // Registered, but not under its own type: the body, like a type that is not registered.
    [InlineData("POST api/s/store store:Body")]
    [InlineData("POST api/s/worker worker:Body")]
    [InlineData("POST api/s/keyed keyed:Body")]
    [InlineData("POST api/s/keyed-named")]
    [InlineData("POST api/s/plain plain:Body")]
    // An attribute that names a source wins over the registration.
    [InlineData("POST api/s/explicit built:Body")]
    public async Task Under_ApiController_A_Type_The_Container_Resolves_Is_Injected(string described)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);

        Assert.Contains(described, backend.Describe(InlineBackend.Sources));
    }

    [Theory]
    [InlineData("typed", "Typed typed")]
    [InlineData("made", "Made made")]
    [InlineData("built", "Built built")]
    [InlineData("api", "Api api")]
    [InlineData("repo", "Repo Item")]
    [InlineData("helper", "Helper helper")]
    [InlineData("keyed-named", "KeyedNamed keyed")]
    // Read from the body: what was sent arrives.
    [InlineData("store", "Store sent")]
    [InlineData("worker", "Worker sent")]
    [InlineData("keyed", "Keyed sent")]
    [InlineData("plain", "Plain sent")]
    [InlineData("explicit", "Explicit sent")]
    public async Task The_Action_Gets_The_Service_Or_What_The_Body_Says(string route, string answer)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);

        Assert.Equal($"200 [\"{answer}\"]", await backend.SendAsync("POST", "/api/s/" + route, """{"name":"sent"}"""));
    }

    [Fact]
    public async Task Without_ApiController_Nothing_Is_Injected_Without_An_Attribute()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);

        // The binder creates an object of its own and fills it from the query …
        Assert.Equal("200 [\"Built q 5\"]", await backend.GetAsync("/plain/s/built?n=5&Name=q"));
        Assert.Equal("200 [\"Clock noon 5\"]", await backend.GetAsync("/plain/s/clock?n=5"));
        // … and fails where it cannot create one.
        Assert.Equal("InvalidOperationException", await backend.GetAsync("/plain/s/made?n=5"));
    }

    [Fact]
    public async Task With_DisableImplicitFromServicesParameters_A_Registered_Type_Is_The_Body_Again()
    {
        // The action with a service and a body then has two bodies, and the framework does not start.
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => InlineBackend.HostAsync(
            InlineBackends.Services,
            services => services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(o => o.DisableImplicitFromServicesParameters = true)));

        Assert.Contains("has more than one parameter that was specified or inferred as bound from request body", refused.Message);
        Assert.Contains("Clock clock", refused.Message);
    }

    [Theory]
    // A registration that no code calls is not in the container: the type is the body.
    [InlineData("POST api/s/dead dead:Body")]
    // A type with settable members that is registered is injected all the same.
    [InlineData("POST api/s/settings")]
    // Of the interfaces of Microsoft.AspNetCore.Http the framework binds the three of a form
    // from the request; IHttpContextAccessor is a service like any other.
    [InlineData("POST api/s/accessor")]
    [InlineData("POST api/s/file file:FormFile")]
    [InlineData("POST api/s/files files:FormFile")]
    [InlineData("POST api/s/fields fields:FormFile")]
    public async Task What_Is_Request_Data_And_What_A_Service(string described)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Services);

        Assert.Contains(described, backend.Describe(InlineBackend.Sources));
    }

    [Fact]
    public async Task The_Other_Collections_Of_A_Request_Are_Not_Bound_By_Mvc()
    {
        // IQueryCollection, IHeaderDictionary and IRequestCookieCollection are parameters of a
        // minimal API. MVC has no binder for them: it takes each for the body, which nothing can read.
        const string Source = """
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;

            namespace Backend;

            [ApiController, Route("api/c")]
            public class CollectionsController : ControllerBase
            {
                [HttpPost("query")] public string[] Query(IQueryCollection query) => [$"Query {query.Count}"];
                [HttpPost("headers")] public string[] Headers(IHeaderDictionary headers) => [$"Headers {headers.Count}"];
                [HttpPost("cookies")] public string[] Cookies(IRequestCookieCollection cookies) => [$"Cookies {cookies.Count}"];
            }
            """;
        await using var backend = await InlineBackend.HostAsync(Source);

        Assert.Equal(
            ["POST api/c/cookies cookies:Body", "POST api/c/headers headers:Body", "POST api/c/query query:Body"],
            backend.Describe(InlineBackend.Sources));
        Assert.NotEqual("200", (await backend.SendAsync("POST", "/api/c/query?a=1", "{}"))[..3]);
    }
}
