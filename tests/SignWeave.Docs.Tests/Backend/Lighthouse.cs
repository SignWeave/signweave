// docs:begin problem-kinds-usings
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Mvc;
// docs:end problem-kinds-usings
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;

// A third backend for the documentation's examples: one that writes a member into the framework's
// problems that says which one it is, declared under responses.problemDiscriminator (#358).
// Compiled into the tests and embedded, like Notebook.cs; hosted on its own, since the member
// goes into every problem the host writes.
namespace Lighthouse;

// docs:begin problem-kinds
public static class ProblemKinds
{
    public static void AddProblemKinds(IServiceCollection services)
    {
        // Both options: MVC writes model validation's problem with the first, a result of
        // HttpResults and the problem writer of AddProblemDetails() with the second.
        // PostConfigure runs after every Configure, so the modifier wraps the resolvers that
        // AddProblemDetails() adds as well.
        services.PostConfigure<Microsoft.AspNetCore.Mvc.JsonOptions>(options =>
            options.JsonSerializerOptions.TypeInfoResolver = options.JsonSerializerOptions.TypeInfoResolver!.WithAddedModifier(Write));
        services.PostConfigure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
            options.SerializerOptions.TypeInfoResolver = options.SerializerOptions.TypeInfoResolver!.WithAddedModifier(Write));
    }

    // "$type": "validation" for a validation problem, "problem" for the framework's other problems.
    private static void Write(JsonTypeInfo type)
    {
        if (type.Type != typeof(ProblemDetails) && type.Type != typeof(HttpValidationProblemDetails) && type.Type != typeof(ValidationProblemDetails))
            return;
        var kind = type.CreateJsonPropertyInfo(typeof(string), "$type");
        kind.Get = problem => problem is HttpValidationProblemDetails ? "validation" : "problem";
        kind.Order = -100;   // first, as a discriminator is written
        type.Properties.Add(kind);
    }
}
// docs:end problem-kinds

public sealed record Lantern(int Id, string Name);

public sealed record LanternDraft(string Name);

public static class Startup
{
    public static IMvcBuilder AddBackend(IServiceCollection services)
    {
        ProblemKinds.AddProblemKinds(services);
        return services.AddControllers();
    }
}

// docs:begin lanterns-controller
[ApiController, Route("lanterns")]
public sealed class LanternsController : ControllerBase
{
    // 400: model validation's problem for a draft without a name, or the action's own.
    [HttpPut("{id:int}")]
    public Results<Ok<Lantern>, BadRequest<ProblemDetails>> Rename(int id, LanternDraft draft)
        => id == 0
            ? TypedResults.BadRequest(new ProblemDetails { Title = "Lantern 0 cannot be renamed." })
            : TypedResults.Ok(new Lantern(id, draft.Name));
}
// docs:end lanterns-controller
