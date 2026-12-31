namespace SignWeave.Tests.Backends;

/// <summary>
/// #404: the problem and the validation errors of any error, by one rule in both client families.
/// The backend answers with the problems ASP.NET Core writes itself, and with any content type and
/// text a test asks for, in the arms a client reads in a way of its own. Both languages are held to
/// the same <see cref="Answers"/>, so the rule cannot drift apart.
/// </summary>
internal static class ApiProblemBackends
{
    public const string Source = """
        using System.Text;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.Mvc.Filters;

        namespace Harbor;

        // Its title makes a success look like a problem, and it is none.
        public sealed record Berth(int id, string title);

        public sealed record Refusal(string code);
        public sealed record Notice(string? title, string? remark);

        public static class Startup
        {
            public static void Configure(Microsoft.Extensions.DependencyInjection.IServiceCollection services)
                => Microsoft.Extensions.DependencyInjection.MvcServiceCollectionExtensions.AddControllers(services);
        }

        // What the framework writes.
        [ApiController, Route("berths")]
        public sealed class BerthsController : ControllerBase
        {
            // Several messages per field, application/problem+json.
            [HttpGet("refused"), ProducesResponseType<Berth>(200), ProducesResponseType<ValidationProblemDetails>(400)]
            public IActionResult Refused()
            {
                ModelState.AddModelError("Name", "too short");
                ModelState.AddModelError("Name", "no digits");
                ModelState.AddModelError("Berth.Length", "too long");
                return ValidationProblem(detail: "Two fields are wrong.", instance: "/berths/1", title: "Refused", type: "https://harbor.test/refused");
            }

            // application/problem+json, an extension member included.
            [HttpGet("taken"), ProducesResponseType<Berth>(200), ProducesResponseType<ProblemDetails>(409)]
            public IActionResult Taken()
                => Conflict(new ProblemDetails { Type = "https://harbor.test/taken", Title = "Taken", Detail = "The berth is taken.", Status = 409, Extensions = { ["code"] = "berth-taken" } });

            // The same as a typed result: application/json (ADR 0038).
            [HttpGet("taken-typed")]
            public Results<Ok<Berth>, Conflict<ProblemDetails>> TakenTyped()
                => TypedResults.Conflict(new ProblemDetails { Type = "https://harbor.test/taken", Title = "Taken", Detail = "The berth is taken.", Status = 409 });

            // A status nobody declares.
            [HttpGet("closed"), ProducesResponseType<Berth>(200)]
            public IActionResult Closed() => Problem(statusCode: 503, title: "Closed", detail: "The harbor is closed.");
        }

        // What a test asks for: any content type (none for null) and any text, per kind of arm.
        [ApiController, Route("answers")]
        public sealed class AnswersController : ControllerBase
        {
            [HttpGet("declared"), ProducesResponseType<Berth>(200), ProducesResponseType<ProblemDetails>(400)]
            public Task<IActionResult> Declared(string? media, string? text) => Write(400, media, text);

            [HttpGet("undeclared"), ProducesResponseType<Berth>(200)]
            public Task<IActionResult> Undeclared(string? media, string? text) => Write(418, media, text);

            [HttpGet("untyped"), ProducesResponseType<Berth>(200), ProducesResponseType(typeof(object), 400)]
            public Task<IActionResult> Untyped(string? media, string? text) => Write(400, media, text);

            [HttpGet("bodiless"), ProducesResponseType<Berth>(200), ProducesResponseType(typeof(void), 400)]
            public Task<IActionResult> Bodiless(string? media, string? text) => Write(400, media, text);

            // Without a body whatever happens: a 204, and a HEAD request.
            [HttpDelete("bodiless"), ProducesResponseType(204), ProducesResponseType(typeof(void), 400)]
            public Task<IActionResult> Remove(string? media, string? text) => Write(400, media, text);

            [HttpHead("bodiless"), ProducesResponseType(200), ProducesResponseType(typeof(void), 400)]
            public Task<IActionResult> Look(string? media, string? text) => Write(400, media, null);

            [HttpGet("words"), ProducesResponseType<Berth>(200), ProducesResponseType<string>(400)]
            public Task<IActionResult> Words(string? media, string? text) => Write(400, media, text);

            // Two bodies the client tells apart: a refusal always has a code (ADR 0038).
            [HttpGet("forms"), Answers(400)]
            public Results<Ok<Berth>, BadRequest<Notice>, BadRequest<Refusal>> Forms(string? media, string? text) => throw new NotSupportedException();

            [HttpGet("success"), ProducesResponseType<Berth>(200)]
            public Task<IActionResult> Success(string? media, string? text) => Write(200, media, text);

            [HttpGet("accepted"), ProducesResponseType<Berth>(200)]
            public Task<IActionResult> Accepted(string? media, string? text) => Write(202, media, text);

            private Task<IActionResult> Write(int status, string? media, string? text) => AnswersAttribute.WriteAsync(Response, status, media, text);
        }

        // Answers in place of an action whose return type says what it answers.
        public sealed class AnswersAttribute(int status) : ActionFilterAttribute
        {
            public override async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
            {
                context.ActionArguments.TryGetValue("media", out var media);
                context.ActionArguments.TryGetValue("text", out var text);
                context.Result = await WriteAsync(context.HttpContext.Response, status, (string?)media, (string?)text);
            }

            public static async Task<IActionResult> WriteAsync(HttpResponse response, int status, string? media, string? text)
            {
                response.StatusCode = status;
                if (media is not null) response.ContentType = media;
                if (text is not null) await response.Body.WriteAsync(Encoding.UTF8.GetBytes(text));
                return new EmptyResult();
            }
        }
        """;

