using Microsoft.AspNetCore.Mvc.Controllers;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #227, ADR 0028: the routes of an action. The first test pins what attribute routing makes
/// of <c>[Route]</c> and the HTTP method attributes together for
/// <see cref="InlineBackends.ActionRoutes"/>, as ApiExplorer reports it; the others hold the
/// generated .NET client to it.
/// </summary>
public sealed class ActionRouteRoundTripTests : IAsyncLifetime
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.ActionRoutes));

    private InlineBackend _backend = null!;

    public async Task InitializeAsync() => _backend = await InlineBackend.HostAsync(InlineBackends.ActionRoutes);

    public async Task DisposeAsync() => await _backend.DisposeAsync();

    [Fact]
    public void The_Framework_Combines_Route_And_Http_Method_Attributes()
        => Assert.Equal(
            [
                // No HTTP method attribute: every method, at the action's [Route] or the controller's.
                "ANY api/r → Bare",
                // A [Route] next to an HTTP method attribute with a template of its own: every method.
                "ANY api/r/extra → Templated",
                "ANY api/r/plain → NoVerb",
                "DELETE api/r/accepted → Accepted",
                // An absolute template replaces the controller's; "~/" is "/".
                "GET abs → Absolute",
                // Two templates: two routes.
                "GET api/r/a → Both",
                "GET api/r/b → Both",
                // [Route] gives the template, the attribute without one the HTTP method.
                "GET api/r/first → First",
                "GET api/r/g → Split",
                "GET api/r/item/{id} → Item",
                "GET api/r/second → Second",
                "GET api/r/tpl → Templated",
                // Two HTTP methods for one [Route].
                "GET api/r/verbs → Verbs",
                "GET tilde → Tilde",
                "PATCH api/r/accept → Accept",
                "POST api/r/one → Twice",
                "POST api/r/p → Split",
                "POST api/r/two → Twice",
                "POST api/r/verbs → Verbs",
                "PUT api/r/accept → Accept",
            ],
            _backend.Describe(d => "→ " + ((ControllerActionDescriptor)d.ActionDescriptor).ActionName));

    [Fact]
    public void An_Action_Has_One_Client_Method_And_One_Without_An_Http_Method_Has_None()
        => Assert.Equal(
            [
                "AbsoluteAsync", "AcceptAsync", "AcceptedAsync", "BothAsync", "FirstAsync", "ItemAsync", "SecondAsync", "SplitAsync",
                "TemplatedAsync", "TildeAsync", "TwiceAsync", "VerbsAsync",
            ],
            Client.Value.Methods("RoutesClient"));

    [Fact]
    public void What_The_Client_Does_Not_Call_Is_Reported()
        => Assert.Equal(
            [
                "Routes.Accept: SW2014", "Routes.Bare: SW2015", "Routes.Both: SW2014", "Routes.NoVerb: SW2015", "Routes.Split: SW2014",
                "Routes.Templated: SW2014", "Routes.Twice: SW2014", "Routes.Verbs: SW2014",
            ],
            Client.Value.Diagnostics.Where(d => d.Code is "SW2014" or "SW2015").Select(d => $"{d.Subject}: {d.Code}").Order());

    public static TheoryData<string, string, object?[]> Calls => new()
    {
        { "FirstAsync", "GET /api/r/first → First", [] },
        { "SecondAsync", "GET /api/r/second → Second", [] },
        { "ItemAsync", "GET /api/r/item/5 → Item 5", [5] },
        { "AbsoluteAsync", "GET /abs → Absolute", [] },
        { "TildeAsync", "GET /tilde → Tilde", [] },
        // Of several routes the first.
        { "TwiceAsync", "POST /api/r/one → Twice", [] },
        { "BothAsync", "GET /api/r/a → Both", [] },
        { "TemplatedAsync", "GET /api/r/tpl → Templated", [] },
        { "VerbsAsync", "GET /api/r/verbs → Verbs", [] },
        { "SplitAsync", "GET /api/r/g → Split", [] },
        { "AcceptAsync", "PUT /api/r/accept → Accept", [] },
        { "AcceptedAsync", "DELETE /api/r/accepted → Accepted", [] },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public async Task The_Client_Requests_The_Actions_First_Route(string method, string expected, object?[] arguments)
        => Assert.Equal(expected, await Client.Value.CallAsync(_backend, "RoutesClient", method, arguments));
}
