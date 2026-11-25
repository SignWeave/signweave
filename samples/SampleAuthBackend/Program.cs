using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using SampleAuthBackend.Auth;
using SampleAuthBackend.Notifications;

// Pin the dev port for samples-e2e, unless the environment names the URLs (the Docker demo, samples/compose.yaml).
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
    Environment.SetEnvironmentVariable("ASPNETCORE_URLS", "http://localhost:5081");

var builder = WebApplication.CreateBuilder(args);

const string DevSecret = "this-is-a-development-secret-do-not-use-in-prod-1234567890abcdef";
const string Issuer = "signweave-sample-auth";
const string Audience = "signweave-sample-auth";

builder.Services.AddSingleton(new TokenIssuer(DevSecret, Issuer, Audience));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = Issuer,
            ValidateAudience = true,
            ValidAudience = Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(DevSecret)),
            ValidateLifetime = true,
        };
        // SignalR sends the access_token in the query string for /hubs/* — pull it through.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = ctx =>
            {
                var accessToken = ctx.Request.Query["access_token"];
                var path = ctx.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                    ctx.Token = accessToken;
                return Task.CompletedTask;
            },
        };
    });

builder.Services.AddAuthorization();

builder.Services
    .AddControllers()
    .AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));

builder.Services
    .AddSignalR()
    .AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));

builder.Services.AddSingleton<INotificationStore, InMemoryNotificationStore>();
builder.Services.AddSingleton<NotificationPublisher>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<NotificationPublisher>());

builder.Services.AddCors(o => o.AddPolicy("AuthDemoCors", p => p
    .WithOrigins("http://localhost:5180", "http://localhost:4180")
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

var app = builder.Build();

app.UseCors("AuthDemoCors");
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<NotificationsHub>("/hubs/notifications");
app.MapGet("/healthz", () => Results.Ok(new { status = "ok" }));

app.Run();

static void ConfigureJson(JsonSerializerOptions o)
{
    o.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
}

public partial class Program;
