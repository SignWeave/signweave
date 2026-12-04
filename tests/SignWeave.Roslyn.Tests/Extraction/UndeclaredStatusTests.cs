using SignWeave.Core.Diagnostics;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #298: SW2024 names a success status that a return statement of a typed action answers for
/// certain and the operation does not declare. Only framework calls and framework results written
/// in the action's own return statements count. The model gains no arm from them.
/// </summary>
public sealed class UndeclaredStatusTests
{
    [Theory]
    // ControllerBase, with the value's type where an annotation can name it.
    [InlineData("return Created(\"/items/1\", new Item(1));", 201, "Created(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("return CreatedAtAction(nameof(Get), new { id = 1 }, new Item(1));", 201, "CreatedAtAction(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("return CreatedAtRoute(\"item\", new Item(1));", 201, "CreatedAtRoute(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("return Accepted(new Item(1));", 202, "Accepted(…)", "[ProducesResponseType(typeof(Item), 202)]")]
    [InlineData("return Accepted();", 202, "Accepted(…)", "[ProducesResponseType(202)]")]
    [InlineData("return AcceptedAtAction(nameof(Get));", 202, "AcceptedAtAction(…)", "[ProducesResponseType(202)]")]
    [InlineData("return AcceptedAtRoute(\"item\", null, new Item(1));", 202, "AcceptedAtRoute(…)", "[ProducesResponseType(typeof(Item), 202)]")]
    [InlineData("return NoContent();", 204, "NoContent(…)", "[ProducesResponseType(204)]")]
    [InlineData("return StatusCode(202);", 202, "StatusCode(…)", "[ProducesResponseType(202)]")]
    [InlineData("return StatusCode(201, new Item(1));", 201, "StatusCode(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    // An anonymous value has no type an annotation can name.
    [InlineData("return Created(\"/items/1\", new { id = 1 });", 201, "Created(…)", "[ProducesResponseType(201)]")]
    // The framework's result classes.
    [InlineData("return new CreatedResult(\"/items/1\", new Item(1));", 201, "new CreatedResult(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("return new AcceptedResult();", 202, "new AcceptedResult(…)", "[ProducesResponseType(202)]")]
    [InlineData("return new NoContentResult();", 204, "new NoContentResult(…)", "[ProducesResponseType(204)]")]
    [InlineData("return new StatusCodeResult(204);", 204, "new StatusCodeResult(…)", "[ProducesResponseType(204)]")]
    // Inside the action's own control flow, behind a conditional, a switch expression, a cast and an await.
    [InlineData("if (DateTime.Now.Year > 2000) { try { return NoContent(); } finally { } } return Ok(new Item(1));", 204, "NoContent(…)", "[ProducesResponseType(204)]")]
    [InlineData("return DateTime.Now.Year > 2000 ? Ok(new Item(1)) : Accepted();", 202, "Accepted(…)", "[ProducesResponseType(202)]")]
    [InlineData("return DateTime.Now.Year switch { 1 => NoContent(), _ => Ok(new Item(1)) };", 204, "NoContent(…)", "[ProducesResponseType(204)]")]
    [InlineData("return (IActionResult)NoContent();", 204, "NoContent(…)", "[ProducesResponseType(204)]")]
    [InlineData("return await Task.FromResult<IActionResult>(NoContent());", -1, "", "")]
    public void A_Call_Of_An_Undeclared_Success_Status_Warns(string body, int status, string call, string annotation)
    {
        // The action declares its 200 by an annotation, so it is typed.
        var warnings = Warnings($"[HttpGet(\"{{id}}\", Name = \"item\"), ProducesResponseType<Item>(200)] public async Task<IActionResult> Get(int id) {{ await Task.Yield(); {body} }}");

        if (status < 0)
        {
            // An await of something other than a framework call says nothing for certain.
            Assert.Empty(warnings);
            return;
        }
        var warning = Assert.Single(warnings);
        Assert.Equal("Items.Get", warning.Subject);
        Assert.Contains($"returns {call}, which answers status {status}, but the operation declares no {status}", warning.Message, StringComparison.Ordinal);
        Assert.Contains(annotation, warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("TypedResults.Created(\"/items/1\", new Item(1))", 201, "TypedResults.Created(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("TypedResults.Accepted(\"/items/1\")", 202, "TypedResults.Accepted(…)", "[ProducesResponseType(202)]")]
    [InlineData("TypedResults.NoContent()", 204, "TypedResults.NoContent(…)", "[ProducesResponseType(204)]")]
    [InlineData("TypedResults.StatusCode(202)", 202, "TypedResults.StatusCode(…)", "[ProducesResponseType(202)]")]
    [InlineData("Results.Created(\"/items/1\", new Item(1))", 201, "Results.Created(…)", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("Results.NoContent()", 204, "Results.NoContent(…)", "[ProducesResponseType(204)]")]
    public void TypedResults_And_Results_Warn_Alike(string expression, int status, string call, string annotation)
    {
        var warning = Assert.Single(Warnings($"[HttpGet, ProducesResponseType<Item>(200)] public IResult Get() => {expression};"));

        Assert.Contains($"returns {call}, which answers status {status}", warning.Message, StringComparison.Ordinal);
        Assert.Contains(annotation, warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    // The status is declared: by an annotation, by the return type, by a result class.
    [InlineData("[HttpPost, ProducesResponseType<Item>(201)] public ActionResult<Item> Get() => Created(\"/items/1\", new Item(1));")]
    [InlineData("[HttpPost] public Results<Ok<Item>, Created<Item>> Get() => TypedResults.Created(\"/items/1\", new Item(1));")]
    [InlineData("[HttpPost] public CreatedResult Get() => Created(\"/items/1\", new Item(1));")]
    [InlineData("[HttpDelete] public NoContentResult Get() => NoContent();")]
    // A 204 is the null of a 200 whose body may be null (#246).
    [InlineData("[HttpGet] public ActionResult<Item?> Get() => DateTime.Now.Year > 2000 ? NoContent() : new Item(1);")]
    // An action that says nothing about its success takes every 2xx (ADR 0040).
    [InlineData("[HttpPost] public IActionResult Get() => Created(\"/items/1\", new Item(1));")]
    [InlineData("[HttpPost, ProducesResponseType(404)] public IActionResult Get() => NoContent();")]
    [InlineData("[HttpPost] public IResult Get() => TypedResults.Accepted(\"/items/1\");")]
    public void A_Declared_Status_Does_Not_Warn(string action)
        => Assert.Empty(Warnings(action));

    [Theory]
    // A helper method and a method of a base class that the action calls are not read.
    [InlineData("public IActionResult Get() => Make();")]
    [InlineData("public IActionResult Get() => Gone();")]
    // Nor are local functions and lambdas, with an expression body or a block.
    [InlineData("public IActionResult Get() { IActionResult Local() => NoContent(); return Local(); }")]
    [InlineData("public IActionResult Get() { IActionResult Local() { return Created(\"/items/1\", new Item(1)); } return Local(); }")]
    [InlineData("public IActionResult Get() { Func<IActionResult> make = () => NoContent(); return make(); }")]
    [InlineData("public IActionResult Get() { Func<IActionResult> make = () => { return Created(\"/items/1\", new Item(1)); }; return make(); }")]
    // A status that is no constant.
    [InlineData("public IActionResult Get(int code) => StatusCode(code);")]
    [InlineData("public IActionResult Get(int code) => new StatusCodeResult(code);")]
    // A constant that is no 2xx is out of scope.
    [InlineData("public IActionResult Get() => StatusCode(404);")]
    // A call of the same name that is not the framework's.
    [InlineData("public IActionResult Get() => Accepted(1, 2);")]
    public void What_Is_Not_Read_For_Certain_Does_Not_Warn(string action)
        => Assert.Empty(Warnings("[HttpGet, ProducesResponseType<Item>(200)] " + action));

    private const string AnswersCreated = "[HttpPost, ProducesResponseType<Item>(200)] public IActionResult Get() => Created(\"/items/1\", new Item(1));";

    [Fact]
    public void A_Status_Declared_On_The_Controller_Or_Its_Base_Class_Does_Not_Warn()
    {
        Assert.Single(Warnings(AnswersCreated));
        Assert.Empty(Warnings(AnswersCreated, controllerAttributes: ", ProducesResponseType(201)"));
        Assert.Empty(Warnings(AnswersCreated, baseAttributes: "[ProducesResponseType(201)]"));
    }

    // Typed by its return type, with no response metadata of its own, so a convention may apply to it.
    private const string ConventionalCreate = "[HttpPost] public ActionResult<Item> Create(Item item) => CreatedAtAction(nameof(Create), item);";

    [Theory]
    // The convention declares the status (#307): DefaultApiConventions.Create declares 201.
    [InlineData("[ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))] ", "", "", "")]
    [InlineData("", ", ApiConventionType(typeof(DefaultApiConventions))", "", "")]
    [InlineData("", "", "[ApiConventionType(typeof(DefaultApiConventions))]", "")]
    [InlineData("", "", "", "[assembly: ApiConventionType(typeof(DefaultApiConventions))]")]
    public void A_Status_An_Api_Convention_Declares_Does_Not_Warn(string actionAttributes, string controllerAttributes, string baseAttributes, string assemblyAttributes)
        => Assert.Empty(Warnings(actionAttributes + ConventionalCreate, controllerAttributes, baseAttributes, assemblyAttributes: assemblyAttributes));

    [Fact]
    public void A_Status_The_Convention_Does_Not_Declare_Warns_And_Names_The_Convention()
    {
        var warning = Assert.Single(Warnings("[HttpPost] public ActionResult<Item> Create(Item item) => Accepted(item);", ConventionOnController));

        Assert.Equal(
            "The action returns Accepted(…), which answers status 202, but the operation declares no 202: "
            + "the API convention DefaultApiConventions.Create that applies to the action declares 201, 400. "
            + "The generated clients take it as a response they do not expect: TypeScript as the catch-all arm, for which ok() throws; "
            + ".NET as Unexpected, or as the declared success where the method returns the body itself. "
            + "Declare the status with a return type that has it (Results<…> with TypedResults), "
            + "or on the action with [ProducesResponseType(typeof(Item), 202)] together with the convention's statuses, since an annotation there replaces the convention.",
            warning.Message);
    }

    [Theory]
    // An untyped result keeps taking every 2xx under a convention, so nothing it answers is undeclared.
    [InlineData("[HttpPost] public IActionResult Create(Item item) => Ok(item);")]
    [InlineData("[HttpPost] public IActionResult Create(Item item) => NoContent();")]
    [InlineData("[HttpPost] public IActionResult Create(Item item) => Accepted(item);")]
    public void An_Untyped_Result_Under_A_Convention_Gets_No_Warning(string action)
        => Assert.Empty(Warnings(action, ConventionOnController));

    [Fact]
    public void An_Action_No_Convention_Method_Matches_Gets_The_Normal_Text()
    {
        var warning = Assert.Single(Warnings("[HttpPost] public ActionResult<Item> Store(Item item) => CreatedAtAction(nameof(Store), item);", ConventionOnController));

        Assert.Contains("but the operation declares no 201. The generated clients", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Convention_SignWeave_Cannot_Read_In_Full_Warns_With_The_Convention_Text()
    {
        const string types = """
            public sealed class CreatedResponseAttribute : ProducesResponseTypeAttribute
            {
                public CreatedResponseAttribute() : base(201) { }
            }

            public static class Custom
            {
                [CreatedResponse, ProducesResponseType(400)]
                public static void Create(object item) { }
            }
            """;
        var warning = Assert.Single(Warnings("[HttpPost] public ActionResult<Item> Create(Item item) => CreatedAtAction(nameof(Create), item);", ", ApiConventionType(typeof(Custom))", types: types));

        Assert.Equal(
            "The action returns CreatedAtAction(…), which answers status 201, but the generated client has no 201 for it. "
            + "An API convention applies to the action and may declare the status, but SignWeave cannot read all of it: "
            + "Custom.Create has [CreatedResponseAttribute], a class derived from ProducesResponseTypeAttribute, whose status SignWeave cannot read. "
            + "The generated clients take it as a response they do not expect: TypeScript as the catch-all arm, for which ok() throws; "
            + ".NET as Unexpected, or as the declared success where the method returns the body itself. "
            + "Declare the status on the action, together with its other statuses, since an annotation there replaces the convention: "
            + "[ProducesResponseType(typeof(Item), 201)].",
            warning.Message);
    }

    [Fact]
    public void Without_Conventions_The_Text_Is_Unchanged()
    {
        var warning = Assert.Single(Warnings(ConventionalCreate));

        Assert.Equal(
            "The action returns CreatedAtAction(…), which answers status 201, but the operation declares no 201. "
            + "The generated clients take it as a response they do not expect: TypeScript as the catch-all arm, for which ok() throws; "
            + ".NET as Unexpected, or as the declared success where the method returns the body itself. "
            + "Declare the status with a return type that has it (Results<…> with TypedResults), or with [ProducesResponseType(typeof(Item), 201)].",
            warning.Message);
    }

    private const string ConventionOnController = ", ApiConventionType(typeof(DefaultApiConventions))";

    [Fact]
    public void A_Convention_Controller_Whose_Action_Declares_The_Status_Does_Not_Warn()
    {
        Assert.Empty(Warnings("[ProducesResponseType<Item>(201)] " + ConventionalCreate, ConventionOnController));
        Assert.Empty(Warnings("[ProducesResponseType<Item>(201), ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))] " + ConventionalCreate));
    }

    [Theory]
    // ApiExplorer applies no convention to an action with response metadata of its own, on the
    // action, the controller or a base class: then the operation's arms are all there is.
    [InlineData("[ProducesResponseType(404)] ", "", "")]
    [InlineData("[Produces(typeof(Item))] ", "", "")]
    [InlineData("", ", ProducesResponseType(404)", "")]
    [InlineData("", "", "[ProducesResponseType(404)]")]
    public void Own_Response_Metadata_Replaces_The_Convention_And_Keeps_The_Normal_Text(string actionAttributes, string controllerAttributes, string baseAttributes)
    {
        var warning = Assert.Single(Warnings(actionAttributes + ConventionalCreate, ConventionOnController + controllerAttributes, baseAttributes));

        Assert.Contains("but the operation declares no 201", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    // A [Produces] without a type, also of a class derived from it, is no response metadata that
    // replaces the convention, which declares the 201.
    [InlineData("[Produces(\"application/json\")] ")]
    [InlineData("[JsonOnly] ")]
    public void A_Produces_Without_A_Type_Leaves_The_Convention_In_Force(string actionAttributes)
        => Assert.Empty(Warnings(actionAttributes + ConventionalCreate, ConventionOnController));

    [Fact]
    public void A_Produces_With_A_Type_As_A_Named_Argument_Replaces_The_Convention()
    {
        var warning = Assert.Single(Warnings("[Produces(\"application/json\", Type = typeof(Item))] " + ConventionalCreate, ConventionOnController));

        Assert.Contains("but the operation declares no 201", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    // The framework applies conventions only to an [ApiController].
    [InlineData(", ApiConventionType(typeof(DefaultApiConventions))", "")]
    [InlineData("", "[assembly: ApiConventionType(typeof(DefaultApiConventions))]")]
    public void A_Controller_Without_ApiController_Gets_The_Normal_Text(string controllerAttributes, string assemblyAttributes)
    {
        var warning = Assert.Single(Warnings(ConventionalCreate, controllerAttributes, assemblyAttributes: assemblyAttributes, apiController: false));

        Assert.Contains("but the operation declares no 201", warning.Message, StringComparison.Ordinal);
    }

    private const string OverridingCreate = "[HttpPost] public override ActionResult<Item> Create(Item item) => CreatedAtAction(nameof(Create), item);";

    [Fact]
    public void A_Convention_On_An_Overridden_Method_Is_Inherited()
        => Assert.Empty(Warnings(
            OverridingCreate,
            baseMembers: "[ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Post))] public virtual ActionResult<Item> Create(Item item) => Ok(item);"));

    [Fact]
    public void Response_Metadata_On_An_Overridden_Method_Replaces_The_Convention()
    {
        var warning = Assert.Single(Warnings(
            OverridingCreate,
            ConventionOnController,
            baseMembers: "[ProducesResponseType(404)] public virtual ActionResult<Item> Create(Item item) => Ok(item);"));

        Assert.Contains("but the operation declares no 201", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Suggested_Annotation_Under_A_Convention_Compiles_And_Ends_The_Warning()
    {
        const string accepting = "[HttpPost] public ActionResult<Item> Create(Item item) => Accepted(item);";
        var warning = Assert.Single(Warnings(accepting, ConventionOnController));
        Assert.Contains("on the action with [ProducesResponseType(typeof(Item), 202)] together with", warning.Message, StringComparison.Ordinal);

        // Extract fails on a compiler error, so this compiles the suggestion as well.
        Assert.Empty(Warnings("[ProducesResponseType(typeof(Item), 202)] " + accepting, ConventionOnController));
    }

    [Fact]
    public void A_Partial_Action_Is_Read_In_The_Part_That_Has_Its_Body()
    {
        var warning = Assert.Single(Warnings("""
            [HttpPost, ProducesResponseType<Item>(200)] public partial IActionResult Get();
            public partial IActionResult Get() => Accepted();
            """));

        Assert.Contains("returns Accepted(…), which answers status 202", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Action_The_Controller_Inherits_Is_Read()
    {
        var warning = Assert.Single(Warnings("", baseMembers: "[HttpPost, ProducesResponseType<Item>(200)] public IActionResult Get() => NoContent();"));

        Assert.Equal("Items.Get", warning.Subject);
    }

    [Theory]
    // A reference type without its ?, which typeof refuses; a nullable value type with it.
    [InlineData("public ActionResult<Item> Get(Item? item) => Created(\"/items/1\", item);", "[ProducesResponseType(typeof(Item), 201)]")]
    [InlineData("public ActionResult<Item> Get(int? count) => Created(\"/items/1\", count);", "[ProducesResponseType(typeof(int?), 201)]")]
    // A nested type with the type it is nested in.
    [InlineData("public ActionResult<Item> Get() => Created(\"/items/1\", new Outer.Inner(1));", "[ProducesResponseType(typeof(Outer.Inner), 201)]")]
    // Tuples, a closed generic type and an array.
    [InlineData("public ActionResult<Item> Get() => Accepted((1, \"a\"));", "[ProducesResponseType(typeof((int, string)), 202)]")]
    [InlineData("public ActionResult<Item> Get() => Accepted((Id: 1, Name: \"a\"));", "[ProducesResponseType(typeof((int Id, string Name)), 202)]")]
    [InlineData("public ActionResult<Item> Get() => Created(\"/items/1\", new List<Item?>());", "[ProducesResponseType(typeof(List<Item>), 201)]")]
    [InlineData("public ActionResult<Item> Get() => Created(\"/items/1\", new Item[0]);", "[ProducesResponseType(typeof(Item[]), 201)]")]
    // A type an annotation cannot name.
    [InlineData("public ActionResult<Item> Get() => Created(\"/items/1\", new[] { new { Id = 1 } });", "[ProducesResponseType(201)]")]
    public void The_Suggested_Annotation_Compiles_And_Ends_The_Warning(string action, string annotation)
    {
        var warning = Assert.Single(Warnings("[HttpPost] " + action));
        Assert.EndsWith($"or with {annotation}.", warning.Message, StringComparison.Ordinal);

        // Extract fails on a compiler error, so this compiles the suggestion as well.
        Assert.Empty(Warnings($"[HttpPost] {annotation} {action}"));
    }

    [Fact]
    public void A_Value_Of_A_Type_Parameter_Gets_The_Annotation_Without_A_Type()
    {
        const string action = "public ActionResult<T> Get() => Created(\"/items/1\", new T());";
        var warning = Assert.Single(Warnings("", genericMembers: "[HttpPost] " + action));
        Assert.EndsWith("or with [ProducesResponseType(201)].", warning.Message, StringComparison.Ordinal);

        Assert.Empty(Warnings("", genericMembers: "[HttpPost, ProducesResponseType(201)] " + action));
    }

    [Fact]
    public void Several_Returns_Warn_Once_Per_Status()
    {
        var warnings = Warnings("""
            [HttpGet("{id}"), ProducesResponseType<Item>(200)]
            public IActionResult Get(int id)
            {
                if (id == 1) return NoContent();
                if (id == 2) return NoContent();
                if (id == 3) return Accepted();
                if (id == 4) return StatusCode(202);
                return Ok(new Item(id));
            }
            """);

        Assert.Equal(2, warnings.Count);
        Assert.Contains("NoContent(…), which answers status 204", warnings[0].Message, StringComparison.Ordinal);
        Assert.Contains("Accepted(…), which answers status 202", warnings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Excluded_Action_Or_Controller_Does_Not_Warn()
    {
        Assert.Empty(Warnings("[HttpGet, ClientExclude, ProducesResponseType<Item>(200)] public IActionResult Get() => NoContent();"));
        Assert.Empty(Warnings("[HttpGet, ProducesResponseType<Item>(200)] public IActionResult Get() => NoContent();", controllerAttributes: ", ClientExclude"));
    }

    [Fact]
    public void The_Warning_Adds_No_Arm()
    {
        var result = Extract("[HttpGet, ProducesResponseType<Item>(200)] public IActionResult Get() => NoContent();");

        var arm = Assert.Single(Assert.Single(Assert.Single(result.Model.Rest).Operations).Responses);
        Assert.Equal(200, arm.StatusCode);
        Assert.False(arm.TakesAnySuccessStatus);
    }

    private static List<SignWeaveDiagnostic> Warnings(
        string action, string controllerAttributes = "", string baseAttributes = "", string baseMembers = "", string assemblyAttributes = "", string genericMembers = "", bool apiController = true, string types = "")
        => Extract(action, controllerAttributes, baseAttributes, baseMembers, assemblyAttributes, genericMembers, apiController, types)
            .Diagnostics.Where(d => d.Code == "SW2024").ToList();

    /// <param name="action">The members of the controller: the action.</param>
    /// <param name="controllerAttributes">More attributes of the controller, after its route.</param>
    /// <param name="baseAttributes">Attributes of the controller's base class.</param>
    /// <param name="baseMembers">More members of the controller's base class.</param>
    /// <param name="assemblyAttributes">Attributes of the assembly.</param>
    /// <param name="genericMembers">The members of a generic base class, of a second controller that closes it with <c>Outer</c>; no such controller where empty.</param>
    /// <param name="types">More types of the backend, e.g. a convention.</param>
    /// <param name="apiController">Whether the controller has <c>[ApiController]</c>.</param>
    private static ExtractionResult Extract(
        string action, string controllerAttributes = "", string baseAttributes = "", string baseMembers = "", string assemblyAttributes = "", string genericMembers = "", bool apiController = true, string types = "")
    {
        var generic = genericMembers.Length == 0 ? "" : $$"""
            public abstract class GenericBase<T> : ControllerBase where T : new()
            {
                {{genericMembers}}
            }

            [ApiController, Route("generic")]
            public sealed class GenericController : GenericBase<Outer>
            {
            }
            """;
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            using SignWeave;

            {{assemblyAttributes}}

            namespace Test;

            public sealed record Item(int Id);

            public sealed class JsonOnlyAttribute : ProducesAttribute
            {
                public JsonOnlyAttribute() : base("application/json") { }
            }

            public sealed class Outer
            {
                public sealed record Inner(int X);
            }

            {{types}}

            {{baseAttributes}}
            public abstract class BaseController : ControllerBase
            {
                protected IActionResult Gone() => NoContent();

                {{baseMembers}}
            }

            [{{(apiController ? "ApiController, " : "")}}Route("items"){{controllerAttributes}}]
            public sealed partial class ItemsController : BaseController
            {
                {{action}}

                private IActionResult Make() => NoContent();

                private IActionResult Accepted(int a, int b) => Ok(a + b);
            }

            {{generic}}
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }
}