    /// <summary>
    /// The arms of an error that show the JSON they were read from, each in its own way: as the
    /// declared body, as the JSON of the catch-all arm, as a body nobody declares, and as one of
    /// several forms.
    /// </summary>
    public static readonly string[] ShowingArms = ["declared", "undeclared", "untyped", "forms"];

    /// <summary>The arms of an error that show no JSON object: one declared without a body, and one declared as a string.</summary>
    public static readonly string[] SilentArms = ["bodiless", "words"];

    /// <summary>
    /// What a client says of an answer: the members of the problem, then its validation errors.
    /// <c>none</c> stands for no problem, or for no validation errors.
    /// </summary>
    public static readonly (string? Media, string? Text, string Said)[] Answers =
    [
        // The media type of a problem, with every member of RFC 9457 and one of the backend's own.
        ("application/problem+json", """{"type":"https://harbor.test/taken","title":"Taken","status":409,"detail":"The berth is taken.","instance":"/berths/1","code":"berth-taken"}""",
            "type=https://harbor.test/taken title=Taken status=409 detail=The berth is taken. instance=/berths/1 +code | none"),
        ("Application/Problem+JSON; charset=utf-8", """{"title":"Taken"}""", "title=Taken | none"),
        // The media type is enough: no member says that it is one.
        ("application/problem+json", """{"code":"berth-taken"}""", "+code | none"),
        // Any other JSON is one by its members: a title, a detail or a type that is a text ...
        ("application/json; charset=utf-8", """{"title":"Taken","status":409}""", "title=Taken status=409 | none"),
        ("application/vnd.harbor+json", """{"detail":"The berth is taken."}""", "detail=The berth is taken. | none"),
        ("application/json", """{"type":"about:blank","title":null,"status":null,"detail":null,"instance":null}""", "type=about:blank | none"),
        // ... and none where there is none of the three, or a standard member has another type.
        ("application/json", """{"code":"berth-taken","message":"The berth is taken."}""", "none"),
        ("application/json", """{"status":409,"instance":"/berths/1"}""", "none"),
        ("application/json", """{"title":"Taken","status":409.5}""", "none"),
        ("application/json", """{"title":"Taken","detail":["a"]}""", "none"),
        // A whole number written as a text is a status, as a backend writes it that writes its numbers as strings (#422) ...
        ("application/problem+json", """{"title":"Taken","status":"409","code":"7"}""", "title=Taken status=409 +code | none"),
        ("application/json", """{"title":"Refused","status":"400","errors":{"Name":["too short"]}}""", "title=Refused status=400 +errors | Name=[too short]"),
        ("application/json", """{"title":"Taken","status":"0"}""", "title=Taken status=0 | none"),
        ("application/json", """{"title":"Taken","status":"-1"}""", "title=Taken status=-1 | none"),
        // ... and no other text, also not one that a program could read as a number, and it makes no problem by itself.
        ("application/json", """{"title":"Taken","status":"open"}""", "none"),
        ("application/json", """{"title":"Taken","status":""}""", "none"),
        ("application/json", """{"title":"Taken","status":"0409"}""", "none"),
        ("application/json", """{"title":"Taken","status":"+409"}""", "none"),
        ("application/json", """{"title":"Taken","status":" 409"}""", "none"),
        ("application/json", """{"title":"Taken","status":"409.0"}""", "none"),
        ("application/json", """{"title":"Taken","status":"4e2"}""", "none"),
        ("application/json", """{"title":"Taken","status":"4294967705"}""", "none"),
        ("application/json", """{"title":"Taken","status":["409"]}""", "none"),
        ("application/json", """{"title":"Taken","status":true}""", "none"),
        ("application/json", """{"title":"Taken","status":{"valueOf":1,"toString":1}}""", "none"),
        ("application/json", """{"status":"409"}""", "none"),
        // Not a JSON object.
        ("application/problem+json", """[{"title":"Taken"}]""", "none"),
        ("application/json", "\"Taken\"", "none"),
        ("application/json", "null", "none"),
        // Empty, malformed, and no JSON by the content type, whatever the text looks like.
        ("application/problem+json", null, "none"),
        (null, null, "none"),
        ("application/problem+json", """{"title":"Tak""", "none"),
        ("text/plain", """{"title":"Taken"}""", "none"),
        ("text/plain", "Taken", "none"),
        ("text/html", "<h1>Taken</h1>", "none"),
        ("application/octet-stream", """{"title":"Taken"}""", "none"),

        // The validation errors: the keys as the server sent them, each with all its messages.
        ("application/problem+json", """{"title":"Refused","status":400,"errors":{"Name":["too short","no digits"],"berth.length":["too long"],"":["The model is wrong."],"constructor":["a"],"__proto__":["b"]}}""",
            "title=Refused status=400 +errors | Name=[too short,no digits] berth.length=[too long] =[The model is wrong.] constructor=[a] __proto__=[b]"),
        ("application/json", """{"title":"Refused","errors":{"Name":["too short"]}}""", "title=Refused +errors | Name=[too short]"),
        // A key whose value is no list of texts is left out; an empty list is one.
        ("application/problem+json", """{"errors":{"Name":["too short"],"Length":"too long","Depth":[1],"Beam":["a",null],"Draft":[]}}""", "+errors | Name=[too short] Draft=[]"),
        // Another shape gives none, and the problem stays; an object without keys has the shape.
        ("application/problem+json", """{"errors":["too short"]}""", "+errors | none"),
        ("application/problem+json", """{"errors":"too short"}""", "+errors | none"),
        ("application/problem+json", """{"errors":null}""", "+errors | none"),
        ("application/problem+json", """{"errors":{"Name":"too short"}}""", "+errors | none"),
        ("application/problem+json", """{"errors":{"Name":{"code":"short"}}}""", "+errors | none"),
        ("application/problem+json", """{"errors":{}}""", "+errors | empty"),
        // Errors that are not a problem's.
        ("application/json", """{"errors":{"Name":["too short"]}}""", "none"),
    ];

