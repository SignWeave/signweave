using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

// The backend the documentation's examples are written against (docs/guides). It is compiled
// into the tests to be hosted, and embedded so the clients are generated from the same source.
// A region between "docs:begin <name>" and "docs:end <name>" is shown in the documentation;
// DocsSnippetTests fails when the two differ.
namespace Notebook;

// docs:begin types
public sealed record Note(int Id, string Title, string? Text, NoteColor Color);

public sealed record NoteDraft(string Title, string? Text = null, NoteColor Color = NoteColor.Plain);

public enum NoteColor { Plain, Yellow, Red }

public sealed record Page<T>(IReadOnlyList<T> Items, int Total);
// docs:end types

public sealed record ServiceStatus(string Version, int Notes);

// docs:begin status-controller
[ApiController, Route("status")]
public sealed class StatusController(NoteStore notes) : ControllerBase
{
    [HttpGet]
    public ActionResult<ServiceStatus> Get() => new ServiceStatus("1.4.0", notes.Count);
}
// docs:end status-controller

// docs:begin query-object
public sealed class NoteFilter
{
    public string? Text { get; set; }
    public NoteColor? Color { get; set; }
    public List<string>? Tags { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}
// docs:end query-object

[ApiController, Route("notes"), Authorize]
public sealed class NotesController(NoteStore notes, IHubContext<NotesHub, INotesReceiver> hub) : ControllerBase
{
    // docs:begin query-action
    [HttpGet]
    public ActionResult<Page<Note>> List([FromQuery] NoteFilter filter) => notes.Find(filter);
    // docs:end query-action

    // docs:begin notes-actions
    // docs:begin get-note
    [HttpGet("{id:int}")]
    public Results<Ok<Note>, NotFound<ProblemDetails>> Get(int id)
        => notes.Get(id) is { } note
            ? TypedResults.Ok(note)
            : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });
    // docs:end get-note

    [HttpPost]
    public async Task<Results<Created<Note>, ValidationProblem>> Create(NoteDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["title"] = ["A note needs a title."] });

        var note = notes.Add(draft);
        await hub.Clients.All.NoteChanged(note);
        return TypedResults.Created($"/notes/{note.Id}", note);
    }
    // docs:end notes-actions

    [HttpDelete("{id:int}")]
    public Results<NoContent, NotFound<ProblemDetails>> Delete(int id)
        => notes.Remove(id)
            ? TypedResults.NoContent()
            : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });

    // docs:begin params-action
    /// <summary>Adds copies of a note.</summary>
    /// <param name="id">The note to copy.</param>
    /// <param name="count">How many copies to add.</param>
    /// <param name="title">The title of the copies. Without one they have the note's.</param>
    /// <param name="key">A key that was sent before adds nothing and gives the copies of then.</param>
    [HttpPost("{id:int}/copies")]
    public Results<Ok<Note[]>, NotFound<ProblemDetails>> Copy(
        int id, int count = 1, string? title = null, [FromHeader(Name = "Idempotency-Key")] string? key = null)
        => notes.Get(id) is { } note
            ? TypedResults.Ok(notes.Copy(note, count, title ?? note.Title, key))
            : TypedResults.NotFound(new ProblemDetails { Title = $"There is no note {id}." });
    // docs:end params-action
}

public sealed record Attachment(int Id, string FileName, long Size, string? Caption);

// docs:begin files-controller
[ApiController, Route("attachments")]
public sealed class AttachmentsController(AttachmentStore attachments) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<Attachment>> Upload(IFormFile file, [FromForm] string? caption)
    {
        using var content = new MemoryStream();
        await file.CopyToAsync(content);
        return attachments.Add(file.FileName, file.ContentType, content.ToArray(), caption);
    }

    [HttpGet("{id:int}")]
    public Results<FileContentHttpResult, NotFound> Download(int id)
        => attachments.Get(id) is { } found
            ? TypedResults.File(found.Content, found.ContentType, found.Attachment.FileName)
            : TypedResults.NotFound();

    [HttpGet("export")]
    public FileContentResult Export()
        => File(Encoding.UTF8.GetBytes(attachments.Csv()), "text/csv", "attachments.csv");
}
// docs:end files-controller

public sealed record Credentials(string User, string Password);

public sealed record RefreshRequest(string RefreshToken);

public sealed record Session(string AccessToken, string RefreshToken);

// docs:begin session-controller
[ApiController, Route("session")]
public sealed class SessionController(TokenStore tokens) : ControllerBase
{
    [HttpPost]
    public Results<Ok<Session>, UnauthorizedHttpResult> Open(Credentials credentials)
        => credentials.Password == "secret" ? TypedResults.Ok(tokens.Open(credentials.User)) : TypedResults.Unauthorized();

    [HttpPost("refresh")]
    public Results<Ok<Session>, UnauthorizedHttpResult> Refresh(RefreshRequest request)
        => tokens.Refresh(request.RefreshToken) is { } session ? TypedResults.Ok(session) : TypedResults.Unauthorized();
}
// docs:end session-controller

public sealed record Account(string User);

