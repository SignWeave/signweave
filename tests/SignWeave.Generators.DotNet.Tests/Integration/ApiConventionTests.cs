using Microsoft.CodeAnalysis.CSharp;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #307: the statuses an API convention declares for an action are response arms, where
/// ApiExplorer lists them. Each test hosts one of <see cref="ApiConventionBackends"/>, asks its
/// ApiExplorer what every action declares, reads the same source with SignWeave, and compares the
/// two status by status. Where they differ, the difference is listed and explained.
/// </summary>
/// <remarks>
/// ApiExplorer's <c>default</c> response (<c>[ProducesDefaultResponseType]</c>) is left out of the
/// comparison: it is "any other status", which a client takes as its catch-all arm, and it gives
/// no arm (ADR 0019).
/// </remarks>
public sealed class ApiConventionTests
{
    [Fact]
    public async Task The_Convention_Statuses_Are_Arms_Where_ApiExplorer_Lists_Them()
    {
        var (explorer, differences) = await CompareAsync(ApiConventionBackends.Main);

        Assert.Equal(
            [
                "DELETE api/d/all/{id} 200:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "DELETE api/d/{id} 200:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "DELETE api/own/{id} 200:Item 410:ErrorInfo",
                "GET api/d 200:Item[]",
                "GET api/d/away/{id} 200:Item",
                "GET api/d/default/{id} default:ProblemDetails",
                "GET api/d/find 200:Item",
                "GET api/d/find/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/d/item/{itemId} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/d/json/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/d/named/{id} 200:Item 404:ProblemDetails",
                "GET api/d/own/{id} 200:Item",
                "GET api/d/search 200:Item",
                "GET api/d/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/derived/lookup/{id} 200:Item 404:ProblemDetails",
                "GET api/derived/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/first/{id} 202:Void 404:ProblemDetails",
                "GET api/inherits/lookup/{id} 200:Item 404:ProblemDetails",
                "GET api/inherits/{id} 200:Item",
                "GET api/meta/{id} 409:ProblemDetails",
                "GET api/own/find/{id} 200:Item 406:ErrorInfo",
                "GET api/own/long/{id} 200:Item",
                "GET api/own/nullable/{id} 200:Item",
                "GET api/own/status 200:Item 418:ErrorInfo",
                "GET api/own/{id} 200:Item 404:ErrorInfo",
                "GET api/plain/{id} 200:Item",
                "GET api/second/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "POST api/annotated/kickoff/{id} 200:Item 202:Void",
                "POST api/d 201:Item 400:ProblemDetails default:ProblemDetails",
                "POST api/d/async 201:Item 400:ProblemDetails default:ProblemDetails",
                "POST api/d/create 201:Item 400:ProblemDetails default:ProblemDetails",
                "POST api/d/make/{id} 201:Item 400:ProblemDetails default:ProblemDetails",
                "POST api/d/untyped 201:Void 400:ProblemDetails default:ProblemDetails",
                "POST api/first 201:Item 400:ProblemDetails default:ProblemDetails",
                "POST api/own/bulk 201:Void",
                "POST api/own/kickoff/{id} 202:Void",
                "POST api/own/stamp/{id} 200:Item 201:Receipt",
                "POST api/own/submit 202:Receipt 409:ErrorInfo",
                "PUT api/annotated/save/{id} 200:Item 204:Void",
                "PUT api/d/edit/{id} 204:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "PUT api/d/untyped/{id} 204:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "PUT api/d/update/{id} 204:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "PUT api/d/{id} 204:Void 400:ProblemDetails 404:ProblemDetails default:ProblemDetails",
                "PUT api/own/array 200:Item 409:ErrorInfo",
                "PUT api/own/numbers 200:Item",
                "PUT api/own/strings 200:Item 409:ErrorInfo",
            ],
            explorer);

        Assert.Equal(
            [
                // An untyped result takes no arm of the convention: its client takes every 2xx, with
                // the body read by its content type, as without a convention. The action's code
                // says the status: DELETE answers 204 and PUT 200 here, which the convention does
                // not declare.
                "DELETE api/d/{id} 200: Void | any 2xx, unknown?",
                "DELETE api/d/{id} 400: ProblemDetails | -",
                "DELETE api/d/{id} 404: ProblemDetails | -",
                // [ProducesDefaultResponseType] on the action replaces the return type's 200 in
                // ApiExplorer; SignWeave keeps it and gives the default response no arm (ADR 0019).
                "GET api/d/default/{id} 200: - | Item",
                // The return type's own 200 stays next to the convention's statuses, as next to
                // annotations (ADR 0019, addendum #273): the server writes what the action returns.
                "GET api/first/{id} 200: - | Item",
                // A success status without a type other than 200, 201 and 204 has the return
                // type's body, but optional: Accepted() answers it without one.
                "GET api/first/{id} 202: Void | Item?",
                // An annotation on the controller switches the convention off; the return type's
                // 200 stays next to it, as next to any annotation (#273).
                "GET api/meta/{id} 200: - | Item",
                // The same rule for an annotation without a type.
                "POST api/annotated/kickoff/{id} 202: Void | Item?",
                "POST api/d 200: - | Item",
                "POST api/d/async 200: - | Item",
                "POST api/d/create 200: - | Item",
                "POST api/d/make/{id} 200: - | Item",
                "POST api/d/untyped 200: - | any 2xx, unknown?",
                "POST api/d/untyped 201: Void | -",
                "POST api/d/untyped 400: ProblemDetails | -",
                "POST api/first 200: - | Item",
                "POST api/own/bulk 200: - | any 2xx, unknown?",
                "POST api/own/bulk 201: Void | -",
                "POST api/own/kickoff/{id} 200: - | Item",
                "POST api/own/kickoff/{id} 202: Void | Item?",
                "POST api/own/submit 200: - | Receipt",
                "PUT api/d/edit/{id} 200: - | Item",
                "PUT api/d/untyped/{id} 200: - | any 2xx, unknown?",
                "PUT api/d/untyped/{id} 204: Void | -",
                "PUT api/d/untyped/{id} 400: ProblemDetails | -",
                "PUT api/d/untyped/{id} 404: ProblemDetails | -",
                "PUT api/d/update/{id} 200: - | Item",
                "PUT api/d/{id} 200: - | any 2xx, unknown?",
                "PUT api/d/{id} 204: Void | -",
                "PUT api/d/{id} 400: ProblemDetails | -",
                "PUT api/d/{id} 404: ProblemDetails | -",
            ],
            differences);
    }