    /// <summary>
    /// An answer without a content type, which nothing says is JSON: an arm the operation declares
    /// is tried, as its body is. Not the catch-all arm, whose JSON the client does not read there
    /// either, a body nobody declares, which is a file then, and a string, which is the text.
    /// </summary>
    public static readonly (string Arm, string Said)[] WithoutContentType =
    [
        ("declared", "title=Taken | none"), ("bodiless", "title=Taken | none"), ("forms", "title=Taken | none"),
        ("undeclared", "none"), ("untyped", "none"), ("words", "none"),
    ];

    /// <summary>
    /// A 2xx: a declared one is the success and has no problem, whatever its body looks like. One
    /// nobody declares has a problem only with the media type of one, since a body of the backend's
    /// own may well have a title.
    /// </summary>
    public static readonly (string Arm, string Media, string Said)[] Successes =
    [
        ("success", "application/json", "none"), ("success", "application/problem+json", "none"),
        ("accepted", "application/json", "none"), ("accepted", "application/problem+json", "title=North +id | none"),
    ];

    /// <summary>
    /// #422: a backend that writes every number as a string, with the options of MVC and those of the
    /// typed results. So the status of a problem is a text, whoever writes it.
    /// </summary>
    public const string TextNumbersSource = """
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;

        namespace Harbor;

        public sealed record Berth(int Id);
        public sealed class Draft { [Required] public string? Name { get; set; } }

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString);
                services.ConfigureHttpJsonOptions(o => o.SerializerOptions.NumberHandling = JsonNumberHandling.WriteAsString);
            }
        }

        [ApiController, Route("berths")]
        public sealed class BerthsController : ControllerBase
        {
            [HttpGet("empty"), ProducesResponseType<Berth>(200), ProducesResponseType<ProblemDetails>(404)]
            public IActionResult Empty() => NotFound();

            [HttpGet("own"), ProducesResponseType<Berth>(200), ProducesResponseType<ProblemDetails>(404)]
            public IActionResult Own() => NotFound(new ProblemDetails { Title = "Gone", Status = 404 });

            // A status nobody declares.
            [HttpGet("closed"), ProducesResponseType<Berth>(200)]
            public IActionResult Closed() => Problem(statusCode: 503, title: "Closed");

            [HttpPost("invalid")]
            public ActionResult<Berth> Invalid(Draft draft) => new Berth(1);

            [HttpGet("typed-problem"), ProducesResponseType<Berth>(200), ProducesResponseType<ProblemDetails>(409)]
            public Results<Ok<Berth>, ProblemHttpResult> TypedProblem() => TypedResults.Problem(statusCode: 409, title: "Taken");

            // application/json: only the members say that it is a problem.
            [HttpGet("typed-own")]
            public Results<Ok<Berth>, NotFound<ProblemDetails>> TypedOwn() => TypedResults.NotFound(new ProblemDetails { Title = "Gone", Status = 404 });
        }
        """;

