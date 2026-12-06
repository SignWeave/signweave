namespace SignWeave.Tests.Backends;

/// <summary>
/// #333: result types of the backend's own that say their response through
/// <c>IEndpointMetadataProvider.PopulateMetadata</c>, in every position of a return type, and
/// the same types without it. The names are those of the issue's example.
/// </summary>
internal static class OwnResultMetadataBackends
{
    /// <summary>The result types, for a backend and for an extractor test.</summary>
    public const string Types = """
        public interface ICode { static abstract int Value { get; } }
        public sealed class Code400 : ICode { public static int Value => 400; }
        public sealed class Code422 : ICode { public static int Value => 422; }

        public sealed class TypedProblem<TCode, TBody>(TBody body) : IResult, IEndpointMetadataProvider,
            IStatusCodeHttpResult, IValueHttpResult, IValueHttpResult<TBody>, IContentTypeHttpResult
            where TCode : ICode
            where TBody : ProblemDetails
        {
            public TBody Value { get; } = body;
            object? IValueHttpResult.Value => Value;
            public int StatusCode => TCode.Value;
            int? IStatusCodeHttpResult.StatusCode => TCode.Value;
            public string ContentType => "application/problem+json";

            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = TCode.Value;
                return httpContext.Response.WriteAsJsonAsync<object>(Value, options: null, contentType: ContentType);
            }

            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
        }

        // The same without IEndpointMetadataProvider.
        public sealed class BareTypedProblem<TCode, TBody>(TBody body) : IResult
            where TCode : ICode
            where TBody : ProblemDetails
        {
            public TBody Value { get; } = body;
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = TCode.Value;
                return httpContext.Response.WriteAsJsonAsync<object>(Value, options: null, contentType: "application/problem+json");
            }
        }

        // An MVC result class of the backend's own that says its response in the same way.
        public sealed class TypedProblemResult<TCode, TBody>(TBody body) : ActionResult, IEndpointMetadataProvider
            where TCode : ICode
            where TBody : ProblemDetails
        {
            public TBody Value { get; } = body;
            public override Task ExecuteResultAsync(ActionContext context)
            {
                context.HttpContext.Response.StatusCode = TCode.Value;
                return context.HttpContext.Response.WriteAsJsonAsync<object>(Value, options: null, contentType: "application/problem+json");
            }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
        }

        // A success of the backend's own.
        public sealed class TypedOk<TBody>(TBody body) : IResult, IEndpointMetadataProvider
        {
            public TBody Value { get; } = body;
            public Task ExecuteAsync(HttpContext httpContext) => httpContext.Response.WriteAsJsonAsync<object?>(Value);
            static void IEndpointMetadataProvider.PopulateMetadata(MethodInfo method, EndpointBuilder builder)
            {
                ArgumentNullException.ThrowIfNull(method);
                ArgumentNullException.ThrowIfNull(builder);
                builder.Metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status200OK, typeof(TBody), ["application/json"]));
            }
        }

        // Metadata without a type, and with typeof(void).
        public sealed class Queued : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) { httpContext.Response.StatusCode = 202; return Task.CompletedTask; }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(202));
        }

        public sealed class Gone : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) { httpContext.Response.StatusCode = 410; return Task.CompletedTask; }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status410Gone, typeof(void)));
        }

        // The attribute as the metadata.
        public sealed class Shortage(ShortageProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = 422;
                return httpContext.Response.WriteAsJsonAsync<object>(body, options: null, contentType: "application/problem+json");
            }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder)
            {
                builder.Metadata.Add(new ProducesResponseTypeAttribute<ShortageProblem>(422, "application/problem+json"));
            }
        }

        public sealed class Clash : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) { httpContext.Response.StatusCode = 409; return Task.CompletedTask; }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(409));
        }

        public sealed class Emptied : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) { httpContext.Response.StatusCode = 204; return Task.CompletedTask; }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(204, typeof(void)));
        }

        public static class Codes { public static readonly int Conflict = 409; }

        // A status the reader does not follow: no constant.
        public sealed class Computed : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext) { httpContext.Response.StatusCode = 409; return Task.CompletedTask; }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(Codes.Conflict, typeof(ShortageProblem)));
        }

        // The implementation in a generic base class, with the base's type arguments.
        public abstract class ProblemBase<TCode, TBody>(TBody body) : IResult, IEndpointMetadataProvider
            where TCode : ICode
            where TBody : ProblemDetails
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = TCode.Value;
                return httpContext.Response.WriteAsJsonAsync<object>(body, options: null, contentType: "application/problem+json");
            }
            public static void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(TCode.Value, typeof(TBody), ["application/problem+json"]));
        }
        public sealed class DerivedShortage(ShortageProblem body) : ProblemBase<Code422, ShortageProblem>(body);

        // A partial method, its body in the implementing part.
        public sealed partial class PartialShortage(ShortageProblem body) : IResult, IEndpointMetadataProvider
        {
            public Task ExecuteAsync(HttpContext httpContext)
            {
                httpContext.Response.StatusCode = 422;
                return httpContext.Response.WriteAsJsonAsync<object>(body, options: null, contentType: "application/problem+json");
            }
            public static partial void PopulateMetadata(MethodInfo method, EndpointBuilder builder);
        }
        public sealed partial class PartialShortage
        {
            public static partial void PopulateMetadata(MethodInfo method, EndpointBuilder builder) =>
                builder.Metadata.Add(new ProducesResponseTypeMetadata(422, typeof(ShortageProblem), ["application/problem+json"]));
        }

        public sealed record Lantern(int Id, string Name);
        public sealed record Refusal(string Reason);
        public sealed record LanternDraft(string Name);
        public sealed record AllotRequest(int Units);
        public enum ShortageKind { Gone, Discontinued }
        public sealed class ShortageProblem : ProblemDetails
        {
            public required ShortageKind Shortfall { get; init; }
        }
        """;

