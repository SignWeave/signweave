using System.Text.Json;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddControllers()
    .AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));

builder.Services
    .AddSignalR()
    .AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));

var app = builder.Build();

app.MapControllers();
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Run();

static void ConfigureJson(JsonSerializerOptions o)
{
    o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
}

public partial class Program;