    /// <summary>What <see cref="TextNumbersSource"/> answers: the status and the media type, and what a client says of it.</summary>
    public static readonly (string Action, int Status, string Media, string Said)[] TextNumbers =
    [
        ("empty", 404, "application/problem+json", "type=https://tools.ietf.org/html/rfc9110#section-15.5.5 title=Not Found status=404 +traceId | none"),
        ("own", 404, "application/problem+json", "title=Gone status=404 | none"),
        ("closed", 503, "application/problem+json", "type=https://tools.ietf.org/html/rfc9110#section-15.6.4 title=Closed status=503 +traceId | none"),
        ("invalid", 400, "application/problem+json", "type=https://tools.ietf.org/html/rfc9110#section-15.5.1 title=One or more validation errors occurred. status=400 +errors +traceId | Name=[The Name field is required.]"),
        ("typedProblem", 409, "application/problem+json", "type=https://tools.ietf.org/html/rfc9110#section-15.5.10 title=Taken status=409 | none"),
        ("typedOwn", 404, "application/json", "type=https://tools.ietf.org/html/rfc9110#section-15.5.5 title=Gone status=404 | none"),
    ];

    /// <summary>The problems the framework writes: the action, and what a client says of its answer.</summary>
    public static readonly (string Action, int Status, string Said)[] Framework =
    [
        ("refused", 400, "type=https://harbor.test/refused title=Refused status=400 detail=Two fields are wrong. instance=/berths/1 +errors +traceId | Name=[too short,no digits] Berth.Length=[too long]"),
        ("taken", 409, "type=https://harbor.test/taken title=Taken status=409 detail=The berth is taken. +code | none"),
        ("takenTyped", 409, "type=https://harbor.test/taken title=Taken status=409 detail=The berth is taken. | none"),
        ("closed", 503, "type=https://tools.ietf.org/html/rfc9110#section-15.6.4 title=Closed status=503 detail=The harbor is closed. +traceId | none"),
    ];
}