    [Fact]
    public async Task A_Convention_On_The_Assembly_Applies_Where_The_Controller_Has_None()
    {
        var (explorer, differences) = await CompareAsync(ApiConventionBackends.OnAssembly);

        Assert.Equal(
            [
                "GET api/a/{id} 200:Item 404:ProblemDetails default:ProblemDetails",
                "GET api/b/lookup/{id} 200:Item 404:ProblemDetails",
                "GET api/b/{id} 200:Item",
                "POST api/a 201:Item 400:ProblemDetails default:ProblemDetails",
            ],
            explorer);
        Assert.Equal(["POST api/a 200: - | Item"], differences);
    }

    [Fact]
    public async Task A_Response_Type_Among_The_Global_Filters_Switches_Conventions_Off()
    {
        var (explorer, differences) = await CompareAsync(ApiConventionBackends.GlobalFilter);

        Assert.Equal(["POST api/g 500:ErrorInfo"], explorer);
        Assert.Equal(["POST api/g 200: - | Item"], differences);
    }

    [Fact]
    public async Task A_Convention_Type_Of_A_Referenced_Assembly_Is_Read_From_Its_Metadata()
    {
        var (explorer, differences) = await CompareAsync(ApiConventionBackends.WithLibrary, ApiConventionBackends.Library);

        Assert.Equal(["POST api/l 201:Item 422:Problem"], explorer);
        Assert.Equal(
            [
                "POST api/l 200: - | Item",
                // A type of an assembly without its source is not generated (ADR 0014): its body
                // is handed out untyped, as for an annotation that names it.
                "POST api/l 422: Problem | unknown",
            ],
            differences);
    }

    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(ApiConventionBackends.Main));

    [Fact]
    public void The_Client_Has_The_Arms_Of_The_Convention()
    {
        var client = Client.Value.RestClients;

        // ActionResult<Item> Post(Item) under DefaultApiConventions.Post: 200, 201 and 400.
        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Item Value) : DefaultPostResult(200);", client);
        Assert.Contains("public sealed record Created(global::Backend.Client.Contracts.Item Value) : DefaultPostResult(201);", client);
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ProblemDetails? Value) : DefaultPostResult(400);", client);
        // ActionResult<Item> Update under DefaultApiConventions.Update: 204 without a body.
        Assert.Contains("public sealed record NoContent() : DefaultUpdateResult(204);", client);
        // The convention's 202 without a type: the success body, which may be absent.
        Assert.Contains("public sealed record Accepted(global::Backend.Client.Contracts.Item? Value) : OwnKickOffResult(202);", client);
        // The 200 and the 201 carry the same Item: EnsureSuccess() gives it, whichever arrived (#297, option F).
        Assert.Equal("Item", Client.Value.Success("DefaultPostResult"));
        // An untyped result takes no arm of the convention: its result has the arm of every 2xx only.
        Assert.Contains("Task<DefaultDeleteResult> DeleteAsync(int id,", client);
        Assert.Contains("Task<DefaultPutUntypedResult> PutUntypedAsync(int id, Item body,", client);
    }

    /// <summary>The client calls the backend with the default JSON options, which read property names as written; the backend writes them so too.</summary>
    private static Task<InlineBackend> HostMainAsync()
        => InlineBackend.HostAsync(
            ApiConventionBackends.Main,
            configure: services => Microsoft.Extensions.DependencyInjection.OptionsServiceCollectionExtensions.Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(services, o => o.JsonSerializerOptions.PropertyNamingPolicy = null));

    [Fact]
    public async Task The_Client_Reads_The_201_A_Convention_Declares()
    {
        await using var backend = await HostMainAsync();

        // It was Unexpected before #307: the operation declared 200 only.
        Assert.Equal(
            "POST /api/d → Created { Value = Item { Id = 7 } }",
            await Client.Value.CallAsync(backend, "DefaultClient", "PostAsync", Client.Value.Create("Item", 7)));
        Assert.Equal(
            "PUT /api/d/update/7 → NoContent { }",
            await Client.Value.CallAsync(backend, "DefaultClient", "UpdateAsync", 7, Client.Value.Create("Item", 7)));
    }

    [Fact]
    public async Task The_Client_Reads_A_202_With_And_Without_A_Body()
    {
        await using var backend = await HostMainAsync();

        Assert.Equal("POST /api/own/kickoff/0 → Accepted { Value =  }", await Client.Value.CallAsync(backend, "OwnClient", "KickOffAsync", 0));
        Assert.Equal("POST /api/own/kickoff/3 → Accepted { Value = Item { Id = 3 } }", await Client.Value.CallAsync(backend, "OwnClient", "KickOffAsync", 3));
        // The same for annotations without a type, and a 204 has no body.
        Assert.Equal("POST /api/annotated/kickoff/0 → Accepted { Value =  }", await Client.Value.CallAsync(backend, "AnnotatedClient", "KickOffAsync", 0));
        Assert.Equal("PUT /api/annotated/save/1 → NoContent { }", await Client.Value.CallAsync(backend, "AnnotatedClient", "SaveAsync", 1));
    }

    [Fact]
    public async Task An_Untyped_Action_Under_A_Convention_Succeeds_With_The_Status_Its_Code_Answers()
    {
        await using var backend = await HostMainAsync();

        // DefaultApiConventions.Delete declares 200, the action answers 204; Put declares 204, the action answers 200.
        Assert.Equal(("DELETE /api/d/1", null), await Client.Value.ResultAsync(backend, "DefaultClient", "DeleteAsync", 1));
        Assert.Equal(
            "PUT /api/d/untyped/1 → {\"Id\":5}",
            await Client.Value.CallAsync(backend, "DefaultClient", "PutUntypedAsync", 1, Client.Value.Create("Item", 5)));
    }

    [Fact]
    public async Task The_Convention_s_400_Is_The_ValidationProblemDetails_Of_The_Automatic_Validation()
    {
        var client = InlineDotNetClient.Generate(ApiConventionBackends.Main, validationArm: true);
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.ValidationProblemDetails? Value) : DefaultPostResult(400);", client.RestClients);
        await using var backend = await HostMainAsync();

        // The body misses its required member, so the framework refuses it with its errors.
        var (_, result) = await client.ResultAsync(backend, "DefaultClient", "PostAsync", [null]);
        var errors = result!.GetType().GetProperty("Value")!.GetValue(result)!.GetType().GetProperty("Errors")!.GetValue(result.GetType().GetProperty("Value")!.GetValue(result));
        Assert.NotEmpty((System.Collections.IDictionary)errors!);
    }

    /// <summary>
    /// Hosts the backend, and returns what ApiExplorer lists for each action and how SignWeave's
    /// arms differ from it: one line per status where they differ, e.g.
    /// <c>POST api/d 200: - | Item</c> for a status that only SignWeave has. A status without a
    /// body is <c>Void</c> in ApiExplorer's column and empty in SignWeave's; an untyped body is
    /// <c>unknown</c>.
    /// </summary>
    private static async Task<(string[] Explorer, string[] Differences)> CompareAsync(string source, string? library = null)
    {
        await using var backend = await InlineBackend.HostAsync(source, library: library);
        var explorer = backend.Describe(Explorer);
        var signWeave = Arms(library is null ? InlineBackend.Compile(source) : InlineBackend.CompileWithAssembly(source, library));
        var listed = backend.Describe(Statuses).ToDictionary(Route, Responses);

        Assert.Equal(listed.Keys.Order(StringComparer.Ordinal), signWeave.Keys.Order(StringComparer.Ordinal));
        var differences = new List<string>();
        foreach (var (route, arms) in signWeave.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var listedHere = listed[route];
            foreach (var status in listedHere.Keys.Union(arms.Keys).Order())
            {
                var theirs = listedHere.GetValueOrDefault(status, "-");
                var ours = arms.GetValueOrDefault(status, "-");
                if (theirs != ours && !(theirs == "Void" && ours == ""))
                    differences.Add($"{route} {status}: {theirs} | {ours}");
            }
        }
        return (explorer, differences.ToArray());

        static string Route(string line) => line[..line.IndexOf('#', StringComparison.Ordinal)].TrimEnd();

        static Dictionary<int, string> Responses(string line)
            => line[(line.IndexOf('#', StringComparison.Ordinal) + 1)..]
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(r => r.Split(':'))
                .ToDictionary(p => int.Parse(p[0], System.Globalization.CultureInfo.InvariantCulture), p => p[1]);
    }

    /// <summary>What ApiExplorer lists for an action, e.g. <c>201:Item 400:ProblemDetails default:ProblemDetails</c>.</summary>
    private static string Explorer(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => string.Join(" ", description.SupportedResponseTypes
            .OrderBy(r => r.IsDefaultResponse ? int.MaxValue : r.StatusCode)
            .Select(r => $"{(r.IsDefaultResponse ? "default" : r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture))}:{r.Type?.Name}"));

    /// <summary>The statuses ApiExplorer lists, without the default response, behind a <c>#</c>.</summary>
    private static string Statuses(Microsoft.AspNetCore.Mvc.ApiExplorer.ApiDescription description)
        => "# " + string.Join(" ", description.SupportedResponseTypes
            .Where(r => !r.IsDefaultResponse)
            .Select(r => $"{r.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{r.Type?.Name}"));

    /// <summary>SignWeave's arms of each action by its route, e.g. <c>POST api/d</c>: status and body.</summary>
    private static Dictionary<string, Dictionary<int, string>> Arms(CSharpCompilation compilation)
        => SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
            // The 400 of model validation (ADR 0035) is no part of what a convention declares.
            Config = global::SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(),
        }).Model.Rest
            .SelectMany(resource => resource.Operations.Select(op => (
                Route: $"{op.Method.ToString().ToUpperInvariant()} {string.Join("/", new[] { resource.RoutePrefix, op.Path }.Where(p => p.Length > 0))}",
                Arms: op.Responses.ToDictionary(r => r.StatusCode, Arm))))
            .ToDictionary(o => o.Route, o => o.Arms);

    /// <summary>
    /// The body of an arm: <c>Item</c>; <c>Item?</c> where it may be absent; <c>any 2xx, unknown?</c>
    /// for the success of an untyped result, which takes every success status.
    /// </summary>
    private static string Arm(RestResponse response)
        => (response.TakesAnySuccessStatus ? "any 2xx, " : "")
            + string.Join("|", response.BodyTypes.Select(Name))
            + (response.IsBodyOptional && response.BodyTypes.Count > 0 && response.StatusCode < 300 ? "?" : "");

    private static string Name(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value.Split('.', '+')[^1],
        ArrayTypeRef array => Name(array.Element) + "[]",
        PrimitiveRef { Kind: PrimitiveKind.Object } => "unknown",
        PrimitiveRef primitive => primitive.Kind.ToString(),
        BinaryRef => "file",
        _ => type.GetType().Name,
    };
}