// Who is signed in (#391): a page with a cookie session learns from it whether a session exists.
[ApiController, Route("account"), Authorize]
public sealed class AccountController : ControllerBase
{
    [HttpGet]
    public ActionResult<Account> Get() => new Account(User.Identity?.Name ?? "");
}

// docs:begin hub
public interface INotesReceiver
{
    Task NoteChanged(Note note);
}

[Authorize]
public sealed class NotesHub(NoteStore notes) : Hub<INotesReceiver>
{
    public Task<int> CountNotes() => Task.FromResult(notes.Count);
}
// docs:end hub

public static class Startup
{
    public const string Scheme = "Bearer";

    // docs:begin json-options
    public static IMvcBuilder AddBackend(IServiceCollection services)
    {
        services.AddSingleton<NoteStore>();
        services.AddSingleton<AttachmentStore>();
        services.AddSingleton<TokenStore>();
        services.AddAuthentication(Scheme).AddScheme<AuthenticationSchemeOptions, BearerTokens>(Scheme, null);
        services.AddAuthorization();

        // One helper for all three serializers: SignWeave reads the settings from here.
        services.ConfigureHttpJsonOptions(o => ConfigureJson(o.SerializerOptions));
        services.AddSignalR().AddJsonProtocol(o => ConfigureJson(o.PayloadSerializerOptions));
        return services.AddControllers().AddJsonOptions(o => ConfigureJson(o.JsonSerializerOptions));
    }

    private static void ConfigureJson(JsonSerializerOptions o)
        => o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
    // docs:end json-options

    public static void UseBackend(WebApplication app)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        app.MapHub<NotesHub>("/hubs/notes");
    }
}

/// <summary>Bearer tokens that <see cref="TokenStore"/> issued; a hub connection sends its token in the query.</summary>
public sealed class BearerTokens(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, TokenStore tokens)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        string? token = null;
        var header = Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.Ordinal))
            token = header["Bearer ".Length..];
        else if (Request.Path.StartsWithSegments("/hubs"))
            token = Request.Query["access_token"];

        if (token is null || tokens.UserOf(token) is not { } user)
            return Task.FromResult(AuthenticateResult.NoResult());

        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, user)], Startup.Scheme);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Startup.Scheme)));
    }
}

public sealed class TokenStore
{
    private readonly ConcurrentDictionary<string, string> _access = new();
    private readonly ConcurrentDictionary<string, string> _refresh = new();

    public Session Open(string user)
    {
        var session = new Session(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"));
        _access[session.AccessToken] = user;
        _refresh[session.RefreshToken] = user;
        return session;
    }

    public Session? Refresh(string refreshToken) => _refresh.TryRemove(refreshToken, out var user) ? Open(user) : null;

    public string? UserOf(string accessToken) => _access.TryGetValue(accessToken, out var user) ? user : null;

    /// <summary>Ends every access token, as their lifetime would; the refresh tokens stay.</summary>
    public void ExpireAccessTokens() => _access.Clear();
}

public sealed class NoteStore
{
    private readonly ConcurrentDictionary<int, Note> _notes = new();
    private readonly ConcurrentDictionary<string, Note[]> _copies = new();
    private int _nextId;

    public int Count => _notes.Count;

    public Note? Get(int id) => _notes.TryGetValue(id, out var note) ? note : null;

    public Note Add(NoteDraft draft)
    {
        var note = new Note(Interlocked.Increment(ref _nextId), draft.Title, draft.Text, draft.Color);
        _notes[note.Id] = note;
        return note;
    }

    public bool Remove(int id) => _notes.TryRemove(id, out _);

    /// <summary>Adds copies of a note, or gives the ones the key has made before.</summary>
    public Note[] Copy(Note note, int count, string title, string? key)
    {
        return key is null ? Add() : _copies.GetOrAdd(key, _ => Add());

        Note[] Add() => [.. Enumerable.Range(0, count).Select(_ => this.Add(new NoteDraft(title, note.Text, note.Color)))];
    }

    public Page<Note> Find(NoteFilter filter)
    {
        var found = _notes.Values
            .Where(note => filter.Text is null || note.Title.Contains(filter.Text, StringComparison.OrdinalIgnoreCase))
            .Where(note => filter.Color is null || note.Color == filter.Color)
            .OrderBy(note => note.Id)
            .ToList();
        var items = found.Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToList();
        return new Page<Note>(items, found.Count);
    }
}

public sealed class AttachmentStore
{
    private readonly ConcurrentDictionary<int, (Attachment Attachment, string ContentType, byte[] Content)> _files = new();
    private int _nextId;

    public Attachment Add(string fileName, string contentType, byte[] content, string? caption)
    {
        var attachment = new Attachment(Interlocked.Increment(ref _nextId), fileName, content.LongLength, caption);
        _files[attachment.Id] = (attachment, contentType, content);
        return attachment;
    }

    public (Attachment Attachment, string ContentType, byte[] Content)? Get(int id) => _files.TryGetValue(id, out var file) ? file : null;

    public string Csv()
        => string.Join('\n', _files.Values.OrderBy(file => file.Attachment.Id).Select(file => $"{file.Attachment.Id},{file.Attachment.FileName},{file.Attachment.Size}"));
}
