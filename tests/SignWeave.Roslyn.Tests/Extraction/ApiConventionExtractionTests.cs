using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #307: the statuses of the API convention that applies to an action are response arms, read as
/// ASP.NET Core's ApiExplorer reads them. <c>ApiConventionTests</c> of the .NET generator's tests
/// compares the rules with a hosted ApiExplorer; these tests hold each rule on its own.
/// </summary>
public sealed class ApiConventionExtractionTests
{
    private const string OnController = ", ApiConventionType(typeof(DefaultApiConventions))";

    // ── Which method of a convention matches ──

    [Theory]
    // Prefix of the method name: what follows starts with a capital.
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Get(int id) => new Item(id);", "200:Item 404:ProblemDetails")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> GetItem(int id) => new Item(id);", "200:Item 404:ProblemDetails")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Getaway(int id) => new Item(id);", "200:Item")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> FindItem(int id) => new Item(id);", "200:Item 404:ProblemDetails")]
    // Suffix of the parameter name: "itemId" ends in "Id" after a lower-case letter; "ID" and "valid" do not.
    [InlineData("[HttpGet(\"{itemId}\")] public ActionResult<Item> Get(int itemId) => new Item(itemId);", "200:Item 404:ProblemDetails")]
    [InlineData("[HttpGet(\"{itemID}\")] public ActionResult<Item> Get(int itemID) => new Item(1);", "200:Item")]
    [InlineData("[HttpGet(\"{valid}\")] public ActionResult<Item> Get(int valid) => new Item(1);", "200:Item")]
    // Any type for the id, any name and type for the model.
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Get(Guid id) => new Item(1);", "200:Item 404:ProblemDetails")]
    [InlineData("[HttpPost] public ActionResult<Item> CreateItem([FromBody] Item whatever) => whatever;", "200:Item 201:Item 400:ProblemDetails")]
    [InlineData("[HttpPut(\"{id}\")] public ActionResult<Item> Update(int id, Item item) => item;", "200:Item 204: 400:ProblemDetails 404:ProblemDetails")]
    [InlineData("[HttpPut(\"{id}\")] public ActionResult<Item> Edit(int id, Item item) => item;", "200:Item 204: 400:ProblemDetails 404:ProblemDetails")]
    [InlineData("[HttpDelete(\"{id}\")] public ActionResult<Item> Delete(int id) => new Item(id);", "200:Item 400:ProblemDetails 404:ProblemDetails")]
    // As many parameters as the convention method has.
    [InlineData("[HttpGet] public ActionResult<Item> Get() => new Item(1);", "200:Item")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Get(int id, string? q) => new Item(1);", "200:Item")]
    [InlineData("[HttpPut(\"{id}\")] public ActionResult<Item> Put(int id) => new Item(1);", "200:Item")]
    // No method of that name.
    [InlineData("[HttpPost] public ActionResult<Item> Store(Item item) => item;", "200:Item")]
    public void The_Name_And_The_Parameters_Choose_The_Convention_Method(string action, string arms)
        => Assert.Equal(arms, Arms(Extract(action, OnController)));

    private const string OwnConventions = """
        public static class Own
        {
            [ProducesResponseType(200), ProducesResponseType(404)]
            public static void Lookup(int id) { }

            [ProducesResponseType(200), ProducesResponseType(410)]
            public static void Archive(object id) { }

            [ProducesResponseType(200), ProducesResponseType(409)]
            public static void Replace(IEnumerable<object> items) { }

            [ProducesResponseType(201)]
            public static void Bulk(int count, params object[] rest) { }

            [ProducesResponseType(200), ProducesResponseType(418)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Suffix)]
            public static void Status() { }

            [ProducesResponseType(200), ProducesResponseType(422)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
            public static void Anything([ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)] string value) { }

            // Matches whatever Anything matches, and comes later: it never applies.
            [ProducesResponseType(200), ProducesResponseType(451)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)]
            public static void Fallback([ApiConventionNameMatch(ApiConventionNameMatchBehavior.Any)] string value) { }

            [ProducesResponseType(200), ProducesResponseType(406)]
            public static void Find(int? id) { }

            [ProducesResponseType(200), ProducesResponseType(413)]
            public static void Load(object[] items) { }
        }
        """;

    private const string OnOwn = ", ApiConventionType(typeof(Own))";

    [Theory]
    // The parameter's type is assignable to the convention parameter's: the same, int to int?
    // is not, long to int is not; anything to object; a list of strings to IEnumerable<object>.
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Lookup(int id) => new Item(id);", "200:Item 404:ProblemDetails")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Lookup(long id) => new Item(1);", "200:Item")]
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Lookup(int? id) => new Item(1);", "200:Item")]
    [InlineData("[HttpDelete(\"{id}\")] public ActionResult<Item> Archive(DateTime id) => new Item(1);", "200:Item 410:ProblemDetails")]
    [InlineData("[HttpPut] public ActionResult<Item> Replace(List<string> items) => new Item(1);", "200:Item 409:ProblemDetails")]
    [InlineData("[HttpPut] public ActionResult<Item> Replace(List<int> items) => new Item(1);", "200:Item")]
    [InlineData("[HttpPut] public ActionResult<Item> Replace(string[] items) => new Item(1);", "200:Item 409:ProblemDetails")]
    // int goes into int?; an array of a value type is no object[], one of a reference type is.
    [InlineData("[HttpGet(\"{id}\")] public ActionResult<Item> Find(int id) => new Item(id);", "200:Item 406:ProblemDetails")]
    [InlineData("[HttpPut] public ActionResult<Item> Load(int[] items) => new Item(1);", "200:Item")]
    [InlineData("[HttpPut] public ActionResult<Item> Load(string[] items) => new Item(1);", "200:Item 413:ProblemDetails")]
    // The parameter's name is exact by default.
    [InlineData("[HttpGet(\"{key}\")] public ActionResult<Item> Lookup(int key) => new Item(1);", "200:Item")]
    // A params array takes every parameter from its position on, also none.
    [InlineData("[HttpPut(\"{count}\")] public ActionResult<Item> Bulk(int count) => new Item(count);", "200:Item 201:Item")]
    [InlineData("[HttpPut(\"{count}\")] public ActionResult<Item> Bulk(int count, Item[] items, bool dry) => new Item(count);", "200:Item 201:Item")]
    // A string is no int, so Bulk does not match; Anything matches every name.
    [InlineData("[HttpPost] public ActionResult<Item> Bulk(string count) => new Item(1);", "200:Item 422:ProblemDetails")]
    // A suffix of the method name; any method name, where the first method that matches applies.
    [InlineData("[HttpGet] public ActionResult<Item> GetStatus() => new Item(1);", "200:Item 418:ProblemDetails")]
    // A suffix needs a lower-case letter in front of it.
    [InlineData("[HttpGet] public ActionResult<Item> GETStatus() => new Item(1);", "200:Item")]
    [InlineData("[HttpGet] public ActionResult<Item> Search(string q) => new Item(1);", "200:Item 422:ProblemDetails")]
    public void A_Convention_Of_The_Backend_Is_Matched_As_The_Framework_Matches_It(string action, string arms)
        => Assert.Equal(arms, Arms(Extract(action, OnOwn, types: OwnConventions)));

    [Fact]
    public void ApiConventionMethod_Names_The_Method_Whatever_The_Action_Is_Called()
    {
        const string action = "[HttpPost(\"{id}\"), ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))] public ActionResult<Item> Make(int id) => new Item(id);";

        Assert.Equal("200:Item 201:Item 400:ProblemDetails", Arms(Extract(action)));
        // It wins over the convention type, whose Get the name would match otherwise.
        Assert.Equal("200:Item 201:Item 400:ProblemDetails", Arms(Extract(action.Replace("Make(", "GetIt(", StringComparison.Ordinal), OnController)));
    }

    [Fact]
    public void ApiConventionMethod_On_An_Overridden_Method_Is_Inherited()
    {
        var result = Extract(
            "[HttpPost] public override ActionResult<Item> Make(Item item) => item;",
            baseMembers: "[ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Create))] public virtual ActionResult<Item> Make(Item item) => item;");

        Assert.Equal("200:Item 201:Item 400:ProblemDetails", Arms(result, "Make"));
    }

    // ── Where the convention types are ──

    private const string First = """
        public static class First
        {
            [ProducesResponseType(202), ProducesResponseType(404)]
            [ApiConventionNameMatch(ApiConventionNameMatchBehavior.Prefix)]
            public static void Get([ApiConventionNameMatch(ApiConventionNameMatchBehavior.Suffix)][ApiConventionTypeMatch(ApiConventionTypeMatchBehavior.Any)] object id) { }
        }
        """;

    private const string GetById = "[HttpGet(\"{id}\")] public ActionResult<Item> Get(int id) => new Item(id);";

    [Theory]
    // Several on one class: the first in the order they are written that has a match.
    [InlineData(", ApiConventionType(typeof(First)), ApiConventionType(typeof(DefaultApiConventions))", "", "", "200:Item 202:Item? 404:ProblemDetails")]
    [InlineData(", ApiConventionType(typeof(DefaultApiConventions)), ApiConventionType(typeof(First))", "", "", "200:Item 404:ProblemDetails")]
    // The controller's before its base class's.
    [InlineData(", ApiConventionType(typeof(DefaultApiConventions))", "[ApiConventionType(typeof(First))]", "", "200:Item 404:ProblemDetails")]
    [InlineData(", ApiConventionType(typeof(First))", "[ApiConventionType(typeof(DefaultApiConventions))]", "", "200:Item 202:Item? 404:ProblemDetails")]
    // The base class's alone.
    [InlineData("", "[ApiConventionType(typeof(First))]", "", "200:Item 202:Item? 404:ProblemDetails")]
    // The assembly's only where no class has one.
    [InlineData("", "", "[assembly: ApiConventionType(typeof(Test.First))]", "200:Item 202:Item? 404:ProblemDetails")]
    [InlineData(", ApiConventionType(typeof(DefaultApiConventions))", "", "[assembly: ApiConventionType(typeof(Test.First))]", "200:Item 404:ProblemDetails")]
    [InlineData(", ApiConventionType(typeof(Own))", "", "[assembly: ApiConventionType(typeof(Test.First))]", "200:Item")]
    // A type that has no match does not stop the search.
    [InlineData(", ApiConventionType(typeof(Own)), ApiConventionType(typeof(DefaultApiConventions))", "", "", "200:Item 404:ProblemDetails")]
    public void The_Convention_Types_Are_Tried_In_The_Framework_s_Order(string controllerAttributes, string baseAttributes, string assemblyAttributes, string arms)
        => Assert.Equal(arms, Arms(Extract(GetById, controllerAttributes, baseAttributes, assemblyAttributes, types: First + OwnConventions)));

    // ── When conventions do not apply ──

    [Theory]
    // Response metadata of the action, a method it overrides, the controller or a base class.
    [InlineData("[ProducesResponseType(typeof(Item), 200)] ", "", "")]
    [InlineData("[ProducesResponseType<Item>(200)] ", "", "")]
    [InlineData("[ProducesDefaultResponseType] ", "", "")]
    [InlineData("[Produces(typeof(Item))] ", "", "")]
    [InlineData("[Produces<Item>] ", "", "")]
    [InlineData("[Produces(\"application/json\", Type = typeof(Item))] ", "", "")]
    [InlineData("", ", ProducesResponseType(409)", "")]
    [InlineData("", "", "[ProducesResponseType(409)]")]
    public void Response_Metadata_Of_Its_Own_Switches_The_Convention_Off(string actionAttributes, string controllerAttributes, string baseAttributes)
    {
        var arms = Arms(Extract(actionAttributes + GetById, OnController + controllerAttributes, baseAttributes));

        Assert.DoesNotContain("404", arms, StringComparison.Ordinal);
    }

    [Fact]
    public void Response_Metadata_Of_An_Overridden_Method_Switches_The_Convention_Off()
        => Assert.Equal(
            "200:Item",
            Arms(Extract("[HttpGet(\"{id}\")] public override ActionResult<Item> Get(int id) => new Item(id);", OnController,
                baseMembers: "[ProducesResponseType<Item>(200)] public virtual ActionResult<Item> Get(int id) => new Item(id);")));

    [Theory]
    // A [Produces] without a type, also of a class derived from it, is no response metadata.
    [InlineData("[Produces(\"application/json\")] ")]
    [InlineData("[JsonOnly] ")]
    // Neither is [ProducesErrorResponseType]: it only types the convention's errors.
    [InlineData("[ProducesErrorResponseType(typeof(ErrorInfo))] ")]
    public void Other_Attributes_Leave_The_Convention_In_Force(string actionAttributes)
        => Assert.Contains("404:", Arms(Extract(actionAttributes + GetById, OnController)), StringComparison.Ordinal);

    [Fact]
    public void A_Controller_Without_ApiController_Gets_No_Convention()
    {
        Assert.Equal("200:Item", Arms(Extract(GetById, OnController, apiController: false)));
        Assert.Equal("200:Item", Arms(Extract(GetById, assemblyAttributes: "[assembly: ApiConventionType(typeof(DefaultApiConventions))]", apiController: false)));
    }

    [Theory]
    [InlineData("options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500))")]
    [InlineData("options.Filters.Add(new ProducesResponseTypeAttribute<ErrorInfo>(500))")]
    [InlineData("options.Filters.Add(new ProducesAttribute(typeof(Item)))")]
    [InlineData("options.Filters.Add(new ProducesDefaultResponseTypeAttribute())")]
    public void Response_Metadata_Among_The_Global_Filters_Switches_Conventions_Off(string filter)
    {
        var arms = Arms(Extract(GetById, OnController, program: $"services.AddControllers(options => {filter});"));

        Assert.DoesNotContain("404", arms, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Global_Produces_Without_A_Type_Leaves_Conventions_In_Force()
        => Assert.Contains("404:", Arms(Extract(GetById, OnController, program: "services.AddControllers(options => options.Filters.Add(new ProducesAttribute(\"application/json\")));")), StringComparison.Ordinal);

    [Fact]
    public void A_Global_Response_Type_Switches_Conventions_Off_Also_Where_The_Config_Declares_The_Global_Arms()
    {
        var config = new SignWeave.Config.SignWeaveConfig
        {
            Responses = new SignWeave.Config.ResponsesConfig { Global = [] },
        };
        var arms = Arms(Extract(GetById, OnController, program: "services.AddControllers(options => options.Filters.Add(new ProducesResponseTypeAttribute(typeof(ErrorInfo), 500)));", config: config));

        Assert.Equal("200:Item", arms);
    }

    // ── What the arms carry ──

    [Theory]
    // 200 and 201 without a type: the body the return type declares, also behind Task.
    [InlineData("[HttpPost] public async Task<ActionResult<Item>> Post(Item item) { await Task.Yield(); return item; }", "200:Item 201:Item 400:ProblemDetails")]
    [InlineData("[HttpPost] public ActionResult<List<Item>> Post(Item item) => new List<Item>();", "200:Item[] 201:Item[] 400:ProblemDetails")]
    // An untyped result takes no arm of the convention: any 2xx with a body of a type nobody
    // declares, or the status its result class says, as without a convention.
    [InlineData("[HttpPost] public IActionResult Post(Item item) => Created(\"/\", item);", "2xx:unknown?")]
    [InlineData("[HttpPost] public CreatedResult Post(Item item) => Created(\"/\", item);", "201:unknown?")]
    // An action without a result: a 200 without a body.
    [InlineData("[HttpDelete(\"{id}\")] public void Delete(int id) { }", "200: 400:ProblemDetails 404:ProblemDetails")]
    [InlineData("[HttpDelete(\"{id}\")] public Task Delete(int id) => Task.CompletedTask;", "200: 400:ProblemDetails 404:ProblemDetails")]
    // 204 never has a body.
    [InlineData("[HttpPut(\"{id}\")] public ActionResult<Item> Put(int id, Item item) => NoContent();", "200:Item 204: 400:ProblemDetails 404:ProblemDetails")]
    [InlineData("[HttpPut(\"{id}\")] public IActionResult Put(int id, Item item) => NoContent();", "2xx:unknown?")]
    public void An_Untyped_Status_Has_The_Body_ApiExplorer_Gives_It(string action, string arms)
        => Assert.Equal(arms, Arms(Extract(action, OnController)));

    [Fact]
    public void An_Untyped_Error_Status_Has_The_Default_Error_Type()
        => Assert.Equal(
            "200:Item 404:ErrorInfo",
            Arms(Extract(GetById, OnController + ", ProducesErrorResponseType(typeof(ErrorInfo))")));

    private const string Typed = """
        public static class Typed
        {
            [ProducesResponseType(typeof(Receipt), 202)]
            [ProducesResponseType(typeof(ErrorInfo), 409)]
            [ProducesResponseType(typeof(void), 200)]
            [ProducesResponseType(typeof(void), 201)]
            [ProducesResponseType(typeof(void), 404)]
            [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
            [ProducesDefaultResponseType]
            public static void Submit(object model) { }
        }
        """;

    [Fact]
    public void A_Typed_Status_Has_Its_Type_And_The_Default_Response_Gives_No_Arm()
    {
        var result = Extract("[HttpPost] public ActionResult<Item> Submit(Item model) => model;", ", ApiConventionType(typeof(Typed))", types: Typed);

        // typeof(void) for 200 and 201 is the return type's body in ApiExplorer; for 404 no body.
        Assert.Equal("200:Item 201:Item 202:Receipt 404: 409:ErrorInfo 503:ProblemDetails", Arms(result, "Submit"));
        // A type that only the convention names is generated.
        Assert.Contains(result.Model.Types, t => t.Id.Value == "Test.Receipt");
    }

    [Fact]
    public void An_Untyped_Result_Generates_No_Type_Only_The_Convention_Names()
    {
        var result = Extract("[HttpPost] public IActionResult Submit(Item model) => Ok(model);", ", ApiConventionType(typeof(Typed))", types: Typed);

        Assert.Equal("2xx:unknown?", Arms(result, "Submit"));
        Assert.DoesNotContain(result.Model.Types, t => t.Id.Value == "Test.Receipt");
    }

    [Fact]
    public void A_Status_The_Authorization_Derives_Joins_The_Convention_s_Status()
    {
        const string types = """
            public static class Guarded
            {
                [ProducesResponseType(200), ProducesResponseType(401), ProducesResponseType(403)]
                public static void Read(int id) { }
            }
            """;
        const string action = "[HttpGet(\"{id}\"), Authorize] public ActionResult<Item> Read(int id) => new Item(id);";

        var convention = Extract(action, ", ApiConventionType(typeof(Guarded))", types: types);
        var annotated = Extract("[ProducesResponseType(200), ProducesResponseType(401), ProducesResponseType(403)] " + action, types: types);

        // As the same annotations on the action: one arm per status (ADR 0017, ADR 0018).
        Assert.Equal(Arms(annotated, "Read"), Arms(convention, "Read"));
        Assert.Equal("200:Item 401:ProblemDetails 403:ProblemDetails", Arms(convention, "Read"));
    }

    [Theory]
    [InlineData("[HttpDelete(\"{id}\")] public IActionResult Delete(int id) => NoContent();")]
    [InlineData("[HttpDelete(\"{id}\")] public ActionResult Delete(int id) => NoContent();")]
    [InlineData("[HttpDelete(\"{id}\")] public async Task<IActionResult> Delete(int id) { await Task.Yield(); return NoContent(); }")]
    [InlineData("[HttpDelete(\"{id}\")] public IResult Delete(int id) => Results.NoContent();")]
    public void An_Untyped_Result_Takes_No_Arm_Of_A_Convention_And_Keeps_Its_Warning(string action)
    {
        var withConvention = Extract(action, OnController);
        var without = Extract(action);

        Assert.Equal("2xx:unknown?", Arms(withConvention));
        Assert.Equal(Arms(without), Arms(withConvention));
        Assert.Equal(
            Assert.Single(without.Diagnostics, d => d.Code == "SW2006").Message,
            Assert.Single(withConvention.Diagnostics, d => d.Code == "SW2006").Message);
    }

    [Fact]
    public void An_Untyped_Override_Takes_No_Arm_Of_A_Convention()
        => Assert.Equal(
            "2xx:unknown?",
            Arms(Extract(
                "[HttpPut(\"{id}\")] public override IActionResult Put(int id, Item item) => Ok(item);",
                ", ApiConventionType(typeof(Untyped))",
                baseMembers: "public virtual IActionResult Put(int id, Item item) => Ok(item);",
                types: "public static class Untyped { [ProducesResponseType(204), ProducesResponseType(400)] public static void Put(object id, object item) { } }")));

    [Theory]
    // Accepted() may answer without a body: another success status than 200 and 201 without a
    // type has the success body, but optional.
    [InlineData("Untyped202", "200:Item 202:Item?")]
    [InlineData("Untyped207", "200:Item 207:Item?")]
    public void An_Untyped_Success_Status_Other_Than_200_And_201_Has_An_Optional_Body(string convention, string arms)
    {
        const string types = """
            public static class Untyped202 { [ProducesResponseType(202)] public static void KickOff(object item) { } }
            public static class Untyped207 { [ProducesResponseType(207)] public static void KickOff(object item) { } }
            """;
        Assert.Equal(arms, Arms(Extract("[HttpPost] public ActionResult<Item> KickOff(Item item) => Accepted();", $", ApiConventionType(typeof({convention}))", types: types)));
    }

    [Theory]
    // The same rules for an annotation on the action: 202 may come without a body, 204 never has one.
    [InlineData("[HttpPost, ProducesResponseType(200), ProducesResponseType(202)] public ActionResult<Item> KickOff(Item item) => Accepted();", "200:Item 202:Item?")]
    [InlineData("[HttpPut, ProducesResponseType(200), ProducesResponseType(204)] public ActionResult<Item> Save(Item item) => NoContent();", "200:Item 204:")]
    public void An_Annotation_Without_A_Type_Follows_The_Same_Body_Rules(string action, string arms)
        => Assert.Equal(arms, Arms(Extract(action)));

    [Theory]
    // The automatic validation answers 400 with a ValidationProblemDetails, so the convention's untyped 400 is one.
    [InlineData("", "200:Item 201:Item 400:ValidationProblemDetails")]
    // Another error type joins it: the server answers 400 with either.
    [InlineData(", ProducesErrorResponseType(typeof(ErrorInfo))", "200:Item 201:Item 400:ErrorInfo|ValidationProblemDetails")]
    public void The_Convention_s_400_Has_The_Body_Of_The_Automatic_Validation(string controllerAttributes, string arms)
        => Assert.Equal(arms, Arms(Extract("[HttpPost] public ActionResult<Item> Post(Item item) => item;", OnController + controllerAttributes, validationArm: true)));

    [Fact]
    public void A_Convention_Of_A_Referenced_Assembly_Is_Read_From_Its_Metadata()
    {
        // The library is an assembly without its source, as a package is.
        using var image = new MemoryStream();
        var emitted = CompilationFixture.Build(
            """
            using Microsoft.AspNetCore.Mvc;
            namespace Library;
            public static class Shared
            {
                [ProducesResponseType(200), ProducesResponseType(404)]
                public static void Fetch(int id) { }
            }
            """,
            "SharedConventions").Emit(image);
        Assert.True(emitted.Success);
        var compilation = CompilationFixture.Build(
            """
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record Item(int Id);
            [ApiController, Route("items"), ApiConventionType(typeof(Library.Shared))]
            public sealed class ItemsController : ControllerBase
            {
                [HttpGet("{id}")] public ActionResult<Item> Fetch(int id) => new Item(id);
            }
            """).AddReferences(Microsoft.CodeAnalysis.MetadataReference.CreateFromImage(image.ToArray()));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error));

        Assert.Equal("200:Item 404:ProblemDetails", Arms(Run(compilation), "Fetch"));
    }

    // ── Helpers ──

    /// <summary>The arms of the operation, e.g. <c>200:Item 404:ProblemDetails</c>; of the controller's only operation by default.</summary>
    private static string Arms(ExtractionResult result, string? operation = null)
        => string.Join(" ", result.Model.Rest.Single(r => r.Name == "Items").Operations.Single(o => operation is null || o.Name == operation).Responses
            .OrderBy(r => r.StatusCode)
            .Select(r => $"{(r.TakesAnySuccessStatus ? "2xx" : r.StatusCode)}:{string.Join("|", r.BodyTypes.Select(Name))}{(r.IsBodyOptional && r.BodyTypes.Count > 0 && r.StatusCode < 300 ? "?" : "")}"));

    private static string Name(TypeRef type) => type switch
    {
        NamedTypeRef named => named.Target.Value.Split('.')[^1],
        ArrayTypeRef array => Name(array.Element) + "[]",
        ListTypeRef list => Name(list.Element) + "[]",
        PrimitiveRef { Kind: PrimitiveKind.Object } => "unknown",
        _ => type.GetType().Name,
    };

    /// <param name="action">The members of the controller.</param>
    /// <param name="controllerAttributes">More attributes of the controller, after its route.</param>
    /// <param name="baseAttributes">Attributes of the controller's base class.</param>
    /// <param name="assemblyAttributes">Attributes of the assembly.</param>
    /// <param name="types">More types of the backend, e.g. a convention.</param>
    /// <param name="baseMembers">Members of the controller's base class.</param>
    /// <param name="program">Statements that register the services, with <c>services</c> in scope.</param>
    /// <param name="apiController">Whether the controller has <c>[ApiController]</c>.</param>
    /// <param name="config">The backend's <c>signweave.yaml</c>.</param>
    /// <param name="validationArm">Whether the operations get the 400 arm of the automatic model validation (ADR 0035).</param>
    internal static ExtractionResult Extract(
        string action, string controllerAttributes = "", string baseAttributes = "", string assemblyAttributes = "", string types = "",
        string baseMembers = "", string program = "", bool apiController = true, SignWeave.Config.SignWeaveConfig? config = null, bool validationArm = false)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Authorization;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ApiExplorer;
            using Microsoft.Extensions.DependencyInjection;

            {{assemblyAttributes}}

            namespace Test;

            public sealed record Item(int Id);
            public sealed record Receipt(string Number);
            public sealed record ErrorInfo(string Code);

            public sealed class JsonOnlyAttribute : ProducesAttribute
            {
                public JsonOnlyAttribute() : base("application/json") { }
            }

            {{types}}

            public static class Startup
            {
                public static void Configure(IServiceCollection services)
                {
                    {{program}}
                }
            }

            {{baseAttributes}}
            public abstract class BaseController : ControllerBase
            {
                {{baseMembers}}
            }

            [{{(apiController ? "ApiController, " : "")}}Route("items"){{controllerAttributes}}]
            public sealed class ItemsController : BaseController
            {
                {{action}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
        return Run(compilation, config, validationArm);
    }

    private static ExtractionResult Run(Microsoft.CodeAnalysis.Compilation compilation, SignWeave.Config.SignWeaveConfig? config = null, bool validationArm = false)
        => SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
            // The 400 of model validation (ADR 0035) is no part of what a convention declares.
            Config = validationArm ? config : global::SignWeave.Tests.Shared.TestConfig.WithoutValidationArm(config),
        });
}