    /// <summary>The usings of <see cref="Types"/> and the controllers.</summary>
    public const string Usings = """
        using System.Reflection;
        using System.Text.Json.Serialization;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Http.HttpResults;
        using Microsoft.AspNetCore.Http.Metadata;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.Extensions.DependencyInjection;
        """;

    /// <summary>The issue's backend, with every position of a return type.</summary>
    public const string Kiosk = Usings + """

        namespace Kiosk;

        """ + Types + """

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddProblemDetails();
                services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
                services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
            }

            public static void Map(WebApplication app) => app.UseStatusCodePages();
        }

        [ApiController, Route("lanterns")]
        public sealed class LanternsController : ControllerBase
        {
            private static ShortageProblem Short() => new() { Detail = "Too few", Shortfall = ShortageKind.Gone };

            [HttpPost("{id:int}/allot")]
            public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request)
                => request.Units > 5
                    ? new TypedProblem<Code422, ShortageProblem>(Short())
                    : TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/retitle")]
            public Results<Ok<Lantern>, TypedProblem<Code400, ProblemDetails>> Retitle(int id, LanternDraft wish)
                => wish.Name.Length == 0
                    ? new TypedProblem<Code400, ProblemDetails>(new ProblemDetails { Detail = "No name" })
                    : TypedResults.Ok(new Lantern(id, wish.Name));

            // The workaround of the report: the annotation next to the type that says the same.
            [HttpPost("{id:int}/allot-annotated")]
            [ProducesResponseType<ShortageProblem>(422, "application/problem+json")]
            public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> AllotAnnotated(int id, AllotRequest request)
                => request.Units > 5 ? new TypedProblem<Code422, ShortageProblem>(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/allot-task")]
            public async Task<Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>> AllotTask(int id, AllotRequest request)
            {
                await Task.Yield();
                return request.Units > 5 ? new TypedProblem<Code422, ShortageProblem>(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));
            }

            [HttpPost("{id:int}/allot-value-task")]
            public async ValueTask<Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>> AllotValueTask(int id, AllotRequest request)
            {
                await Task.Yield();
                return request.Units > 5 ? new TypedProblem<Code422, ShortageProblem>(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));
            }

            [HttpPost("{id:int}/allot-plain")]
            public TypedProblem<Code422, ShortageProblem> AllotPlain(int id, AllotRequest request) => new(Short());

            [HttpPost("{id:int}/allot-task-plain")]
            public async Task<TypedProblem<Code422, ShortageProblem>> AllotTaskPlain(int id, AllotRequest request)
            {
                await Task.Yield();
                return new(Short());
            }

            [HttpPost("{id:int}/allot-mvc")]
            public TypedProblemResult<Code422, ShortageProblem> AllotMvc(int id, AllotRequest request) => new(Short());

            [HttpPost("{id:int}/allot-mvc-task")]
            public async Task<TypedProblemResult<Code422, ShortageProblem>> AllotMvcTask(int id, AllotRequest request)
            {
                await Task.Yield();
                return new(Short());
            }

            // The framework reads the declared type only.
            [HttpPost("{id:int}/allot-iaction")]
            public IActionResult AllotIAction(int id, AllotRequest request) => new TypedProblemResult<Code422, ShortageProblem>(Short());

            [HttpPost("{id:int}/allot-action-result")]
            public ActionResult<TypedProblem<Code422, ShortageProblem>> AllotActionResult(int id, AllotRequest request) => new TypedProblem<Code422, ShortageProblem>(Short());

            [HttpPost("{id:int}/allot-bare")]
            public Results<Ok<Lantern>, BareTypedProblem<Code422, ShortageProblem>> AllotBare(int id, AllotRequest request)
                => request.Units > 5 ? new BareTypedProblem<Code422, ShortageProblem>(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/allot-ok")]
            public Results<TypedOk<Lantern>, TypedProblem<Code422, ShortageProblem>> AllotOk(int id, AllotRequest request)
                => request.Units > 5 ? new TypedProblem<Code422, ShortageProblem>(Short()) : new TypedOk<Lantern>(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/queue")]
            public Results<Ok<Lantern>, Queued, Gone> Queue(int id) => id switch
            {
                1 => TypedResults.Ok(new Lantern(id, "Lantern")),
                2 => new Queued(),
                _ => new Gone(),
            };

            [HttpPost("{id:int}/clash")]
            public Results<Ok<Lantern>, Clash, Emptied> Clash(int id) => id switch
            {
                1 => TypedResults.Ok(new Lantern(id, "Lantern")),
                2 => new Clash(),
                _ => new Emptied(),
            };

            [HttpPost("{id:int}/queue-plain")]
            public Queued QueuePlain(int id) => new();

            [HttpPost("{id:int}/shortage")]
            public Results<Ok<Lantern>, Shortage> Shortage(int id) => id == 1 ? TypedResults.Ok(new Lantern(id, "Lantern")) : new Shortage(Short());

            [HttpPost("{id:int}/computed")]
            public Results<Ok<Lantern>, Computed> Compute(int id) => id == 1 ? TypedResults.Ok(new Lantern(id, "Lantern")) : new Computed();

            // A Results<…> nested in Results<…>: its members are the operation's.
            [HttpPost("{id:int}/allot-nested")]
            public Results<Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>, NotFound> AllotNested(int id, AllotRequest request)
                => id == 0
                    ? TypedResults.NotFound()
                    : request.Units > 5
                        ? (Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>)new TypedProblem<Code422, ShortageProblem>(Short())
                        : (Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>>)TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/allot-base")]
            public Results<Ok<Lantern>, DerivedShortage> AllotBase(int id, AllotRequest request)
                => request.Units > 5 ? new DerivedShortage(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));

            [HttpPost("{id:int}/allot-partial")]
            public Results<Ok<Lantern>, PartialShortage> AllotPartial(int id, AllotRequest request)
                => request.Units > 5 ? new PartialShortage(Short()) : TypedResults.Ok(new Lantern(id, "Lantern"));
        }

        // An annotation of the controller for the status the type declares: the server writes the
        // type's body, a filter may write the annotation's; the client has both.
        [ApiController, Route("shelf"), ProducesResponseType<Refusal>(422)]
        public sealed class ShelfController : ControllerBase
        {
            [HttpPost("{id:int}/allot")]
            public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Allot(int id, AllotRequest request)
                => request.Units > 5
                    ? new TypedProblem<Code422, ShortageProblem>(new ShortageProblem { Detail = "Too few", Shortfall = ShortageKind.Gone })
                    : TypedResults.Ok(new Lantern(id, "Lantern"));
        }

        // An API convention next to the type's metadata.
        [ApiController, Route("conventional"), ApiConventionType(typeof(DefaultApiConventions))]
        public sealed class ConventionalController : ControllerBase
        {
            [HttpPost]
            public Results<Ok<Lantern>, TypedProblem<Code422, ShortageProblem>> Post(Lantern lantern)
                => lantern.Id > 5 ? new TypedProblem<Code422, ShortageProblem>(new ShortageProblem { Detail = "Too few", Shortfall = ShortageKind.Gone }) : TypedResults.Ok(lantern);
        }
        """;
}
