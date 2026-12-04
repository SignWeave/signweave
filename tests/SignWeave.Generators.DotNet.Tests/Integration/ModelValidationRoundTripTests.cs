using SignWeave.Config;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #214, ADR 0035, for the .NET client: the automatic 400 of <c>[ApiController]</c> is an arm of
/// every operation whose request model binding can refuse, with a <c>ValidationProblemDetails</c>.
/// The backend is <see cref="InlineBackends.ModelValidation"/>, hosted; what the framework
/// answers is pinned by <see cref="ModelValidationResponseTests"/>.
/// </summary>
public sealed class ModelValidationRoundTripTests
{
    /// <summary>The default configuration: <c>responses.invalidModelState: validation</c>.</summary>
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.ModelValidation, validationArm: true));

    /// <summary><c>responses.invalidModelState: all</c>.</summary>
    private static readonly Lazy<InlineDotNetClient> AllClient = new(()
        => InlineDotNetClient.Generate(InlineBackends.ModelValidation, ConfigLoader.Parse("responses:\n  invalidModelState: all"), validationArm: true));

    private static void AssertHasArm(InlineDotNetClient client, string action)
    {
        Assert.Contains($"Task<Checked{action}Result> {action}Async(", client.RestClients);
        Assert.Contains($"public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? Value) : Checked{action}Result(400);", client.RestClients);
    }

    /// <summary>A result with the success arm and no 400 (#297: every method returns a result).</summary>
    private static void AssertHasNoArm(InlineDotNetClient client, string action)
    {
        Assert.Contains($"Task<Checked{action}Result> {action}Async(", client.RestClients);
        Assert.DoesNotContain("record BadRequest", client.Result($"Checked{action}Result"));
    }

    [Theory]
    // What is validated: a body, a query object, a form, a required text of the query or a
    // header, a validation attribute or [BindRequired].
    [InlineData("Body")]
    [InlineData("OptionalBody")]
    [InlineData("Filtered")]
    [InlineData("Upload")]
    [InlineData("Needed")]
    [InlineData("NeededHeader")]
    [InlineData("Ranged")]
    [InlineData("Short")]
    [InlineData("ShortName")]
    [InlineData("Bound")]
    public void By_Default_An_Operation_Whose_Request_Is_Validated_Returns_A_Result_With_The_400(string action)
        => AssertHasArm(Client.Value, action);

    [Theory]
    // Only converted from text, or a text of the route: the server answers 400 for a wrong
    // one, and the method throws for it, as for any status it does not declare.
    [InlineData("Number")]
    [InlineData("Maybe")]
    [InlineData("Flag")]
    [InlineData("OfKind")]
    [InlineData("At")]
    [InlineData("Key")]
    [InlineData("Small")]
    [InlineData("Numbers")]
    [InlineData("Header")]
    [InlineData("Parsed")]
    [InlineData("Rest")]
    [InlineData("Named")]
    // Nothing to refuse at all.
    [InlineData("None")]
    [InlineData("Token")]
    [InlineData("Text")]
    [InlineData("Defaulted")]
    [InlineData("Typed")]
    [InlineData("Texts")]
    public void By_Default_An_Operation_That_Only_Converts_Values_Has_No_400_Arm(string action)
        => AssertHasNoArm(Client.Value, action);

    [Theory]
    [InlineData("Number")]
    [InlineData("Maybe")]
    [InlineData("Flag")]
    [InlineData("OfKind")]
    [InlineData("At")]
    [InlineData("Key")]
    [InlineData("Small")]
    [InlineData("Numbers")]
    [InlineData("Header")]
    [InlineData("Parsed")]
    [InlineData("Rest")]
    [InlineData("Named")]
    [InlineData("Body")]
    [InlineData("Needed")]
    [InlineData("Ranged")]
    public void With_All_Every_Operation_Whose_Request_Can_Be_Refused_Returns_A_Result_With_The_400(string action)
        => AssertHasArm(AllClient.Value, action);

    [Theory]
    [InlineData("None")]
    [InlineData("Token")]
    [InlineData("Text")]
    [InlineData("Defaulted")]
    [InlineData("Typed")]
    [InlineData("Texts")]
    public void With_All_An_Operation_With_Nothing_To_Refuse_Has_No_400_Arm(string action)
        => AssertHasNoArm(AllClient.Value, action);

    [Fact]
    public async Task With_All_A_Blank_Text_In_The_Route_Arrives_In_The_Arm()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        var (sent, result) = await AllClient.Value.ResultAsync(backend, "CheckedClient", "NamedAsync", " ");

        Assert.Equal("GET /api/named/%20", sent);
        Assert.Equal("BadRequest", result!.GetType().Name);
    }

    [Fact]
    public async Task By_Default_A_Value_That_Cannot_Be_Converted_Is_An_Exception()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        // A blank text for a route value: a bug of the caller, answered with 400.
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Client.Value.CallAsync(backend, "CheckedClient", "NamedAsync", " "));

        Assert.Contains("400", (refused.InnerException ?? refused).Message);
    }

    [Fact]
    public void A_Controller_Without_ApiController_Has_No_Such_Arm()
    {
        var client = Client.Value.RestClients;
        var plain = client[client.IndexOf("public interface IUncheckedClient", StringComparison.Ordinal)..];

        Assert.DoesNotContain("BadRequest", plain[..plain.IndexOf("public sealed class UncheckedClient", StringComparison.Ordinal)]);
        Assert.DoesNotContain("record BadRequest", Client.Value.Result("UncheckedNumberResult"));
    }

    [Fact]
    public async Task An_Arm_The_Action_Declares_For_400_With_Another_Body_Holds_Either()
    {
        // Results<Ok<string[]>, BadRequest<Item>> Own(Item item): the action answers 400 with an
        // Item, the framework with a ValidationProblemDetails. Typed as Item alone, the
        // framework's answer was read as an Item without any of its members.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);
        var client = Client.Value;
        // One member per form, which a client tells apart (#269).
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? ValidationProblemDetails = null, global::Backend.Client.Contracts.Item? Item = null) : CheckedOwnResult(400);", client.RestClients);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");

        // The framework refuses a request without a body …
        var (_, refused) = await client.ResultAsync(backend, "CheckedClient", "OwnAsync", [null]);
        Assert.NotNull(refused!.GetType().GetProperty("ValidationProblemDetails")!.GetValue(refused));
        Assert.Null(refused.GetType().GetProperty("Item")!.GetValue(refused));

        // … and the action one it does not like.
        var own = await client.CallAsync(backend, "CheckedClient", "OwnAsync", client.Create("Item", 0));
        Assert.Equal("POST /api/own → BadRequest { ValidationProblemDetails = , Item = Item { Id = 0 } }", own);
    }

    [Theory]
    // What a typed client can still get wrong: a blank text, a number out of range, no body.
    [InlineData("NeededAsync", new object?[] { "" }, "GET /api/needed?q=", "q")]
    [InlineData("RangedAsync", new object?[] { 9 }, "GET /api/ranged?n=9", "n")]
    [InlineData("ShortAsync", new object?[] { "abc" }, "GET /api/short?q=abc", "q")]
    [InlineData("BodyAsync", new object?[] { null }, "POST /api/body", "")]
    // A required text of a header is a parameter the caller fills (#240): a blank one is refused.
    [InlineData("NeededHeaderAsync", new object?[] { "" }, "GET /api/needed-header [token: ]", "token")]
    public async Task The_Automatic_400_Arrives_In_The_Arm_With_Its_Errors(string method, object?[] arguments, string request, string field)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        var (sent, result) = await Client.Value.ResultAsync(backend, "CheckedClient", method, arguments);

        Assert.Equal(request, sent);
        Assert.Equal("BadRequest", result!.GetType().Name);
        dynamic problem = result.GetType().GetProperty("Value")!.GetValue(result)!;
        Assert.Equal("ValidationProblemDetails", ((object)problem).GetType().Name);
        Assert.Equal(400, (int?)problem.Status);
        var errors = (IEnumerable<KeyValuePair<string, string[]>>)problem.Errors;
        Assert.Contains(field, errors.Select(e => e.Key));
        Assert.All(errors, e => Assert.NotEmpty(e.Value));
    }

    [Fact]
    public async Task A_Valid_Request_Arrives_In_The_Ok_Arm()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.ModelValidation);

        Assert.Equal("GET /api/needed?q=a → CheckedNeededResult.Ok Needed a", await Client.Value.CallAsync(backend, "CheckedClient", "NeededAsync", "a"));
        Assert.Equal(
            "GET /api/needed-header [token: t] → CheckedNeededHeaderResult.Ok NeededHeader t",
            await Client.Value.CallAsync(backend, "CheckedClient", "NeededHeaderAsync", "t"));
    }

    // ── The backend turns the response off, or replaces it: what it says, hosted and read ──

    private static string With(string startup) => InlineBackends.ModelValidation + $$"""

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => {{startup}};
        }
        """;

    [Fact]
    public async Task A_Backend_That_Suppresses_The_Filter_Has_No_Arm_And_Answers_None()
    {
        var source = With("Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<ApiBehaviorOptions>(services, o => o.SuppressModelStateInvalidFilter = true)");
        var client = InlineDotNetClient.Generate(source, validationArm: true);
        await using var backend = await InlineBackend.HostAsync(source);

        Assert.DoesNotContain("record BadRequest", client.Result("CheckedRangedResult"));
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2009");
        Assert.Equal("GET /api/ranged?n=9 → Ranged 9", await client.CallAsync(backend, "CheckedClient", "RangedAsync", 9));
    }

    [Fact]
    public async Task A_Backend_With_A_Factory_Of_Its_Own_Has_No_Typed_Arm_And_A_Warning()
    {
        var source = With("""
            Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<ApiBehaviorOptions>(
                    services, o => o.InvalidModelStateResponseFactory = _ => new ObjectResult(new[] { "refused" }) { StatusCode = 422 })
            """);
        var client = InlineDotNetClient.Generate(source, validationArm: true);
        await using var backend = await InlineBackend.HostAsync(source);

        Assert.DoesNotContain("record BadRequest", client.Result("CheckedRangedResult"));
        Assert.Equal("responses.invalidModelState", Assert.Single(client.Diagnostics, d => d.Code == "SW2009").Subject);
        // The factory's response is no arm: EnsureSuccess() throws for it.
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => client.CallAsync(backend, "CheckedClient", "RangedAsync", 9));
        Assert.Contains("422", (refused.InnerException ?? refused).Message);
    }

    [Fact]
    public void The_Config_Key_Says_What_The_Source_Does_Not()
    {
        var source = With("""
            Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<ApiBehaviorOptions>(
                    services, o => o.InvalidModelStateResponseFactory = _ => new BadRequestObjectResult(new ValidationProblemDetails()))
            """);

        var client = InlineDotNetClient.Generate(source, ConfigLoader.Parse("responses:\n  invalidModelState: validation"), validationArm: true);

        Assert.Contains("Task<CheckedRangedResult> RangedAsync(", client.RestClients);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2009");
    }

    // ── A global arm for 400 (ADR 0032): the body is one or the other ──

    private static readonly string GlobalSource = InlineBackends.ModelValidation + """

        public sealed record ErrorInfo(string Code);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(
                    services, options => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 400)));
        }
        """;

    [Fact]
    public async Task With_A_Global_400_The_Arm_Holds_Either_Body()
    {
        var client = InlineDotNetClient.Generate(GlobalSource, validationArm: true);
        await using var backend = await InlineBackend.HostAsync(GlobalSource);

        // A client tells the validation problem, the global ErrorInfo and the action's own Item
        // apart by a member each always writes (#269): no SW2004, and one member per form.
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004");
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? ValidationProblemDetails = null, global::Backend.Client.Contracts.ErrorInfo? ErrorInfo = null) : CheckedRangedResult(400);", client.RestClients);
        // An operation with nothing to refuse has the global body alone.
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ErrorInfo? Value) : CheckedNoneResult(400);", client.RestClients);

        var (sent, result) = await client.ResultAsync(backend, "CheckedClient", "RangedAsync", 9);
        Assert.Equal("GET /api/ranged?n=9", sent);
        var problem = result!.GetType().GetProperty("ValidationProblemDetails")!.GetValue(result)!;
        var errors = (System.Collections.IDictionary)problem.GetType().GetProperty("Errors")!.GetValue(problem)!;
        Assert.True(errors.Contains("n"));
        Assert.Null(result.GetType().GetProperty("ErrorInfo")!.GetValue(result));
    }
}
