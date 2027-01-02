using SignWeave.Templating;
using System.Text;
using System.Text.RegularExpressions;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class RestClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model, options.RootNamespace);
        var template = TemplateLoader.Load("rest_clients");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Rest/RestClients.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model, string rootNamespace)
    {
        var sb = new StringBuilder();
        var typeNames = TypeNameResolver.For(model);
        ObsoleteRendering.AppendPragmaSuppression(sb, model);
        foreach (var resource in model.Rest)
        {
            // The result records of the operations, before the interface (ADR 0040, addendum of #297).
            foreach (var op in resource.Operations.Where(HasStatusResult))
                AppendUnionRecord(sb, resource, op, typeNames, rootNamespace);
            foreach (var op in resource.Operations.Where(o => o.Form is { IsRaw: false }))
                AppendFormRecord(sb, resource, op, typeNames);
            AppendInterface(sb, resource, typeNames);
            AppendClass(sb, resource, model, typeNames, rootNamespace);
        }
        if (model.Rest.Count > 0)
            AppendRequests(sb);
        return sb.ToString();
    }

    /// <summary>
    /// <c>EnsureSuccess()</c> on the task a REST method returns (#297), so that
    /// <c>await client.Items.GetAsync(id).EnsureSuccess()</c> needs no parentheses: one overload
    /// per result that has the method. A <c>Task&lt;T&gt;</c> is not covariant, so one generic
    /// method over the results could not take them.
    /// <para>
    /// The class goes into <c>ApiResult.cs</c>, in the root namespace, and writes every type with
    /// its namespace. In the <c>Rest</c> namespace a class of the client would hide a contract of
    /// the same name (<c>ApiResultExtensions</c>), and the contracts imported there would hide a
    /// result's name.
    /// </para>
    /// </summary>
    internal static void AppendEnsureSuccessExtensions(StringBuilder sb, Model model, string rootNamespace)
    {
        var typeNames = TypeNameResolver.For(model).Qualified(rootNamespace + ".Contracts");
        var results = model.Rest.SelectMany(r => r.Operations.Where(HasStatusResult).Select(op => (Resource: r, Operation: op)))
            .Select(x => (Name: $"global::{rootNamespace}.Rest.{BuildUnionTypeName(x.Resource, x.Operation)}", Value: SuccessValueType(x.Operation, typeNames)))
            .Where(x => x.Value is not null)
            .ToList();
        if (results.Count == 0)
            return;

        sb.AppendLine().AppendLine($$"""
            /// <summary>
            /// <c>EnsureSuccess()</c> on the task a REST method returns: <c>await client.Items.GetAsync(id).EnsureSuccess()</c>
            /// awaits the result and returns the body of its success arm, or throws the
            /// <see cref="global::{{rootNamespace}}.ApiException"/> of any other arm.
            /// </summary>
            public static class ApiResultExtensions
            {
            """);
        for (var i = 0; i < results.Count; i++)
        {
            var (name, value) = results[i];
            if (i > 0)
                sb.AppendLine();
            sb.AppendLine($"    /// <summary>Awaits the result and returns <see cref=\"{name}.EnsureSuccess\"/>.</summary>");
            sb.AppendLine(value == ""
                ? $"    public static async global::System.Threading.Tasks.Task EnsureSuccess(this global::System.Threading.Tasks.Task<{name}> result)"
                : $"    public static async global::System.Threading.Tasks.Task<{value}> EnsureSuccess(this global::System.Threading.Tasks.Task<{name}> result)");
            sb.AppendLine("        => (await result.ConfigureAwait(false)).EnsureSuccess();");
        }
        sb.AppendLine("}");
    }

    /// <summary>
    /// What the façade does to each request before it is sent (#89): the token of
    /// <c>AccessTokenProvider</c>, and an absolute URL where the <c>HttpClient</c> has no base
    /// address of its own, which the façade does not give a client of the caller's. One path for
    /// the façade's own client and the caller's: an <c>HttpClient</c> sends a request once, so no
    /// handler of the façade could stand in front of a caller's. It is also where a disposed façade
    /// refuses a call (#416), which a caller's client, never disposed by the façade, would send.
    /// </summary>
    private static void AppendRequests(StringBuilder sb)
    {
        sb.AppendLine("""
            /// <summary>Prepares the requests of the façade's REST clients: the bearer token, and the base address where the client has none.</summary>
            internal sealed class RestRequests
            {
                private readonly global::System.Action _throwIfDisposed;
                private readonly global::System.Uri? _baseAddress;
                private readonly global::System.Func<global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string?>>? _accessTokenProvider;

                public RestRequests(global::System.Action throwIfDisposed, global::System.Uri? baseAddress, global::System.Func<global::System.Threading.CancellationToken, global::System.Threading.Tasks.Task<string?>>? accessTokenProvider)
                {
                    _throwIfDisposed = throwIfDisposed;
                    _baseAddress = baseAddress;
                    _accessTokenProvider = accessTokenProvider;
                }

                /// <summary>
                /// Refuses the request of a façade whose disposal has begun, whoever the
                /// <c>HttpClient</c> belongs to; one that passed here before is not held back. Then
                /// an absolute URL from the base address, if one was given; the token as the
                /// <c>Authorization</c> header, asked for each request, unless the request has one (a
                /// header parameter). It wins over a default header of the client, which a token of null
                /// or empty leaves in place.
                /// </summary>
                public async global::System.Threading.Tasks.Task PrepareAsync(global::System.Net.Http.HttpRequestMessage request, global::System.Threading.CancellationToken cancellationToken)
                {
                    _throwIfDisposed();
                    if (_baseAddress is not null && request.RequestUri is { IsAbsoluteUri: false } relative)
                        request.RequestUri = new global::System.Uri(_baseAddress, relative);
                    if (_accessTokenProvider is not null && request.Headers.Authorization is null)
                    {
                        var token = await _accessTokenProvider(cancellationToken).ConfigureAwait(false);
                        if (!string.IsNullOrEmpty(token))
                            request.Headers.Authorization = new global::System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                    }
                }

                /// <summary>
                /// The URL of an operation, for its …Url method: absolute against the base address its
                /// request goes to (the façade's, else that of the HttpClient), as it is resolved when
                /// the request is sent; relative where there is none. A user name or a password of the
                /// base address is left out: the request does not carry them in its URL either.
                /// </summary>
                public static global::System.Uri Url(global::System.Net.Http.HttpClient http, RestRequests? requests, string target)
                {
                    var relative = new global::System.Uri(target, global::System.UriKind.Relative);
                    var baseAddress = requests?._baseAddress ?? http.BaseAddress;
                    if (baseAddress is null)
                        return relative;
                    var absolute = new global::System.Uri(baseAddress, relative);
                    return absolute.UserInfo.Length == 0
                        ? absolute
                        : new global::System.UriBuilder(absolute) { UserName = string.Empty, Password = string.Empty }.Uri;
                }
            }

            """);
    }

    private static void AppendInterface(StringBuilder sb, RestResource resource, TypeNameResolver typeNames)
    {
        sb.Append("public interface I").Append(resource.Name).AppendLine("Client");
        sb.AppendLine("{");
        foreach (var op in resource.Operations)
        {
            // A streaming operation cannot be called: it has its URL only (#272).
            if (!op.IsStreaming)
            {
                DocComment.Append(sb, op.XmlDoc, indent: "    ");
                ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
                sb.Append("    ").Append(BuildReturnType(op, resource)).Append(' ').Append(MethodName(op)).Append('(');
                sb.Append(BuildParameterList(op, typeNames, resource));
                sb.AppendLine(");");
            }
            AppendUrlDoc(sb, op);
            ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
            sb.Append("    global::System.Uri ").Append(UrlMethodName(op)).Append('(').Append(BuildUrlParameterList(op, typeNames)).AppendLine(");");
        }
        sb.AppendLine("}").AppendLine();
    }

    private static void AppendClass(StringBuilder sb, RestResource resource, Model model, TypeNameResolver typeNames, string rootNamespace)
    {
        var useDefaultsHelper = HasDefaultJsonOptions(model, rootNamespace);

        sb.Append("public sealed class ").Append(ClassName(resource)).Append(" : I").Append(resource.Name).AppendLine("Client");
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::System.Net.Http.HttpClient _http;");
        sb.AppendLine("    private readonly global::System.Text.Json.JsonSerializerOptions _json;");
        sb.AppendLine("    private readonly RestRequests? _requests;");
        sb.AppendLine();
        // The façade's: its requests get the token and, where the client has none, the base address (#89).
        sb.Append("    internal ").Append(resource.Name).AppendLine("Client(global::System.Net.Http.HttpClient http, global::System.Text.Json.JsonSerializerOptions json, RestRequests requests)");
        sb.AppendLine("        : this(http, json)");
        sb.AppendLine("    {");
        sb.AppendLine("        _requests = requests;");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.Append("    public ").Append(resource.Name).AppendLine("Client(global::System.Net.Http.HttpClient http, global::System.Text.Json.JsonSerializerOptions? json = null)");
        sb.AppendLine("    {");
        sb.AppendLine("        _http = http;");
        if (useDefaultsHelper)
            sb.AppendLine("        _json = json ?? CreateDefaultJsonOptions();");
        else
            sb.AppendLine("        _json = json ?? new global::System.Text.Json.JsonSerializerOptions();");
        sb.AppendLine("    }");
        sb.AppendLine();

        // The checks on path values and the helpers for headers the methods call; the class declares them at its end.
        var pathChecks = new HashSet<string>(StringComparer.Ordinal);
        foreach (var op in resource.Operations)
        {
            // Each operation: the call (none for a stream), its URL, and what builds both (#272).
            if (!op.IsStreaming)
                AppendMethodBody(sb, resource, op, model, typeNames, pathChecks, rootNamespace);
            AppendUrlMethod(sb, op, typeNames, rootNamespace);
            AppendTarget(sb, resource, op, model, typeNames, pathChecks);
        }

        if (useDefaultsHelper)
            AppendDefaultJsonOptions(sb, model, rootNamespace);

        var stringErrorArm = HasLenientErrorArm(resource, withStringBody: true);
        if (stringErrorArm || resource.Operations.Any(op => op.Responses.Any(IsStringArm)))
            AppendReadString(sb);
        if (stringErrorArm)
            AppendTryReadString(sb);
        if (resource.Operations.Any(NeedsReadJson))
            AppendReadJson(sb);
        if (HasLenientErrorArm(resource, withStringBody: false))
            AppendTryReadJson(sb);
        if (resource.Operations.Any(HasStatusResult))
            AppendReadUnexpectedJson(sb);
        if (resource.Operations.Any(op => op.Responses.Any(r => HandsOutUntyped(r, op))))
            AppendReadUntyped(sb);
        if (resource.Operations.Any(op => HandsOutResponse(op) && HasStatusResult(op)) || resource.Operations.Any(op => op.Responses.Any(r => HandsOutUntyped(r, op))))
            AppendReadText(sb);
        foreach (var op in resource.Operations.Where(HasStatusResult))
        {
            foreach (var resp in op.Responses)
            {
                if (FormsOf(resp) is { } forms)
                    AppendFormReader(sb, resource, op, resp, forms, typeNames);
            }
        }

        AppendPathChecks(sb, pathChecks);
        AppendHeaderHelpers(sb, pathChecks);

        sb.AppendLine("}").AppendLine();
    }

    /// <summary>Whether the client's JSON options differ from those of <c>System.Text.Json</c>: then <see cref="AppendDefaultJsonOptions"/> writes them.</summary>
    internal static bool HasDefaultJsonOptions(Model model, string rootNamespace)
        => NamingPolicies.Expression(model.Serialization.Rest.PropertyNaming, rootNamespace) != "null"
            || model.Serialization.Rest.StringEnumsEnabled
            || NumberHandlings.Expression(model.Serialization.Rest.NumberFormat) is not null;

    /// <summary>
    /// <c>CreateDefaultJsonOptions()</c>: the JSON options of the backend's REST API, which a client
    /// class uses where the caller gives it none, and <c>ApiResult</c> for a body that was built in
    /// code (#404).
    /// </summary>
    internal static void AppendDefaultJsonOptions(StringBuilder sb, Model model, string rootNamespace)
    {
        sb.AppendLine("    private static global::System.Text.Json.JsonSerializerOptions CreateDefaultJsonOptions()");
        sb.AppendLine("    {");
        sb.AppendLine("        var o = new global::System.Text.Json.JsonSerializerOptions");
        sb.AppendLine("        {");
        sb.Append("            PropertyNamingPolicy = ").Append(NamingPolicies.Expression(model.Serialization.Rest.PropertyNaming, rootNamespace)).AppendLine(",");
        // Numbers the server writes as strings or names (ADR 0042).
        if (NumberHandlings.Expression(model.Serialization.Rest.NumberFormat) is { } numbers)
            sb.Append("            NumberHandling = ").Append(numbers).AppendLine(",");
        sb.AppendLine("        };");
        if (model.Serialization.Rest.StringEnumsEnabled)
        {
            sb.Append("        o.Converters.Add(new global::System.Text.Json.Serialization.JsonStringEnumConverter(")
              .Append(NamingPolicies.Expression(model.Serialization.Rest.DefaultEnumNaming, rootNamespace)).AppendLine("));");
        }
        sb.AppendLine("        return o;");
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    private static string ClassName(RestResource resource) => resource.Name + "Client";

    /// <summary>
    /// Whether the operation has a method, which returns a result (ADR 0040, addendum of #297):
    /// every operation but a stream, which has its URL only (#272).
    /// </summary>
    private static bool HasStatusResult(RestOperation op) => !op.IsStreaming;

    private const string NullBodyMessage = "The response is the JSON null, where the operation declares a body that is not nullable.";

    /// <summary>
    /// The expression for the value of a success arm with a body, from the response's text.
    /// <list type="bullet">
    ///   <item>A string: text or JSON, as the response's content type says (#232).</item>
    ///   <item>A body that may be absent (ADR 0017) or null (#246): null for no text, else the
    ///   JSON, which may be <c>null</c>.</item>
    ///   <item>Any other body has to be there.</item>
    /// </list>
    /// </summary>
    private static string SuccessValue(RestResponse resp, Model model, TypeNameResolver typeNames, string response, string text, string json)
    {
        var whenAbsent = resp.IsBodyOptional ? $"string.IsNullOrEmpty({text}) ? null : " : "";
        if (IsStringArm(resp))
        {
            return resp.IsBodyNullable
                ? $"{whenAbsent}ReadString({response}, {text}, {json}, nullable: true)"
                : $"{whenAbsent}ReadString({response}, {text}, {json}, nullable: false)!";
        }

        var type = BodyTypeExpression(resp, typeNames);
        if (resp.IsBodyNullable)
        {
            // int? for a value type: the JSON null is a value of it.
            return $"string.IsNullOrEmpty({text}) ? null : global::System.Text.Json.JsonSerializer.Deserialize<{type}{(IsValueTypeBody(resp, model) ? "?" : "")}>({text}, {json})";
        }

        return resp.IsBodyOptional
            ? $"{whenAbsent}global::System.Text.Json.JsonSerializer.Deserialize<{type}>({text}, {json})"
            : $"ReadJson<{type}>({response}, {text}, {json})";
    }

    /// <summary>
    /// Whether a 204 is the null of this arm (#246): MVC answers a null value with 204 whatever
    /// status the action's result has, so the arm of the value has to take it. Not where the
    /// operation has an arm for 204 of its own.
    /// </summary>
    private static bool AnswersNullWith204(RestResponse resp, RestOperation op)
        => resp.IsBodyNullable && resp.StatusCode == 200 && resp.BodyTypes.Count > 0 && !IsBinary(resp) && op.Responses.All(r => r.StatusCode != 204);

    /// <summary>
    /// A success arm whose JSON body has to be there and is read from the text: one of several
    /// merged bodies (a <c>JsonElement</c>). One body is read from the stream (<see cref="ReadsFromStream"/>).
    /// </summary>
    private static bool NeedsReadJson(RestOperation op)
        => HasStatusResult(op) && op.Responses.Any(r => r.StatusCode is >= 200 and < 300 && r.BodyTypes.Count > 0 && !IsBinary(r)
            && !IsStringArm(r) && !r.IsBodyOptional && !r.IsBodyNullable && FormsOf(r) is null && !ReadsFromStream(r));

    /// <summary>The reader of a JSON body that has to be there (#246), emitted into each client class that has one.</summary>
    private static void AppendReadJson(StringBuilder sb)
    {
        sb.AppendLine($$"""
                /// <summary>
                /// The JSON body of a success response the operation declares, which is not nullable:
                /// a response without a body, and the JSON null, are errors that say what arrived.
                /// </summary>
                private static T ReadJson<T>(global::System.Net.Http.HttpResponseMessage response, string body, global::System.Text.Json.JsonSerializerOptions json)
                {
                    if (body.Length == 0)
                        throw new global::System.Text.Json.JsonException($"The response has status {(int)response.StatusCode} and no body, where the operation declares one.");
                    var value = global::System.Text.Json.JsonSerializer.Deserialize<T>(body, json);
                    if (value is null)
                        throw new global::System.InvalidOperationException("{{NullBodyMessage}}");
                    return value;
                }

            """);
    }

    /// <summary>The reader of a body that is a string (#232), emitted into each client class that has one.</summary>
    private static void AppendReadString(StringBuilder sb)
    {
        sb.AppendLine($$"""
                /// <summary>
                /// The body of a response the operation declares as a string. A server writes a string as
                /// text (text/plain) or as a JSON string, and for an MVC action the request's Accept header
                /// decides which, so the response's content type says how to read it: JSON is parsed and
                /// has to be a string, anything else is the text as it is. Without a content type nothing
                /// says that the text is JSON, and it is taken as it is.
                /// <para>
                /// A response without a body (204, or no text and no content type) and the JSON null are
                /// null where the string is nullable. Where it is not, a 204 and the JSON null are errors,
                /// and an empty 200 is the empty string, which is how a server writes one as text.
                /// </para>
                /// </summary>
                private static string? ReadString(global::System.Net.Http.HttpResponseMessage response, string body, global::System.Text.Json.JsonSerializerOptions json, bool nullable)
                {
                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    var status = (int)response.StatusCode;
                    if (status == 204 || (body.Length == 0 && mediaType is null))
                    {
                        if (nullable)
                            return null;
                        if (status == 204)
                            throw new global::System.Text.Json.JsonException($"The response has status {status} and no body, where the operation declares one.");
                        return body;
                    }
                    var isJson = mediaType is not null
                        && (mediaType.EndsWith("/json", global::System.StringComparison.OrdinalIgnoreCase)
                            || mediaType.EndsWith("+json", global::System.StringComparison.OrdinalIgnoreCase));
                    if (!isJson)
                        return body;
                    var value = global::System.Text.Json.JsonSerializer.Deserialize<string>(body, json);
                    if (value is null && !nullable)
                        throw new global::System.InvalidOperationException("{{NullBodyMessage}}");
                    return value;
                }

            """);
    }

    /// <summary>The reader of an error body that is a string (#232, ADR 0027), emitted into each client class that has one.</summary>
    private static void AppendTryReadString(StringBuilder sb)
    {
        sb.AppendLine("""
                /// <summary>
                /// Reads the string body of an error response the operation declares, by its content type
                /// like ReadString: the text as it is, or a JSON string. It never throws: it returns null
                /// for an empty body, and for a JSON content type whose body is malformed or no string.
                /// </summary>
                private static string? TryReadString(global::System.Net.Http.HttpResponseMessage response, string body, global::System.Text.Json.JsonSerializerOptions json)
                {
                    if (body.Length == 0)
                        return null;
                    try
                    {
                        return ReadString(response, body, json, nullable: false);
                    }
                    catch (global::System.Exception e) when (e is global::System.Text.Json.JsonException or global::System.InvalidOperationException)
                    {
                        return null;
                    }
                }

            """);
    }

    /// <summary>The reader of a declared error body (ADR 0027), emitted into each client class that has one.</summary>
    private static void AppendTryReadJson(StringBuilder sb)
    {
        sb.AppendLine("""
                /// <summary>
                /// Reads the JSON body of an error response the operation declares. A proxy or CDN in front
                /// of the backend can answer the same status with plain text, HTML or nothing, so this never
                /// throws: it returns null for an empty body, a content type that isn't JSON, or malformed
                /// JSON. A response without a content type is parsed if it can be.
                /// </summary>
                private static T? TryReadJson<T>(global::System.Net.Http.HttpResponseMessage response, string body, global::System.Text.Json.JsonSerializerOptions json)
                {
                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    var isJson = mediaType is null
                        || mediaType.EndsWith("/json", global::System.StringComparison.OrdinalIgnoreCase)
                        || mediaType.EndsWith("+json", global::System.StringComparison.OrdinalIgnoreCase);
                    if (!isJson || body.Length == 0)
                        return default;
                    try
                    {
                        return global::System.Text.Json.JsonSerializer.Deserialize<T>(body, json);
                    }
                    catch (global::System.Text.Json.JsonException)
                    {
                        return default;
                    }
                }

            """);
    }

    /// <summary>The reader of the catch-all case's JSON (#195), emitted into each client class with a result type.</summary>
    private static void AppendReadUnexpectedJson(StringBuilder sb)
    {
        sb.AppendLine("""
                /// <summary>
                /// Reads the body of a response whose status the operation does not declare as JSON, for
                /// the catch-all case. It returns null unless the content type is JSON and the body parses;
                /// a response without a content type is not tried. This never throws.
                /// </summary>
                private static global::System.Text.Json.JsonElement? ReadUnexpectedJson(global::System.Net.Http.HttpResponseMessage response, string body)
                {
                    var mediaType = response.Content.Headers.ContentType?.MediaType;
                    var isJson = mediaType is not null
                        && (mediaType.EndsWith("/json", global::System.StringComparison.OrdinalIgnoreCase)
                            || mediaType.EndsWith("+json", global::System.StringComparison.OrdinalIgnoreCase));
                    if (!isJson)
                        return null;
                    try
                    {
                        using var document = global::System.Text.Json.JsonDocument.Parse(body);
                        return document.RootElement.Clone();
                    }
                    catch (global::System.Text.Json.JsonException)
                    {
                        return null;
                    }
                }

            """);
    }

    /// <summary>The reader of a body nobody declares (#241, #267), emitted into each client class that has one.</summary>
    private static void AppendReadUntyped(StringBuilder sb)
    {
        sb.AppendLine("""
                /// <summary>
                /// Reads a body of a type the operation does not declare, by its content type, and disposes
                /// the response unless it hands it out as a file:
                /// <list type="bullet">
                ///   <item>no body (204, 205, 304, or a length of 0 without a text or JSON type): null;</item>
                ///   <item>an event stream (text/event-stream): null, not read, since it may never end;</item>
                ///   <item>JSON: a JsonElement, the JSON null included; an empty body is null. JSON that does
                ///   not parse throws a JsonException, as for a declared success body; where lenient (an
                ///   error arm) it is null;</item>
                ///   <item>text (text/*): a string, decoded with the charset the content type names;</item>
                ///   <item>anything else, a response without a content type included: a FileResponse, which
                ///   owns the response; without a length only when a first byte arrives, and nothing more
                ///   is read before it is handed out.</item>
                /// </list>
                /// The token cancels reading the body as well.
                /// </summary>
                private static async global::System.Threading.Tasks.Task<object?> ReadUntypedAsync(global::System.Net.Http.HttpResponseMessage response, bool lenient, global::System.Threading.CancellationToken ct)
                {
                    var content = response.Content;
                    var mediaType = content?.Headers.ContentType?.MediaType;
                    var status = (int)response.StatusCode;
                    if (content is null || status == 204 || status == 205 || status == 304
                        || string.Equals(mediaType, "text/event-stream", global::System.StringComparison.OrdinalIgnoreCase))
                    {
                        response.Dispose();
                        return null;
                    }
                    var isJson = mediaType is not null
                        && (mediaType.EndsWith("/json", global::System.StringComparison.OrdinalIgnoreCase)
                            || mediaType.EndsWith("+json", global::System.StringComparison.OrdinalIgnoreCase));
                    if (isJson || (mediaType is not null && mediaType.StartsWith("text/", global::System.StringComparison.OrdinalIgnoreCase)))
                    {
                        string text;
                        using (response)
                            text = await ReadTextAsync(response, ct).ConfigureAwait(false);
                        if (!isJson)
                            return text;
                        if (text.Length == 0)
                            return null;
                        try
                        {
                            using var document = global::System.Text.Json.JsonDocument.Parse(text);
                            return document.RootElement.Clone();
                        }
                        catch (global::System.Text.Json.JsonException) when (lenient)
                        {
                            return null;
                        }
                    }
                    if (content.Headers.ContentLength == 0)
                    {
                        response.Dispose();
                        return null;
                    }
                    return await FileResponse.ReadNonEmptyAsync(response, ct).ConfigureAwait(false);
                }

            """);
    }

    /// <summary>
    /// The reader of a body's text for an operation sent with <c>ResponseHeadersRead</c> (#267):
    /// <c>HttpClient.Timeout</c> ends with the headers, so the token has to end the read.
    /// </summary>
    private static void AppendReadText(StringBuilder sb)
    {
        sb.AppendLine("""
                /// <summary>
                /// The body as text, for a response whose headers alone were awaited. The token cancels the
                /// read: with an overload that takes it where there is one, else by disposing the response.
                /// An event stream is not read, since it may never end: its text is empty.
                /// </summary>
                private static async global::System.Threading.Tasks.Task<string> ReadTextAsync(global::System.Net.Http.HttpResponseMessage response, global::System.Threading.CancellationToken ct)
                {
                    if (string.Equals(response.Content.Headers.ContentType?.MediaType, "text/event-stream", global::System.StringComparison.OrdinalIgnoreCase))
                    {
                        response.Dispose();
                        return "";
                    }
            #if NET5_0_OR_GREATER
                    return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            #else
                    using (ct.Register(response.Dispose))
                    {
                        try
                        {
                            return await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        }
                        catch (global::System.Exception) when (ct.IsCancellationRequested)
                        {
                            throw new global::System.OperationCanceledException(ct);
                        }
                    }
            #endif
                }

            """);
    }

    private static void AppendMethodBody(
        StringBuilder sb, RestResource resource, RestOperation op, Model model, TypeNameResolver typeNames, ISet<string> pathChecks, string rootNamespace)
    {
        // The implementation carries [Obsolete] too, so call sites typed as the
        // concrete client class (not just the interface) also get CS0618/CS0619.
        ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
        sb.Append("    public async ").Append(BuildReturnType(op, resource)).Append(' ').Append(MethodName(op)).Append('(');
        sb.Append(BuildParameterList(op, typeNames, resource));
        sb.AppendLine(")");
        sb.AppendLine("    {");

        // Every name the method declares itself comes from here, so that it steps aside for an
        // action parameter of the same name (#159).
        var names = new RestMethodNames(op, ClassName(resource));
        var (http, json, ct) = (names.Http, names.Json, names.CancellationToken);
        var (url, request, response, content) = (names.Url, names.Request, names.Response, names.Content);

        var formObjects = op.Parameters.Where(p => p is { MembersInForm: true, QueryMembers: not null }).ToList();

        // The path and the query, as the operation's …Url method hands them out (#272).
        sb.AppendLine($"        var {url} = this.{TargetCall(op)};");

        // A file is streamed: the response is handed over once its headers are in (ADR 0026), and
        // so is a body nobody declares, which may be one (#267). A success without a body is not
        // read at all: it may be a stream that never ends (#268).
        var handsOut = HandsOutResponse(op);
        var headersRead = handsOut;
        var completion = headersRead ? ", global::System.Net.Http.HttpCompletionOption.ResponseHeadersRead" : "";
        // The header parameters (#240) are set on the request once it exists, before it is sent.
        var headerParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Header).ToList();
        var headers = new StringBuilder();
        foreach (var h in headerParams)
            AppendHeader(headers, names, h, model, pathChecks);
        var send = $"{headers}        if (this._requests is not null)\n            await this._requests.PrepareAsync({request}, {ct}).ConfigureAwait(false);\n"
            // The response is disposed on every path, unless the method hands it out (#267).
            + $"        {(handsOut ? "" : "using ")}var {response} = await {http}.SendAsync({request}{completion}, {ct}).ConfigureAwait(false);";
        switch (op.Method)
        {
            // A body that is left out or null is no content, and then there is no content type (#337).
            case var _ when op.Body is { IsOptional: true }:
                sb.AppendLine($"        global::System.Net.Http.ByteArrayContent? {content} = null;");
                sb.AppendLine($"        if ({names.Body} is not null)");
                sb.AppendLine("        {");
                sb.AppendLine($"            {content} = new global::System.Net.Http.ByteArrayContent(global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes({names.Body}, {json}));");
                sb.AppendLine($"            {content}.Headers.ContentType = new global::System.Net.Http.Headers.MediaTypeHeaderValue(\"application/json\");");
                sb.AppendLine("        }");
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url}) {{ Content = {content} }};");
                sb.AppendLine(send);
                break;
            // A JSON body on a method that usually has none (#172): the action reads it all the
            // same, so it is sent. HttpClient's GetAsync and DeleteAsync take no content.
            case RestMethod.Get or RestMethod.Delete or RestMethod.Head or RestMethod.Options when op.Body is not null:
                sb.AppendLine($"        var {content} = new global::System.Net.Http.ByteArrayContent(global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes({names.Body}, {json}));");
                sb.AppendLine($"        {content}.Headers.ContentType = new global::System.Net.Http.Headers.MediaTypeHeaderValue(\"application/json\");");
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url}) {{ Content = {content} }};");
                sb.AppendLine(send);
                break;
            // Every request is a message of its own, which the façade prepares before it is sent
            // (#89): GetAsync and DeleteAsync would leave no place for the token.
            case RestMethod.Delete:
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage(global::System.Net.Http.HttpMethod.Delete, {url});");
                sb.AppendLine(send);
                break;
            case RestMethod.Post or RestMethod.Put or RestMethod.Patch when op.Form is not null:
                AppendFormContent(sb, names, op.Form, model);
                // The members of an object next to the form's own fields: one form.
                foreach (var p in formObjects)
                    AppendQueryMembers(sb, "        ", names, CSharpIdentifier.Escape(p.Name), p.Type, p.QueryMembers!, model, content);
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url}) {{ Content = {content} }};");
                // A form whose fields may all be left out (#262): ASP.NET Core refuses a multipart
                // body without a part and reads an empty urlencoded one.
                // An object may add no part either: its members may all be null (#294).
                if (!op.Form.IsRaw && !op.Form.Fields.Any(f => IsMandatory(f) && f.Type is not (ArrayTypeRef or ListTypeRef) && f.Members is null))
                {
                    sb.AppendLine($"        if (!global::System.Linq.Enumerable.Any({content}))");
                    sb.AppendLine($"            {request}.Content = new global::System.Net.Http.FormUrlEncodedContent(global::System.Array.Empty<global::System.Collections.Generic.KeyValuePair<string, string>>());");
                }
                sb.AppendLine(send);
                break;
            case RestMethod.Post or RestMethod.Put or RestMethod.Patch when formObjects.Count > 0:
                // An object's members as form fields, under the keys of a query object (#230).
                // A form without a part is no body: ASP.NET Core refuses an empty multipart form.
                sb.AppendLine($"        var {content} = new global::System.Net.Http.MultipartFormDataContent();");
                foreach (var p in formObjects)
                    AppendQueryMembers(sb, "        ", names, CSharpIdentifier.Escape(p.Name), p.Type, p.QueryMembers!, model, content);
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url});");
                sb.AppendLine($"        if (global::System.Linq.Enumerable.Any({content})) {request}.Content = {content};");
                sb.AppendLine(send);
                break;
            case RestMethod.Post:
            case RestMethod.Put:
            case RestMethod.Patch:
                var bytes = op.Body is not null
                    ? $"global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes({names.Body}, {json})"
                    : "global::System.Array.Empty<byte>()";
                sb.AppendLine($"        var {content} = new global::System.Net.Http.ByteArrayContent({bytes});");
                sb.AppendLine($"        {content}.Headers.ContentType = new global::System.Net.Http.Headers.MediaTypeHeaderValue(\"application/json\");");
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url}) {{ Content = {content} }};");
                sb.AppendLine(send);
                break;
            case RestMethod.Get:
            case RestMethod.Head:
            case RestMethod.Options:
                sb.AppendLine($"        var {request} = new global::System.Net.Http.HttpRequestMessage({BuildHttpMethodExpression(op.Method)}, {url});");
                sb.AppendLine(send);
                break;
        }

        // The local for the response text is named __body, so it never collides with a
        // request-body parameter named `body` (CS0136/CS0841).
        var text = names.ResponseText;
        // Every method returns its result and throws for no status (ADR 0040, addendum of #297).
        // Each arm notes the response it was read from, for the exception of EnsureSuccess().
        var unionName = BuildUnionTypeName(resource, op);
        string Received(string arm) => $"global::{rootNamespace}.ApiResult.Received({arm}, {response}, null)";
        string Is(RestResponse resp) => resp.TakesAnySuccessStatus ? AnySuccess(op, resp, response) : $"(int){response}.StatusCode == {resp.StatusCode}";
        string Arm(RestResponse resp) => $"{unionName}.{StatusCodeToCaseName(resp.StatusCode)}";
        // A file arm takes the response before anything reads the body as text (ADR 0026).
        foreach (var resp in op.Responses.Where(IsBinary))
            sb.AppendLine($"        if ({Is(resp)}) return {Received($"new {Arm(resp)}(await FileResponse.ReadAsync({response}).ConfigureAwait(false))")};");
        // A body nobody declares (#241, #267), read by its content type: the reader disposes
        // the response unless it hands it out as a file.
        foreach (var resp in op.Responses.Where(r => HandsOutUntyped(r, op)))
        {
            var lenient = IsLenientErrorArm(resp) ? "true" : "false";
            sb.AppendLine($"        if ({Is(resp)}) return {Received($"new {Arm(resp)}(await ReadUntypedAsync({response}, lenient: {lenient}, {ct}).ConfigureAwait(false))")};");
        }
        // Every other path disposes the response.
        if (handsOut)
            sb.AppendLine($"        using var {names.Owned} = {response};");
        // A success arm without a body reads none (#267, #268); neither does a 204 that is the null of an arm (#246).
        foreach (var resp in op.Responses.Where(r => IsSuccess(r) && !IsBinary(r) && IsBodyless(r, op)))
            sb.AppendLine($"        if ({Is(resp)}) return {Received($"new {Arm(resp)}{(resp.BodyTypes.Count == 0 ? "()" : "(null)")}")};");
        // A case of forms (#269) has every member null for it.
        foreach (var resp in op.Responses.Where(r => AnswersNullWith204(r, op)))
            sb.AppendLine($"        if ((int){response}.StatusCode == 204) return {Received($"new {Arm(resp)}({(FormsOf(resp) is null ? "null" : "")})")};");
        // A success body that has to be there is read from the stream, as before #297: the text
        // is not kept in memory. Only an error arm needs the text, for its exception.
        foreach (var resp in op.Responses.Where(ReadsFromStream))
        {
            var type = BodyTypeExpression(resp, typeNames) + (IsValueTypeBody(resp, model) ? "?" : "");
            sb.AppendLine($"        if ({Is(resp)})");
            sb.AppendLine("        {");
            // No body where the operation declares one (#246): say what arrived, where the
            // deserializer would only say that it found no JSON.
            sb.AppendLine($"            if ({response}.Content.Headers.ContentLength == 0)");
            sb.AppendLine($"                throw new global::System.Text.Json.JsonException($\"The response has status {{(int){response}.StatusCode}} and no body, where the operation declares one.\");");
            sb.AppendLine($"            var {names.Stream} = await {response}.Content.ReadAsStreamAsync().ConfigureAwait(false);");
            sb.AppendLine($"            var {names.Value} = await global::System.Text.Json.JsonSerializer.DeserializeAsync<{type}>({names.Stream}, {json}, {ct}).ConfigureAwait(false)");
            sb.AppendLine("                ?? throw new global::System.InvalidOperationException(\"" + NullBodyMessage + "\");");
            sb.AppendLine($"            return {Received($"new {Arm(resp)}({names.Value})")};");
            sb.AppendLine("        }");
        }
        // After ResponseHeadersRead the token has to end the read (#267). An error arm without a
        // body reads the text as well, for the exception.
        sb.AppendLine(headersRead
            ? $"        var {text} = await ReadTextAsync({response}, {ct}).ConfigureAwait(false);"
            : $"        var {text} = await {response}.Content.ReadAsStringAsync().ConfigureAwait(false);");
        sb.AppendLine($"        return global::{rootNamespace}.ApiResult.Received<{unionName}>((int){response}.StatusCode switch");
        sb.AppendLine("        {");
        // Every 2xx of an action that says nothing about its success comes after the declared statuses (ADR 0040, 7).
        foreach (var resp in op.Responses.Where(r => !IsBinary(r) && !HandsOutUntyped(r, op) && !(IsSuccess(r) && IsBodyless(r, op)) && !ReadsFromStream(r)).OrderBy(r => r.TakesAnySuccessStatus))
        {
            var label = resp.TakesAnySuccessStatus ? ">= 200 and < 300" : resp.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (IsBodyless(resp, op))
            {
                sb.AppendLine($"            {label} => new {Arm(resp)}{(resp.BodyTypes.Count == 0 ? "()" : "(null)")},");
                continue;
            }
            if (FormsOf(resp) is not null)
            {
                sb.AppendLine($"            {label} => {FormReaderName(op, resp)}({response}, {text}, {json}),");
                continue;
            }
            sb.Append("            ").Append(label).Append(" => new ").Append(Arm(resp)).Append('(');
            if (IsLenientErrorArm(resp) && HasStringBody(resp))
            {
                // A string of an error arm is the text or a JSON string, as the content type says (#232).
                sb.Append($"TryReadString({response}, {text}, {json})");
            }
            else if (IsLenientErrorArm(resp) && HasTextAmongBodies(resp))
            {
                // Several bodies, one of them a string (#261): the JSON where the response is
                // JSON, else its text, as a JSON string.
                sb.Append($"ReadUnexpectedJson({response}, {text}) ?? ({text}.Length == 0 ? null : (global::System.Text.Json.JsonElement?)"
                    + $"global::System.Text.Json.JsonSerializer.Deserialize<global::System.Text.Json.JsonElement>(global::System.Text.Json.JsonSerializer.Serialize({text})))");
            }
            else if (IsLenientErrorArm(resp))
            {
                // An error arm (ADR 0027) has a value only when the response carries the declared JSON (#154).
                sb.Append("TryReadJson<").Append(BodyTypeExpression(resp, typeNames)).Append(IsValueTypeBody(resp, model) ? "?" : "")
                  .Append($">({response}, {text}, {json})");
            }
            else if (resp.BodyTypes.Count > 0)
            {
                sb.Append(SuccessValue(resp, model, typeNames, response, text, json));
            }
            sb.AppendLine("),");
        }
        // The catch-all case: the text, and the parsed JSON when the response is JSON (#195).
        sb.AppendLine($"            _ => new {unionName}.Unexpected((int){response}.StatusCode, {text}) {{ Json = ReadUnexpectedJson({response}, {text}) }},");
        sb.AppendLine($"        }}, {response}, {text});");

        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>The operation's .NET method name without <c>Async</c>: what its <c>…Url</c> and <c>…Target</c> methods start with (#272).</summary>
    private static string BaseName(RestOperation op)
    {
        var name = MethodName(op);
        return name.EndsWith("Async", StringComparison.Ordinal) ? name[..^"Async".Length] : name;
    }

    /// <summary>The public method that gives an operation's URL (#272): <c>ExportAsync</c> has <c>ExportUrl</c>.</summary>
    private static string UrlMethodName(RestOperation op) => BaseName(op) + "Url";

    /// <summary>
    /// The private method that builds an operation's path and query (#272). Its name ends with
    /// <c>Target</c>, the REST methods' with <c>Async</c> and the URL methods' with <c>Url</c>, so
    /// none of them can have another's name.
    /// </summary>
    private static string TargetMethodName(RestOperation op) => BaseName(op) + "Target";

    /// <summary>The call of the operation's target method with the parameters that form the URL.</summary>
    private static string TargetCall(RestOperation op)
        => TargetMethodName(op) + "(" + string.Join(", ", UrlParameters(op).Select(p => CSharpIdentifier.Escape(p.Name))) + ")";

    /// <summary>
    /// The parameters that form the URL (#272): the route values and the query parameters and
    /// query objects, in the order the <c>…Async</c> method has them. An object whose members
    /// go into a form (#230) is none of them.
    /// </summary>
    private static IEnumerable<RestParameter> UrlParameters(RestOperation op)
    {
        static bool InQuery(RestParameter p) => p.Location == RestParameterLocation.Query && !p.MembersInForm;
        return op.Parameters.Where(p => p.Location == RestParameterLocation.Path && p.IsRequired)
            .Concat(op.Parameters.Where(p => InQuery(p) && p.IsRequired))
            .Concat(op.Parameters.Where(p => p.Location == RestParameterLocation.Path && !p.IsRequired))
            .Concat(op.Parameters.Where(p => InQuery(p) && !p.IsRequired));
    }

    /// <summary>The parameter list of an operation's <c>…Url</c> and <c>…Target</c> methods, declared as the <c>…Async</c> method declares them.</summary>
    private static string BuildUrlParameterList(RestOperation op, TypeNameResolver typeNames)
        => string.Join(", ", UrlParameters(op).Select(p => BuildParameterDecl(p, typeNames)));

    /// <summary>What a streaming operation's <c>…Url</c> method says about itself (#272).</summary>
    private const string StreamingNote = "The operation streams its response, which the client cannot read, so it has this method only: read the stream with HttpClient and SseParser (System.Net.ServerSentEvents) on this URL.";

    /// <summary>The doc of an operation's <c>…Url</c> method in the interface (#272).</summary>
    private static void AppendUrlDoc(StringBuilder sb, RestOperation op)
    {
        if (op.IsStreaming)
            DocComment.Append(sb, (string.IsNullOrWhiteSpace(op.XmlDoc) ? "" : op.XmlDoc.TrimEnd() + "\n") + StreamingNote, indent: "    ");
        else
            sb.Append("    /// <summary>The URL that <see cref=\"").Append(MethodName(op)).AppendLine("\"/> requests, with the same encoding and checks. Nothing is sent.</summary>");
        sb.AppendLine("    /// <returns>Absolute where the client knows its base address, else relative; never with a user name or a password.</returns>");
    }

    /// <summary>The <c>…Url</c> method of an operation in the client class (#272).</summary>
    private static void AppendUrlMethod(StringBuilder sb, RestOperation op, TypeNameResolver typeNames, string rootNamespace)
    {
        ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
        sb.Append("    public global::System.Uri ").Append(UrlMethodName(op)).Append('(').Append(BuildUrlParameterList(op, typeNames)).AppendLine(")");
        sb.Append("        => global::").Append(rootNamespace).Append(".Rest.RestRequests.Url(this._http, this._requests, this.").Append(TargetCall(op)).AppendLine(");");
        sb.AppendLine();
    }

    /// <summary>
    /// The method that builds an operation's path and query (#272), which its <c>…Async</c>
    /// method sends and its <c>…Url</c> method hands out, so the two cannot differ: the same
    /// encoding, and the same exceptions for what can be no route value or query.
    /// </summary>
    private static void AppendTarget(StringBuilder sb, RestResource resource, RestOperation op, Model model, TypeNameResolver typeNames, ISet<string> pathChecks)
    {
        var names = new RestMethodNames(op, ClassName(resource));
        var pathParams = op.Parameters.Where(p => IsPathValue(p)).ToList();
        // An object whose members go into a form (#230) is no part of the query.
        var queryParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Query && !p.MembersInForm).ToList();

        sb.Append("    private string ").Append(TargetMethodName(op)).Append('(').Append(BuildUrlParameterList(op, typeNames)).AppendLine(")");
        sb.AppendLine("    {");
        AppendPath(sb, names, Combine(resource.RoutePrefix, op.Path), pathParams, model, pathChecks);
        if (queryParams.Count > 0)
        {
            sb.AppendLine($"        var {names.Query} = new global::System.Collections.Generic.List<string>();");
            foreach (var q in queryParams)
                AppendQueryPairs(sb, names, q, model);
            sb.AppendLine($"        return {names.Query}.Count > 0 ? {names.Path} + \"?\" + string.Join(\"&\", {names.Query}) : {names.Path};");
        }
        else
        {
            sb.AppendLine($"        return {names.Path};");
        }
        sb.AppendLine("    }");
        sb.AppendLine();
    }

    /// <summary>
    /// Emits <c>var path = …;</c>, with one local per placeholder that has a path parameter. The
    /// locals keep the <c>global::</c> qualifier out of the <c>$"..."</c> holes, where it is
    /// invalid when targeting netstandard2.0 (even with LangVersion=12).
    /// <list type="bullet">
    ///   <item>A catch-all value is the rest of the path: each segment is escaped and the "/"
    ///   between them stay (#153).</item>
    ///   <item>A segment the route matches without is left out, with the "/" before it, when the
    ///   caller passes no value (#153). That is only possible at the end of the path, so it is
    ///   left out only when every later segment is left out too (ADR 0030).</item>
    /// </list>
    /// A placeholder without a path parameter stays as written.
    /// </summary>
    private static void AppendPath(
        StringBuilder sb, RestMethodNames names, string fullPath, IReadOnlyList<RestParameter> pathParams, Model model, ISet<string> pathChecks)
    {
        var parts = RouteTemplate.Parse(fullPath);
        RestParameter? ParameterOf(RoutePart part) => pathParams.FirstOrDefault(x => RouteTemplate.Names(part, PlaceholderOf(x)));
        var slots = RouteTemplate.Slots(parts, part => ParameterOf(part) is not null, part => MayHaveNoValue(part, ParameterOf(part)!));

        var path = new StringBuilder();
        // The same without a hole, where the path is a plain literal whose braces are not doubled.
        var plain = new StringBuilder();
        var interpolated = false;
        for (var i = 0; i < parts.Count; i++)
        {
            if (slots[i] is not { } slot)
            {
                path.Append(EscapeForInterpolatedStringLiteral(parts[i].Text));
                plain.Append(parts[i].Text);
                continue;
            }

            // A placeholder nothing fills that the route matches without is never sent, and
            // neither is the "/" or the "." before it (#177).
            if (slot.IsLeftOutAlways)
            {
                if (path.Length > 0 && path[^1] == slot.Separator[0])
                {
                    path.Length--;
                    plain.Length--;
                }
                continue;
            }

            var p = ParameterOf(slot.Part)!;
            var value = BuildSegmentExpression(names, slot, p, model, pathChecks);
            if (slot.CanBeLeftOut)
            {
                // What is left out with the value: the "/" before a segment, or the "." before a
                // placeholder that ends its segment behind a dot (#177).
                var separated = path.Length > 0 && path[^1] == slot.Separator[0];
                if (separated)
                    path.Length--;
                // A value for a later segment needs one here; then the expression refuses null.
                var noValue = string.Join(" && ", slot.Later.Select(later => ParameterOf(later)!).Prepend(p).Select(HasNoValue));
                value = $"{noValue} ? string.Empty : {(separated ? $"\"{slot.Separator}\" + " : "")}{value}";
            }

            var segment = names.Segment(p);
            sb.Append("        var ").Append(segment).Append(" = ").Append(value).AppendLine(";");
            path.Append('{').Append(segment).Append('}');
            interpolated = true;
        }

        // Without a hole the path is a plain literal, so its braces are not doubled.
        sb.Append("        var ").Append(names.Path).Append(" = ");
        if (interpolated)
            sb.Append("$\"").Append(path).Append('"');
        else
            sb.Append('"').Append(EscapeForStringLiteral(plain.ToString())).Append('"');
        sb.AppendLine(";");
    }

    /// <summary>
    /// True for an optional, default-valued or catch-all placeholder whose parameter admits
    /// null: the caller may pass no value for it. Whether the segment can be left out then
    /// depends on where it stands (<see cref="RouteSlot.CanBeLeftOut"/>).
    /// </summary>
    private static bool MayHaveNoValue(RoutePart part, RestParameter p)
        => (part.IsOptional || part.HasDefault || part.IsCatchAll) && (p.IsNullable || !p.IsRequired);

    /// <summary>The test for "no value": null, and for a string the empty string too.</summary>
    private static string HasNoValue(RestParameter p)
    {
        var parameter = CSharpIdentifier.Escape(p.Name);
        return p.Type is PrimitiveRef { Kind: PrimitiveKind.String } ? $"string.IsNullOrEmpty({parameter})" : $"{parameter} is null";
    }

    /// <summary>
    /// The escaped segment for a path parameter: its text (ADR 0029), checked where it could be
    /// a value that is never a route value (ADR 0030). For a segment that can be left out, the
    /// expression is for the case that it is not. Each check it calls is added to
    /// <paramref name="pathChecks"/>, for the class to declare.
    /// </summary>
    private static string BuildSegmentExpression(RestMethodNames names, RouteSlot slot, RestParameter p, Model model, ISet<string> pathChecks)
    {
        const string Escape = "global::System.Uri.EscapeDataString";
        var parameter = CSharpIdentifier.Escape(p.Name);
        // Typed T? in the signature: nullable, or optional and therefore defaulting to null.
        var nullable = p.IsNullable || !p.IsRequired;
        var unwrapped = nullable ? UrlValue.Unwrap(parameter, p.Type, model) : parameter;
        // A member name does not match a placeholder whose constraints only the enum's numbers
        // pass ({status:int}), so there an enum is written by its number (#163). A constraint no
        // number passes ({status:alpha}) takes the name. Everywhere else the value is written as
        // in a query: by its name, or by its number where two names differ only in case (#311).
        var form = p.Type is NamedTypeRef named && UrlValue.EnumMembers(named, model) is { } members
            ? RouteConstraints.EnumForm(slot.Part, members)
            : RouteValueForm.Either;
        var text = form switch
        {
            RouteValueForm.Number => UrlValue.EnumNumber(unwrapped),
            RouteValueForm.Name => UrlValue.EnumName(unwrapped),
            _ => UrlValue.Text(unwrapped, p.Type, model),
        };
        var name = "\"" + p.Name + "\"";

        if (slot.Part.IsCatchAll)
        {
            // The rest of the path: its "/" stay and each segment is escaped (#153).
            var rest = text;
            if (UrlValue.CanBeAnyText(p.Type, model))
            {
                pathChecks.Add(RestMethodNames.PathRestMethod);
                rest = $"{names.PathRest}({text}, {name}{(slot.StartsPath ? ", startsPath: true" : "")})";
            }
            return $"string.Join(\"/\", global::System.Linq.Enumerable.Select({rest}.Split('/'), {names.SegmentPart} => {Escape}({names.SegmentPart})))";
        }

        // Alone in its segment a value could be a dot segment. Next to other text it cannot,
        // and only must not be empty.
        var (method, check) = slot.CanBeDotSegment
            ? (RestMethodNames.PathSegmentMethod, names.PathSegment)
            : (RestMethodNames.PathPartMethod, names.PathPart);

        // Null where the route needs a value, although the signature admits it: the segment
        // cannot be left out, or only together with later ones. Null is refused like an empty value.
        if (nullable && !(slot.CanBeLeftOut && slot.Later.Count == 0))
        {
            pathChecks.Add(method);
            var orNull = text == parameter ? parameter : $"{parameter} is null ? null : {text}";
            return $"{Escape}({check}({orNull}, {name}))";
        }

        if (!UrlValue.CanBeAnyText(p.Type, model))
            return $"{Escape}({text})";

        pathChecks.Add(method);
        return $"{Escape}({check}({text}, {name}))";
    }

    /// <summary>
    /// The checks on path values (ADR 0030) a client class calls, as private members of it: a
    /// type of their own could have the name of a contract.
    /// </summary>
    private static void AppendPathChecks(StringBuilder sb, ISet<string> pathChecks)
    {
        if (pathChecks.Contains(RestMethodNames.PathSegmentMethod))
        {
            sb.AppendLine("""
                    /// <summary>
                    /// A path value that is a whole segment. Refuses a value that can never be a route value:
                    /// none at all, and "." or "..", which a URL resolves as "this level" and "one level up"
                    /// instead of sending them, so that the request would reach another route.
                    /// </summary>
                    private static string PathSegment(string? text, string parameterName)
                    {
                        if (string.IsNullOrEmpty(text))
                            throw new global::System.ArgumentException("A path value must not be empty.", parameterName);
                        if (text == "." || text == "..")
                            throw new global::System.ArgumentException("A path value must not be \"" + text + "\": a URL resolves it instead of sending it.", parameterName);
                        return text!;
                    }

                """);
        }

        if (pathChecks.Contains(RestMethodNames.PathPartMethod))
        {
            sb.AppendLine("""
                    /// <summary>
                    /// A path value that is part of a segment. It must not be empty; with the text around it
                    /// it is never "." or "..".
                    /// </summary>
                    private static string PathPart(string? text, string parameterName)
                    {
                        if (string.IsNullOrEmpty(text))
                            throw new global::System.ArgumentException("A path value must not be empty.", parameterName);
                        return text!;
                    }

                """);
        }

        if (pathChecks.Contains(RestMethodNames.PathRestMethod))
        {
            sb.AppendLine("""
                    /// <summary>
                    /// A catch-all value, which is the rest of the path. It may be empty, but none of its
                    /// segments may be "." or "..". Where it starts the path it must not start with "/"
                    /// either: that would name another root, or another host.
                    /// </summary>
                    private static string PathRest(string? text, string parameterName, bool startsPath = false)
                    {
                        if (text is null)
                            throw new global::System.ArgumentNullException(parameterName);
                        if (startsPath && text.StartsWith("/", global::System.StringComparison.Ordinal))
                            throw new global::System.ArgumentException("A path value that starts the path must not start with \"/\".", parameterName);
                        foreach (var segment in text.Split('/'))
                        {
                            if (segment == "." || segment == "..")
                                throw new global::System.ArgumentException("A path value must not contain the segment \"" + segment + "\": a URL resolves it instead of sending it.", parameterName);
                        }
                        return text;
                    }

                """);
        }
    }

    /// <summary>
    /// Adds a query parameter's <c>name=value</c> pair, or one pair per element for a collection.
    /// A parameter that is null adds nothing.
    /// </summary>
    private static void AppendQueryPairs(StringBuilder sb, RestMethodNames names, RestParameter q, Model model)
    {
        var parameter = CSharpIdentifier.Escape(q.Name);
        if (q.QueryMembers is { } members)
        {
            // A query object (ADR 0031) adds one pair per member that is not null. The object
            // itself is checked whatever the signature says: nothing keeps a caller from passing null.
            AppendQueryMembers(sb, "        ", names, parameter, q.Type, members, model);
            return;
        }

        if (q.Type is MapTypeRef map)
        {
            // A dictionary (#290). Without its key model binding fills it with the other keys of
            // the query, so a parameter is sent empty where it is null.
            AppendDictionary(sb, "        ", names, q.BinderName ?? q.Name, parameter, map, model,
                q.IsRefusedWithoutKey ? DictionaryMissing.Refuse : DictionaryMissing.Empty, q.Name.TrimStart('@'));
            return;
        }

        // Typed T? in the signature: nullable, or optional and therefore defaulting to null.
        AppendQueryValue(sb, "        ", names, q.BinderName is { } key ? global::System.Uri.EscapeDataString(key) : q.Name, parameter, q.Type, canBeNull: q.IsNullable || !q.IsRequired, model,
            refuseEmpty: q.IsRefusedWithoutKey ? (q.BinderName ?? q.Name, q.Name.TrimStart('@')) : null);
    }

    /// <summary>
    /// Adds the pairs of a query object's members (ADR 0031), inside a check that the object is
    /// there: each value under its own key, a nested object member by member.
    /// </summary>
    /// <remarks>With <c>form</c>, the members are added to that form content as fields (#230), not to the query.</remarks>
    private static void AppendQueryMembers(
        StringBuilder sb, string indent, RestMethodNames names, string holder, TypeRef owner, IReadOnlyList<RestQueryMember> members, Model model,
        string? form = null, string? parameter = null)
    {
        // The parameter an ArgumentException names: the one the object is passed in.
        parameter ??= holder;
        sb.AppendLine($"{indent}if ({holder} is not null)");
        sb.AppendLine($"{indent}{{");
        foreach (var member in members)
        {
            // A member names its field by the C# name; the record may have it under a client name
            // (#56), and as the property of a base (#485).
            var property = RecordMembers.For(model).Property(owner, member.Field)?.Field;
            var value = holder + "." + (property is null ? CSharpIdentifier.Escape(member.Field) : FieldNames.Of(property));
            if (member.Members is { } nested)
            {
                AppendQueryMembers(sb, indent + "    ", names, value, member.Type, nested, model, form, parameter);
                continue;
            }

            if (member.Type is MapTypeRef map)
            {
                // A dictionary (#290); a member that is null adds nothing.
                AppendDictionary(sb, indent + "    ", names, member.Key, value, map, model, DictionaryMissing.Skip, parameter.TrimStart('@'), form);
                continue;
            }

            // A reference is checked even where the record does not admit null: a null member is left out.
            // Whether a value has a Value is what the record says: one record stands for every use of
            // the type, and another use may demand the member. Only a T? depends on the use (#477).
            var nullable = property is null or { Type: TypeParameterRef } ? member.IsNullable : property.IsNullable;
            var canBeNull = nullable || !UrlValue.IsValueType(member.Type, model);
            AppendQueryValue(
                sb, indent + "    ", names, global::System.Uri.EscapeDataString(member.Key), value, member.Type, canBeNull, model,
                form is null ? null : (form, member.Key),
                MustNotBeEmpty(member) ? (member.Key, parameter.TrimStart('@')) : null);
        }
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// Adds the <c>key=value</c> pair of one value, or one pair per element for a collection.
    /// A value that is null adds nothing.
    /// </summary>
    /// <remarks>
    /// With <c>formField</c>, the value is added to that form content as the field of that key
    /// (#230), not to the query. The text is the same: model binding reads both alike.
    /// </remarks>
    private static void AppendQueryValue(
        StringBuilder sb, string indent, RestMethodNames names, string key, string value, TypeRef type, bool canBeNull, Model model,
        (string Content, string Key)? formField = null, (string Name, string Parameter)? refuseEmpty = null)
    {
        const string Escape = "global::System.Uri.EscapeDataString";
        if (canBeNull)
        {
            sb.AppendLine($"{indent}if ({value} is not null)");
            indent += "    ";
        }

        string Add(string text) => formField is var (form, field)
            ? $"{form}.Add(new global::System.Net.Http.StringContent({text}), {CSharpLiteral.String(field)});"
            : $"{names.Query}.Add(\"{key}=\" + {Escape}({text}));";
        var (element, elementNullable) = type switch
        {
            ListTypeRef list => (list.Element, list.ElementNullable),
            ArrayTypeRef array => (array.Element, array.ElementNullable),
            _ => (null, false),
        };
        // A form writes an enum by number, as for its own fields (FormValues): one rule for every
        // enum value of a form, which binding reads by name and by number alike (#294).
        bool ByNumber(TypeRef t) => formField is not null && t is NamedTypeRef named && UrlValue.IsEnum(named, model);
        if (element is null)
        {
            var unwrapped = canBeNull ? UrlValue.Unwrap(value, type, model) : value;
            sb.AppendLine($"{indent}{Add(ByNumber(type) ? UrlValue.EnumNumber(unwrapped) : UrlValue.ValueText(unwrapped, type, model))}");
            return;
        }

        // One repeated key=value pair per element (?k=a&k=b): ASP.NET Core's collection binding
        // expects repeated keys and does not split comma-joined values. An empty collection
        // adds no pair; a null element adds an empty value.
        UrlValue.RequireValue(element, model);
        var text = (ByNumber(element), elementNullable) switch
        {
            (true, true) => $"{names.Item} is null ? string.Empty : {UrlValue.EnumNumber(names.Item + ".Value")}",
            (true, false) => UrlValue.EnumNumber(names.Item),
            (false, true) => UrlValue.TextOrEmpty(names.Item, element, model),
            (false, false) => UrlValue.Text(names.Item, element, model),
        };
        if (refuseEmpty is var (name, parameter))
        {
            // A collection the server needs is refused empty before the request (#275).
            var open = canBeNull ? indent[..^4] : indent;
            if (canBeNull)
            {
                sb.AppendLine($"{open}{{");
            }
            sb.AppendLine($"{indent}{RefuseEmpty(value, name, parameter)}");
            sb.AppendLine($"{indent}foreach (var {names.Item} in {value})");
            sb.AppendLine($"{indent}    {Add(text)}");
            if (canBeNull)
                sb.AppendLine($"{open}}}");
            return;
        }
        sb.AppendLine($"{indent}foreach (var {names.Item} in {value})");
        sb.AppendLine($"{indent}    {Add(text)}");
    }

    /// <summary>What a dictionary that is null sends (#290).</summary>
    private enum DictionaryMissing
    {
        /// <summary>Nothing: a member, which the server then leaves at its default.</summary>
        Skip,

        /// <summary>An empty dictionary: a parameter, which model binding would otherwise fill with the other keys.</summary>
        Empty,

        /// <summary>An ArgumentException, as for an empty one: the server refuses the request without an entry.</summary>
        Refuse,
    }

    /// <summary>
    /// Adds a dictionary as model binding reads it (#290, <c>DictionaryBindingTests</c>): one
    /// indexed pair per entry, <c>key[0].Key=…&amp;key[0].Value=…</c>, which carries any key; a
    /// value that is a collection repeats <c>key[0].Value</c>. An empty dictionary is <c>key=</c>,
    /// which model binding reads as an empty one.
    /// </summary>
    /// <param name="sb">Receives the statements.</param>
    /// <param name="indent">What stands in front of each line.</param>
    /// <param name="names">The names inside the method.</param>
    /// <param name="key">The key of the dictionary, unescaped.</param>
    /// <param name="value">The dictionary, an <c>IReadOnlyDictionary</c> that may be null.</param>
    /// <param name="map">The dictionary's type.</param>
    /// <param name="model">The model, for the text of an enum.</param>
    /// <param name="missing">What a dictionary that is null sends.</param>
    /// <param name="parameter">The parameter an ArgumentException names.</param>
    /// <param name="form">The form content the pairs go into as fields (#230), or null for the query.</param>
    private static void AppendDictionary(
        StringBuilder sb, string indent, RestMethodNames names, string key, string value, MapTypeRef map, Model model,
        DictionaryMissing missing, string parameter, string? form = null)
    {
        const string Escape = "global::System.Uri.EscapeDataString";
        const string Invariant = "global::System.Globalization.CultureInfo.InvariantCulture";
        var (index, entry, item) = (names.Index, names.Entry, names.Item);

        // One pair under a key that is "<key>", or "<key>[<index>]<suffix>".
        string Add(string? suffix, string text)
        {
            if (form is not null)
            {
                var field = suffix is null ? CSharpLiteral.String(key) : $"{CSharpLiteral.String(key + "[")} + {index}.ToString({Invariant}) + {CSharpLiteral.String("]" + suffix)}";
                return $"{form}.Add(new global::System.Net.Http.StringContent({text}), {field});";
            }

            var pair = suffix is null
                ? CSharpLiteral.String(global::System.Uri.EscapeDataString(key) + "=")
                : $"{CSharpLiteral.String(global::System.Uri.EscapeDataString(key + "["))} + {index}.ToString({Invariant}) + {CSharpLiteral.String(global::System.Uri.EscapeDataString("]" + suffix) + "=")}";
            return text == "string.Empty" ? $"{names.Query}.Add({pair});" : $"{names.Query}.Add({pair} + {Escape}({text}));";
        }

        var keyText = UrlValue.ValueText($"{entry}.Key", map.Key, model);
        var inner = indent + "    ";
        switch (missing)
        {
            case DictionaryMissing.Refuse:
                sb.AppendLine($"{indent}if ({value} is null || {value}.Count == 0) throw new global::System.ArgumentException("
                    + CSharpLiteral.String($"The dictionary '{key}' must not be empty: the server refuses a request without an entry.")
                    + $", {CSharpLiteral.String(parameter)});");
                break;
            case DictionaryMissing.Empty:
                sb.AppendLine($"{indent}if ({value} is null || {value}.Count == 0)");
                sb.AppendLine($"{inner}{Add(null, "string.Empty")}");
                sb.AppendLine($"{indent}else");
                break;
            default:
                sb.AppendLine($"{indent}if ({value} is not null && {value}.Count == 0)");
                sb.AppendLine($"{inner}{Add(null, "string.Empty")}");
                sb.AppendLine($"{indent}else if ({value} is not null)");
                break;
        }

        // A block of its own, so that the locals of two dictionaries do not meet.
        var body = inner;
        sb.AppendLine($"{indent}{{");
        sb.AppendLine($"{body}var {index} = 0;");
        sb.AppendLine($"{body}foreach (var {entry} in {value})");
        sb.AppendLine($"{body}{{");
        var line = body + "    ";
        if (UrlValue.CanBeAnyText(map.Key, model))
        {
            // The server fails on an empty key (DictionaryBindingTests), so the client refuses it.
            sb.AppendLine($"{line}var {names.Key} = {keyText};");
            sb.AppendLine($"{line}if ({names.Key}.Length == 0) throw new global::System.ArgumentException("
                + CSharpLiteral.String($"The dictionary '{key}' has an empty key, which the server cannot read.")
                + $", {CSharpLiteral.String(parameter)});");
            keyText = names.Key;
        }
        sb.AppendLine($"{line}{Add(".Key", keyText)}");
        if (FlatValues.ElementOf(map.Value) is { } element)
        {
            // A collection repeats the value's key. An empty one has no representation, and the
            // server refuses the entry (DictionaryBindingTests).
            UrlValue.RequireValue(element, model);
            var each = FlatValues.ElementNullable(map.Value) || !UrlValue.IsValueType(element, model)
                ? UrlValue.TextOrEmpty(item, element, model)
                : UrlValue.Text(item, element, model);
            // The message names the entry: "The collection 'map[<key>]' must not be empty: …".
            sb.AppendLine($"{line}if ({entry}.Value is null || !global::System.Linq.Enumerable.Any({entry}.Value)) throw new global::System.ArgumentException("
                + CSharpLiteral.String($"The collection '{key}[") + $" + {entry}.Key + "
                + CSharpLiteral.String("]' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.")
                + $", {CSharpLiteral.String(parameter)});");
            sb.AppendLine($"{line}foreach (var {item} in {entry}.Value)");
            sb.AppendLine($"{line}    {Add(".Value", each)}");
        }
        else
        {
            // A value that is null is sent empty, which model binding reads as null.
            UrlValue.RequireValue(map.Value, model);
            var text = map.ValueNullable || !UrlValue.IsValueType(map.Value, model)
                ? UrlValue.TextOrEmpty($"{entry}.Value", map.Value, model)
                : UrlValue.Text($"{entry}.Value", map.Value, model);
            sb.AppendLine($"{line}{Add(".Value", text)}");
        }
        sb.AppendLine($"{line}{index}++;");
        sb.AppendLine($"{body}}}");
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// The statement that refuses an empty collection a query or a form has to carry (#275): it
    /// has no representation there, and the server refuses a request without its key.
    /// </summary>
    private static string RefuseEmpty(string value, string name, string parameter, bool orNull = false)
        => $"if ({(orNull ? value + " is null || " : "")}!global::System.Linq.Enumerable.Any({value})) throw new global::System.ArgumentException("
           + CSharpLiteral.String($"The collection '{name}' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.")
           + $", {CSharpLiteral.String(parameter)});";

    /// <summary>
    /// Whether the member is a collection the request has to carry (#275): the server refuses a
    /// request without its key, which is all an empty collection would be in a query or a form.
    /// </summary>
    private static bool MustNotBeEmpty(RestQueryMember member)
        => member is { IsRefusedWithoutKey: true, Type: ListTypeRef or ArrayTypeRef };

    /// <summary>
    /// Sets the header of a header parameter on the request (#240): the value's text as model
    /// binding reads it (ADR 0029), a collection as one comma-separated line. A value that is
    /// null sets nothing, and neither does an empty collection.
    /// </summary>
    private static void AppendHeader(StringBuilder sb, RestMethodNames names, RestParameter h, Model model, ISet<string> helpers)
    {
        const string Indent = "        ";
        var parameter = CSharpIdentifier.Escape(h.Name);
        var header = CSharpLiteral.String(h.BinderName ?? h.Name);
        var name = CSharpLiteral.String(h.Name);
        // Typed T? in the signature: nullable, or optional and therefore defaulting to null.
        var typedNullable = h.IsNullable || !h.IsRequired;
        var (element, elementNullable) = h.Type switch
        {
            ListTypeRef list => (list.Element, list.ElementNullable),
            ArrayTypeRef array => (array.Element, array.ElementNullable),
            _ => (null, false),
        };
        helpers.Add(RestMethodNames.AddHeaderMethod);

        if (element is null)
        {
            // A reference is checked even where the signature does not admit null.
            if (typedNullable || !UrlValue.IsValueType(h.Type, model))
                sb.AppendLine($"{Indent}if ({parameter} is not null)").Append("    ");
            var value = typedNullable ? UrlValue.Unwrap(parameter, h.Type, model) : parameter;
            sb.AppendLine($"{Indent}{names.AddHeader}({names.Request}, {header}, {UrlValue.Text(value, h.Type, model)}, {name});");
            return;
        }

        // One line, its elements separated by commas: what repeated header lines are joined to
        // on the way, and what the binder splits again. An element that is null is left out.
        var (values, item) = (names.HeaderValues, names.Item);
        var text = UrlValue.Text(elementNullable ? UrlValue.Unwrap(item, element, model) : item, element, model);
        if (UrlValue.CanBeAnyText(element, model))
        {
            helpers.Add(RestMethodNames.HeaderElementMethod);
            text = $"{names.HeaderElement}({text}, {name})";
        }
        sb.AppendLine($"{Indent}if ({parameter} is not null)");
        sb.AppendLine($"{Indent}{{");
        sb.AppendLine($"{Indent}    var {values} = new global::System.Collections.Generic.List<string>();");
        sb.AppendLine($"{Indent}    foreach (var {item} in {parameter})");
        if (elementNullable || !UrlValue.IsValueType(element, model))
            sb.AppendLine($"{Indent}        if ({item} is not null)").Append("    ");
        sb.AppendLine($"{Indent}        {values}.Add({text});");
        sb.AppendLine($"{Indent}    if ({values}.Count > 0)");
        sb.AppendLine($"{Indent}        {names.AddHeader}({names.Request}, {header}, string.Join(\", \", {values}), {name});");
        sb.AppendLine($"{Indent}}}");
    }

    /// <summary>The helpers for header parameters (#240) a client class calls, as private members of it.</summary>
    private static void AppendHeaderHelpers(StringBuilder sb, ISet<string> helpers)
    {
        if (helpers.Contains(RestMethodNames.AddHeaderMethod))
        {
            sb.AppendLine("""
                    /// <summary>
                    /// Sets a header of the request from a header parameter. Refuses a value no header
                    /// carries (a line break or another control character, a character outside ASCII) and
                    /// a header that cannot be set on a request, instead of sending the request without it.
                    /// </summary>
                    private static void AddHeader(global::System.Net.Http.HttpRequestMessage request, string name, string value, string parameterName)
                    {
                        foreach (var c in value)
                        {
                            if (c > '~' || (c < ' ' && c != '\t'))
                                throw new global::System.ArgumentException("A header value must consist of printable ASCII characters, spaces and tabs.", parameterName);
                        }
                        if (!request.Headers.TryAddWithoutValidation(name, value))
                            throw new global::System.ArgumentException("The header \"" + name + "\" cannot be set on a request.", parameterName);
                    }

                """);
        }

        if (helpers.Contains(RestMethodNames.HeaderElementMethod))
        {
            sb.AppendLine("""
                    /// <summary>
                    /// One element of a header value that is a comma-separated collection. An element with a
                    /// comma, with space at its ends or without any text stands in quotes, which the server
                    /// takes off again. An element that is a quoted text already, also behind W/ as a weak
                    /// entity tag has it, is sent as it is. Any other quote would change where the line is
                    /// split, cannot be escaped and is refused.
                    /// </summary>
                    private static string HeaderElement(string text, string parameterName)
                    {
                        var quoted = text.StartsWith("W/", global::System.StringComparison.Ordinal) ? text.Substring(2) : text;
                        if (quoted.Length >= 2 && quoted[0] == '"' && quoted.IndexOf('"', 1) == quoted.Length - 1)
                            return text;
                        if (text.IndexOf('"') >= 0)
                            throw new global::System.ArgumentException("An element of a header value has a quote (\") that is not the quoting of the whole element.", parameterName);
                        return text.Length == 0 || text.IndexOf(',') >= 0 || char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[text.Length - 1])
                            ? "\"" + text + "\""
                            : text;
                    }

                """);
        }
    }

    private static bool IsEnumType(NamedTypeRef named, Model model) => UrlValue.IsEnum(named, model);

    private static string BuildHttpMethodExpression(RestMethod method) => method switch
    {
        // HttpMethod.Patch does not exist on netstandard2.0 (added in .NET Core 2.1) —
        // construct the method by name so the generated client compiles on all TFMs.
        RestMethod.Patch => "new global::System.Net.Http.HttpMethod(\"PATCH\")",
        _ => "global::System.Net.Http.HttpMethod." + method,
    };

    /// <summary>
    /// The client method of an operation: its name with the suffix <c>Async</c>, once (#228). An
    /// action that is named <c>GetAsync</c> already is <c>GetAsync</c>, not <c>GetAsyncAsync</c>.
    /// </summary>
    private static string MethodName(RestOperation op)
        => op.Name.EndsWith("Async", StringComparison.Ordinal) ? op.Name : op.Name + "Async";

    /// <summary>
    /// A method of this client whose result has <c>EnsureSuccess()</c>, as
    /// <c>Controller.MethodAsync</c> behind <c>client.Rest</c>, for the README's example: a GET that
    /// answers with a body of a declared type before any other, and one that is not obsolete before
    /// one that is. Null where no result has the method, so that <c>ApiResultExtensions</c> is not
    /// generated either (<see cref="WhyNoEnsureSuccess"/>).
    /// </summary>
    internal static string? ExampleMethod(Model model)
        => model.Rest
            .SelectMany(resource => resource.Operations
                .Where(op => HasStatusResult(op) && WhyNoEnsureSuccess(op) is null)
                .Select(op => (Resource: resource, Operation: op)))
            .OrderBy(m => (m.Operation.Obsolete is null ? 0 : 2) + (ReturnsDeclaredBody(m.Operation) ? 0 : 1))
            .Select(m => FacadeEmitter.RestMember(m.Resource.Name) + "." + MethodName(m.Operation))
            .FirstOrDefault();

    private static bool ReturnsDeclaredBody(RestOperation op)
        => op.Method == RestMethod.Get
            && op.Responses.Any(r => IsSuccess(r) && r.Type is not null and not BinaryRef && !HandsOutUntyped(r, op));

    /// <summary>The forms of an arm whose bodies the client tells apart (#269); null for any other arm.</summary>
    private static IReadOnlyList<BodyForm>? FormsOf(RestResponse resp) => IsBinary(resp) ? null : resp.Forms;

    /// <summary>
    /// The members of a case whose bodies the client tells apart: one per form, named after its
    /// type (<c>ErrorInfo</c>, <c>ProblemDetails</c>, <c>String</c>, <c>Int32</c>, <c>ItemList</c>).
    /// </summary>
    private static IReadOnlyList<(string Type, string Name, BodyForm Form)> FormMembers(IReadOnlyList<BodyForm> forms, string caseName, TypeNameResolver typeNames)
    {
        var members = new List<(string, string, BodyForm)>();
        var taken = new HashSet<string>(StringComparer.Ordinal)
        {
            caseName, "EqualityContract", "EnsureSuccess",
            // The members of ApiResult, the base of every result (#405).
            "Status", "Headers", "IsSuccess", "Problem", "ValidationErrors", "ToException", "NotSuccess", "__heldBody",
        };
        foreach (var form in forms)
        {
            // The member's name is the type's own name, also where the type is written with its namespace.
            var name = FormMemberName(form.Type, typeNames);
            var unique = name;
            for (var i = 2; !taken.Add(unique); i++)
                unique = name + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            members.Add((CSharpTypeRenderer.Render(form.Type, typeNames), unique, form));
        }
        return members;
    }

    private static string FormMemberName(TypeRef type, TypeNameResolver typeNames) => type switch
    {
        PrimitiveRef primitive => primitive.Kind switch
        {
            PrimitiveKind.Bytes => "Bytes",
            PrimitiveKind.Object => "Value",
            var kind => kind.ToString(),
        },
        NamedTypeRef => CSharpIdentifier.Escape(LastSegment(CSharpTypeRenderer.Render(type, typeNames))),
        ArrayTypeRef array => FormMemberName(array.Element, typeNames) + "List",
        ListTypeRef list => FormMemberName(list.Element, typeNames) + "List",
        MapTypeRef => "Dictionary",
        _ => "Value",
    };

    private static string LastSegment(string rendered)
    {
        var generic = rendered.IndexOf('<', StringComparison.Ordinal);
        var name = generic >= 0 ? rendered[..generic] : rendered;
        var dot = name.LastIndexOf('.');
        return dot >= 0 ? name[(dot + 1)..] : name;
    }

    private static string FormReaderName(RestOperation op, RestResponse resp) => "Read" + MethodName(op) + resp.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The reader of an arm whose bodies the client tells apart (#269, ADR 0038), emitted into the
    /// client class: the body is read once, a text that is no JSON is the string form's, and the
    /// JSON is tested form by form. Where every form has a test, a body that passes none is the
    /// <c>Unexpected</c> case. An error arm reads leniently (ADR 0027).
    /// </summary>
    private static void AppendFormReader(StringBuilder sb, RestResource resource, RestOperation op, RestResponse resp, IReadOnlyList<BodyForm> forms, TypeNameResolver typeNames)
    {
        var unionName = BuildUnionTypeName(resource, op);
        var caseName = StatusCodeToCaseName(resp.StatusCode);
        var created = $"{unionName}.{caseName}";
        var members = FormMembers(forms, caseName, typeNames);
        var lenient = IsLenientErrorArm(resp);
        const string Json = "global::System.Text.Json";

        sb.AppendLine($"    private static {unionName} {FormReaderName(op, resp)}(global::System.Net.Http.HttpResponseMessage response, string body, {Json}.JsonSerializerOptions json)");
        sb.AppendLine("    {");
        // A success body that may be null (#246) is null where the response has none, and for
        // the JSON null: every member is null then.
        var nullable = resp.IsBodyNullable && !lenient;
        sb.AppendLine(lenient || resp.IsBodyOptional || nullable
            ? $"        if (body.Length == 0) return new {created}();"
            : $"        if (body.Length == 0) throw new {Json}.JsonException(\"The response has status \" + (int)response.StatusCode + \" and no body, where the operation declares one.\");");
        sb.AppendLine("        var element = ReadUnexpectedJson(response, body);");
        var text = members.FirstOrDefault(m => m.Form.Type is PrimitiveRef { Kind: PrimitiveKind.String });
        sb.AppendLine("        if (element is null)");
        sb.AppendLine(text.Name is not null
            ? $"            return new {created}({text.Name}: body);"
            : lenient
                ? $"            return new {created}();"
                : $"            element = {Json}.JsonSerializer.Deserialize<{Json}.JsonElement>(body);");
        sb.AppendLine("        var value = element.Value;");
        sb.AppendLine(lenient || nullable
            ? $"        if (value.ValueKind == {Json}.JsonValueKind.Null) return new {created}();"
            : $"        if (value.ValueKind == {Json}.JsonValueKind.Null) throw new global::System.InvalidOperationException(\"{NullBodyMessage}\");");
        if (lenient)
        {
            sb.AppendLine("        try");
            sb.AppendLine("        {");
        }
        var indent = lenient ? "            " : "        ";
        for (var i = 0; i < members.Count; i++)
        {
            var (type, name, form) = members[i];
            var result = $"return new {created}({name}: {Json}.JsonSerializer.Deserialize<{type}>(value.GetRawText(), json));";
            sb.AppendLine(form.Test is { } test ? $"{indent}if ({Condition(test, i)}) {result}" : indent + result);
        }
        if (forms[^1].Test is not null)
            sb.AppendLine($"{indent}return new {unionName}.Unexpected((int)response.StatusCode, body) {{ Json = value }};");
        if (lenient)
        {
            sb.AppendLine("        }");
            sb.AppendLine($"        catch ({Json}.JsonException)");
            sb.AppendLine("        {");
            sb.AppendLine($"            return new {created}();");
            sb.AppendLine("        }");
        }
        sb.AppendLine("    }");
        sb.AppendLine();

        static string Condition(BodyTest test, int index)
        {
            const string Kind = "global::System.Text.Json.JsonValueKind";
            var isObject = $"value.ValueKind == {Kind}.Object";
            return test switch
            {
                JsonKindTest kinds => string.Join(" || ", new (JsonKinds Kind, string Check)[]
                    {
                        (JsonKinds.String, $"value.ValueKind == {Kind}.String"),
                        (JsonKinds.Number, $"value.ValueKind == {Kind}.Number"),
                        (JsonKinds.Boolean, $"value.ValueKind == {Kind}.True || value.ValueKind == {Kind}.False"),
                        (JsonKinds.Object, isObject),
                        (JsonKinds.Array, $"value.ValueKind == {Kind}.Array"),
                    }.Where(k => kinds.Kinds.HasFlag(k.Kind)).Select(k => k.Check)),
                // A member's name is compared whatever its case, as the server's serializer reads it.
                MemberTest member => $"{isObject} && global::System.Linq.Enumerable.Any(value.EnumerateObject(), p => string.Equals(p.Name, {CSharpLiteral.String(member.Member)}, global::System.StringComparison.OrdinalIgnoreCase))",
                MemberValuesTest values => $"{isObject} && global::System.Linq.Enumerable.Any(value.EnumerateObject(), p => string.Equals(p.Name, {CSharpLiteral.String(values.Member)}, global::System.StringComparison.OrdinalIgnoreCase) && ("
                    + string.Join(" || ", new[]
                    {
                        values.Strings.Count == 0 ? null : $"(p.Value.ValueKind == {Kind}.String && p.Value.GetString() is {string.Join(" or ", values.Strings.Select(CSharpLiteral.String))})",
                        values.Numbers.Count == 0 ? null : $"(p.Value.ValueKind == {Kind}.Number && p.Value.TryGetInt64(out var number{index}) && number{index} is {string.Join(" or ", values.Numbers.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)))})",
                    }.OfType<string>()) + "))",
                ProblemContentTypeTest => "string.Equals(response.Content.Headers.ContentType?.MediaType, \"application/problem+json\", global::System.StringComparison.OrdinalIgnoreCase)",
                _ => "false",
            };
        }
    }

    private static string BuildUnionTypeName(RestResource resource, RestOperation op) =>
        resource.Name + op.Name + "Result";

    private static string StatusCodeToCaseName(int statusCode) => statusCode switch
    {
        200 => "Ok",
        201 => "Created",
        202 => "Accepted",
        204 => "NoContent",
        400 => "BadRequest",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "NotFound",
        409 => "Conflict",
        422 => "UnprocessableEntity",
        500 => "InternalServerError",
        _ => $"Status{statusCode}",
    };

    private static readonly Regex NonIdentifierChars = new("[^A-Za-z0-9]+", RegexOptions.Compiled);

    private static string FormRecordName(RestResource resource, RestOperation op) => resource.Name + op.Name + "Form";

    /// <summary>
    /// The form of an operation (ADR 0026): one positional member per form key, required ones first,
    /// optional ones defaulting to null. Files are <c>FileUpload</c>.
    /// </summary>
    private static void AppendFormRecord(StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames)
    {
        var fields = op.Form!.Fields;
        var members = fields.Where(IsMandatory).Concat(fields.Where(f => !IsMandatory(f)))
            .Select(f => FormFieldType(f, typeNames) + " " + FormMemberName(f) + (IsMandatory(f) ? "" : " = null"));
        sb.Append("/// <summary>The multipart form of <c>").Append(resource.Name).Append('.').Append(op.Name).AppendLine("</c>.</summary>");
        sb.Append("public sealed record ").Append(FormRecordName(resource, op)).Append('(').Append(string.Join(", ", members)).AppendLine(");");
        sb.AppendLine();
    }

    private static bool IsMandatory(RestFormField field) => field.IsRequired && !field.IsNullable;

    private static string FormFieldType(RestFormField field, TypeNameResolver typeNames)
    {
        var type = field.Type switch
        {
            BinaryRef => "FileUpload",
            ArrayTypeRef { Element: BinaryRef } => "global::System.Collections.Generic.IReadOnlyList<FileUpload>",
            _ => CSharpTypeRenderer.Render(field.Type, typeNames),
        };
        return IsMandatory(field) || type.EndsWith('?') ? type : type + "?";
    }

    /// <summary>The member of the form's record for a field: its client name where a <c>[ClientRename]</c> gives it one (#56), else the name its form key gives it.</summary>
    private static string FormMemberName(RestFormField field) => field.ClientName ?? FormMemberName(field.Name);

    /// <summary>A form key as a C# member name: <c>file</c> → <c>File</c>, <c>x-trace</c> → <c>XTrace</c>.</summary>
    private static string FormMemberName(string key)
    {
        var parts = NonIdentifierChars.Split(key).Where(p => p.Length > 0);
        var name = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return name.Length == 0 || char.IsDigit(name[0]) ? "_" + name : name;
    }

    /// <summary>Builds the multipart content: one part per form key, in declaration order; a raw form as given.</summary>
    private static void AppendFormContent(StringBuilder sb, RestMethodNames names, RestForm form, Model model)
    {
        var (content, item) = (names.Content, names.Item);
        if (form.IsRaw)
        {
            sb.AppendLine($"        var {content} = {names.Form};");
            return;
        }

        sb.AppendLine($"        var {content} = new global::System.Net.Http.MultipartFormDataContent();");
        foreach (var field in form.Fields)
        {
            // The form key, which may be behind the prefix of the DTO's parameter (#294).
            var wireKey = field.Key ?? field.Name;
            var key = CSharpLiteral.String(wireKey);
            var value = names.Form + "." + FormMemberName(field);
            var text = "new global::System.Net.Http.StringContent(FormValues.Format({0}))";
            if (field.Members is { } members)
            {
                // An object, member by member under keys behind the field's name (#294).
                AppendQueryMembers(sb, "        ", names, value, field.Type, members, model, content, names.Form);
                continue;
            }

            switch (field.Type)
            {
                case BinaryRef:
                    sb.AppendLine($"        {value}{(IsMandatory(field) ? "" : "?")}.AddTo({content}, {key});");
                    break;
                case ArrayTypeRef { Element: BinaryRef }:
                    sb.AppendLine($"        if ({value} is not null) foreach (var {item} in {value}) {item}.AddTo({content}, {key});");
                    break;
                case ArrayTypeRef or ListTypeRef:
                    // An element that cannot be null needs no check, which would not compile (#275).
                    var (element, elementNullable) = field.Type switch
                    {
                        ListTypeRef list => (list.Element, list.ElementNullable),
                        ArrayTypeRef array => (array.Element, array.ElementNullable),
                        _ => throw new InvalidOperationException(),
                    };
                    // An element without a rule throws rather than being written as its ToString() (#290).
                    UrlValue.RequireValue(element, model);
                    var each = elementNullable || !UrlValue.IsValueType(element, model) ? $"if ({item} is not null) " : "";
                    if (field.IsRefusedWithoutKey)
                    {
                        // A collection the server needs is refused empty before the request (#275).
                        sb.AppendLine($"        {RefuseEmpty(value, field.Name, names.Form.TrimStart('@'), orNull: true)}");
                        sb.AppendLine($"        foreach (var {item} in {value}) {each}{content}.Add({string.Format(text, item)}, {key});");
                    }
                    else
                    {
                        sb.AppendLine($"        if ({value} is not null) foreach (var {item} in {value}) {each}{content}.Add({string.Format(text, item)}, {key});");
                    }
                    break;
                case MapTypeRef map:
                    // A dictionary (#290): its indexed pairs as fields. One that cannot be null is a
                    // parameter's, or a member the server makes empty without its key: none is sent empty.
                    AppendDictionary(sb, "        ", names, wireKey, value, map, model,
                        field.IsRefusedWithoutKey ? DictionaryMissing.Refuse : !field.IsNullable && !field.IsRequired ? DictionaryMissing.Empty : DictionaryMissing.Skip,
                        names.Form.TrimStart('@'), content);
                    break;
                default:
                    // A type without a rule throws here rather than being written as its ToString() (#290).
                    UrlValue.RequireValue(field.Type, model);
                    sb.Append("        ");
                    if (!IsMandatory(field))
                        sb.Append("if (").Append(value).Append(" is not null) ");
                    sb.AppendLine($"{content}.Add({string.Format(text, value)}, {key});");
                    break;
            }
        }
    }

    private static void AppendUnionRecord(StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames, string rootNamespace)
    {
        var unionName = BuildUnionTypeName(resource, op);
        var apiResult = $"global::{rootNamespace}.ApiResult";
        // Inside the record, a nested arm (Ok, NotFound, Unexpected …) hides a type of the backend
        // with the same name: the bodies are written with their namespace (#297).
        typeNames = typeNames.Qualified(rootNamespace + ".Contracts");
        if (WhyNoEnsureSuccess(op) is { } why)
        {
            sb.AppendLine("/// <summary>");
            sb.Append("/// The result of the operation. It has no <c>EnsureSuccess()</c>: ").Append(why).AppendLine(".");
            sb.AppendLine("/// Switch on the arm instead; <c>ToException()</c> gives the exception of an arm the caller does not handle.");
            sb.AppendLine("/// </summary>");
        }
        sb.Append("public abstract record ").Append(unionName).Append(" : ").AppendLine(apiResult);
        sb.AppendLine("{");
        // Every arm says the status it stands for (#297); only the arms below derive from it. The
        // first constructor is that of the declared arms, of which one with a 2xx is a success; the
        // second one is Unexpected's, which is none, also with a 2xx.
        sb.Append("    private ").Append(unionName).AppendLine("(int status)");
        sb.AppendLine("        : base(status, body: null, success: status is >= 200 and < 300)");
        sb.AppendLine("    {");
        sb.AppendLine("    }");
        sb.AppendLine();
        sb.Append("    private ").Append(unionName).AppendLine("(int status, string body)");
        sb.AppendLine("        : base(status, body, success: false)");
        sb.AppendLine("    {");
        sb.AppendLine("    }");
        sb.AppendLine();
        foreach (var resp in op.Responses)
        {
            var caseName = StatusCodeToCaseName(resp.StatusCode);
            var status = resp.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (FormsOf(resp) is { } forms)
                // Bodies the client tells apart (#269, ADR 0038): one member per form, the one
                // that arrived set, all null where the response has no body.
                sb.Append("    public sealed record ").Append(caseName).Append('(')
                  .Append(string.Join(", ", FormMembers(forms, caseName, typeNames).Select(m => $"{m.Type}? {m.Name} = null")))
                  .Append(") : ").Append(unionName).Append('(').Append(status).AppendLine(");");
            else if (resp.BodyTypes.Count > 0)
            {
                if (ReadsUntyped(resp))
                {
                    // A body nobody declares (#267): what it can hold.
                    sb.AppendLine("    /// <param name=\"Value\">The body, which the operation does not declare, by its content type: a <c>JsonElement</c> for JSON "
                        + "(the JSON null included), a <c>string</c> for text, a <c>FileResponse</c> for anything else, which the caller disposes; "
                        + "null where the response has none.</param>");
                }
                else if (FrameworkProblems.UntoldPairBase(resp) is not null)
                {
                    // The plain problem or a validation problem, which nothing tells apart (#358).
                    var validation = resp.BodyTypes.OfType<NamedTypeRef>().Single(b => !b.Target.Value.EndsWith(".Mvc.ProblemDetails", StringComparison.Ordinal)).Target.Value;
                    sb.AppendLine("    /// <param name=\"Value\">A <c>ProblemDetails</c> or a <c>" + validation[(validation.LastIndexOf('.') + 1)..] + "</c>, which nothing in the response tells apart "
                        + "(SW2038): read as <c>ProblemDetails</c>, the base of both. The <c>errors</c> of a validation problem are in <c>Extensions[\"errors\"]</c>, "
                        + "where it has them; responses.problemDiscriminator in signweave.yaml tells the two apart. Null where the response has no body.</param>");
                }
                sb.Append("    public sealed record ").Append(caseName).Append('(')
                  .Append(ArmValueType(resp, typeNames))
                  .Append(" Value) : ").Append(unionName).Append('(').Append(status).AppendLine(");");
            }
            else
                sb.Append("    public sealed record ").Append(caseName).Append("() : ").Append(unionName).Append('(').Append(status).AppendLine(");");
        }
        // The catch-all case keeps its two positional members, so code that builds or deconstructs
        // it keeps compiling; the JSON is a member next to them (#195, ADR 0020).
        sb.Append("    public sealed record Unexpected(int Status, string Body) : ").Append(unionName).AppendLine("(Status, Body)");
        sb.AppendLine("    {");
        // Both are written out (#405): with a Status on the base, C# would bind the parameter to that
        // one, which ToString() leaves out and with { Status = … } cannot set. The status is kept once,
        // on the base. Body stands here as well, so that both print in their old order.
        sb.AppendLine("        /// <summary>The status that arrived.</summary>");
        sb.AppendLine("        public new int Status { get => base.Status; init => base.Status = value; }");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>The text of the body, whatever it is.</summary>");
        sb.AppendLine("        public string Body { get; init; } = Body;");
        sb.AppendLine();
        sb.AppendLine("        /// <summary>The body as JSON, when the response's content type is JSON and the body parses; otherwise null.</summary>");
        sb.AppendLine("        public global::System.Text.Json.JsonElement? Json { get; init; }");
        sb.AppendLine();
        // A JsonElement has no value equality. Json is Body parsed, so status and text say it all.
        sb.AppendLine("        /// <summary>Two values are equal when their status and their body text are; <see cref=\"Json\"/> is that text parsed.</summary>");
        sb.AppendLine("        public bool Equals(Unexpected? other) => other is not null && Status == other.Status && string.Equals(Body, other.Body, global::System.StringComparison.Ordinal);");
        sb.AppendLine();
        sb.AppendLine("        public override int GetHashCode() => unchecked((Status * 397) ^ (Body is null ? 0 : global::System.StringComparer.Ordinal.GetHashCode(Body)));");
        sb.AppendLine("    }");
        AppendHeldBody(sb, op, typeNames);
        AppendEnsureSuccess(sb, op, typeNames, rootNamespace);
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>
    /// What the arm holds of the body, for its problem (#404), so that an error arm built in code has
    /// the problem of its value. A success has no problem, and an arm without a body holds none. The
    /// catch-all arm holds the JSON; without it, its text, which nothing says is JSON.
    /// </summary>
    private static void AppendHeldBody(StringBuilder sb, RestOperation op, TypeNameResolver typeNames)
    {
        sb.AppendLine();
        sb.AppendLine("    private protected override object? __heldBody => this switch");
        sb.AppendLine("    {");
        foreach (var resp in op.Responses.Where(r => !IsSuccess(r) && r.BodyTypes.Count > 0))
        {
            var caseName = StatusCodeToCaseName(resp.StatusCode);
            var value = FormsOf(resp) is { } forms
                ? string.Join(" ?? ", FormMembers(forms, caseName, typeNames).Select(m => $"(object?)arm.{m.Name}"))
                : "arm.Value";
            sb.Append("        ").Append(caseName).Append(" arm => ").Append(value).AppendLine(",");
        }
        sb.AppendLine("        Unexpected arm => (object?)arm.Json ?? arm.Body,");
        sb.AppendLine("        _ => null,");
        sb.AppendLine("    };");
    }

    /// <summary>
    /// <c>EnsureSuccess()</c> of a result (#297): the success arm's value, or nothing where it has
    /// no body; the <c>ApiException</c> of every other arm, <c>Unexpected</c> also for a 2xx. A file
    /// in an arm it throws for is disposed: only the exception could reach it. None where
    /// <see cref="SuccessValueType"/> says so.
    /// </summary>
    private static void AppendEnsureSuccess(StringBuilder sb, RestOperation op, TypeNameResolver typeNames, string rootNamespace)
    {
        if (SuccessValueType(op, typeNames) is not { } value)
            return;
        var successes = op.Responses.Where(IsSuccess).ToList();
        var caseNames = successes.Select(s => StatusCodeToCaseName(s.StatusCode)).ToList();
        sb.AppendLine();
        if (successes is [var success])
        {
            sb.Append("    /// <summary>The body of the <see cref=\"").Append(caseNames[0]).Append("\"/> arm")
              .Append(success.TakesAnySuccessStatus ? ", which takes every 2xx status" : "")
              .AppendLine(". Every other arm throws its exception, <see cref=\"Unexpected\"/> also for a 2xx status.</summary>");
        }
        else if (successes.Any(s => s.BodyTypes.Count == 0) && value != "")
        {
            // An untyped body beside arms without one (#321): null for those.
            var withBody = successes.Where(s => s.BodyTypes.Count > 0).Select(s => $"<see cref=\"{StatusCodeToCaseName(s.StatusCode)}\"/>");
            var without = successes.Where(s => s.BodyTypes.Count == 0).Select(s => $"<see cref=\"{StatusCodeToCaseName(s.StatusCode)}\"/>");
            sb.Append("    /// <summary>The body of the ").Append(string.Join(" or ", withBody))
              .Append(" arm, which the operation does not declare, and null for the ").Append(string.Join(" or ", without))
              .Append(" arm, a status without a body. Which of them arrived is not returned: switch on the arm to tell the statuses apart. ")
              .AppendLine("Every other arm throws its exception, <see cref=\"Unexpected\"/> also for a 2xx status.</summary>");
        }
        else
        {
            // Several success arms with the same body (option F of the addendum): which of them
            // arrived is not returned.
            sb.Append("    /// <summary>The body of the ").Append(string.Join(" or ", caseNames.Select(c => $"<see cref=\"{c}\"/>")))
              .Append(" arm, which all have ").Append(value == "" ? "no body" : "the same body")
              .Append(". Which of them arrived is not returned: switch on the arm for that. Every other arm throws its exception, ")
              .AppendLine("<see cref=\"Unexpected\"/> also for a 2xx status.</summary>");
        }
        sb.Append("    /// <exception cref=\"global::").Append(rootNamespace).AppendLine(".ApiException\">The response is not the success of the operation.</exception>");
        sb.Append("    public ").Append(value == "" ? "void" : value).AppendLine(" EnsureSuccess()");
        sb.AppendLine("    {");
        if (value == "")
        {
            sb.Append("        if (this is ").Append(string.Join(" or ", caseNames)).AppendLine(")");
            sb.AppendLine("            return;");
        }
        else
        {
            // A pattern variable of an if is in scope after it: each has a name of its own.
            for (var i = 0; i < caseNames.Count; i++)
            {
                if (successes[i].BodyTypes.Count == 0)
                {
                    // A status without a body beside the untyped body (#321).
                    sb.Append("        if (this is ").Append(caseNames[i]).AppendLine(")");
                    sb.AppendLine("            return null;");
                    continue;
                }
                var name = i == 0 ? "success" : "success" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                sb.Append("        if (this is ").Append(caseNames[i]).Append(' ').Append(name).AppendLine(")");
                sb.Append("            return ").Append(name).AppendLine(".Value;");
            }
        }
        // An arm that may hold a file: one with a file, and one with a body nobody declares (#267).
        // A pattern variable of an if is in scope after it: each has a name of its own.
        var files = op.Responses.Where(r => !successes.Contains(r) && (IsBinary(r) || ReadsUntyped(r))).ToList();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files.Count == 1 ? "file" : "file" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            sb.Append("        if (this is ").Append(StatusCodeToCaseName(files[i].StatusCode)).Append(" { Value: global::System.IDisposable ").Append(file).AppendLine(" })")
              .Append("            ").Append(file).AppendLine(".Dispose();");
        }
        sb.AppendLine("        throw NotSuccess();");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Why a result has no <c>EnsureSuccess()</c> (#297), as the XML comment of the result, so the
    /// caller sees it where the method is missing. Null where the result has the method.
    /// </summary>
    private static string? WhyNoEnsureSuccess(RestOperation op)
    {
        var successes = op.Responses.Where(IsSuccess).ToList();
        return successes switch
        {
            [] => "the operation declares no success arm",
            [var one] when FormsOf(one) is not null => "its success arm has several forms of body, and C# has no one type for them",
            [_] => null,
            _ when successes.Any(s => FormsOf(s) is not null) => "a success arm has several forms of body, and C# has no one type for them",
            [var first, ..] when successes.All(s => SameBody(s, first)) => null,
            _ when UntypedBesideNone(successes) => null,
            _ => "its success arms do not all carry the same body (type, nullability, or a body at all), and C# has no one type for them",
        };
    }

    /// <summary>
    /// Success arms of which some carry the same body nobody declares, read by its content type
    /// (<c>object?</c>), and the others none (204, <c>typeof(void)</c>): decided for #321
    /// (ADR 0040, addendum). <c>EnsureSuccess()</c> returns <c>object?</c>, null for an arm
    /// without a body, as for an untyped arm whose response has none. Untyped bodies only
    /// (<see cref="HasUntypedBody"/>): a typed body beside none (200 <c>Item</c> and 204) still has
    /// no <c>EnsureSuccess()</c>, nor has a status whose bodies were merged and are read by their
    /// content type (<c>Item</c> and <c>object</c>, <c>SW2004</c>), which <see cref="ReadsUntyped"/> covers.
    /// </summary>
    private static bool UntypedBesideNone(IReadOnlyList<RestResponse> successes)
    {
        var untyped = successes.Where(s => s.BodyTypes.Count > 0).ToList();
        return untyped.Count > 0
            && untyped.Count < successes.Count
            && untyped.All(s => HasUntypedBody(s) && SameBody(s, untyped[0]));
    }

    /// <summary>
    /// Whether two success arms carry the same body (#297, option F): the same C# type, the same
    /// nullability and optionality, both a file or both read untyped, or both none. Only then can
    /// <c>EnsureSuccess()</c> return the body of either.
    /// </summary>
    private static bool SameBody(RestResponse a, RestResponse b)
    {
        var names = new TypeNameResolver([]);
        return (a.BodyTypes.Count == 0) == (b.BodyTypes.Count == 0)
            && a.IsBodyOptional == b.IsBodyOptional
            && a.IsBodyNullable == b.IsBodyNullable
            && IsBinary(a) == IsBinary(b)
            && ReadsUntyped(a) == ReadsUntyped(b)
            && a.BodyTypes.Select(t => CSharpTypeRenderer.Render(t, names)).SequenceEqual(b.BodyTypes.Select(t => CSharpTypeRenderer.Render(t, names)));
    }

    /// <summary>
    /// The test for every 2xx status of an action that says nothing about its success (ADR 0040,
    /// 7): any 2xx but those the operation declares as arms of their own.
    /// </summary>
    private static string AnySuccess(RestOperation op, RestResponse arm, string response)
        => $"(int){response}.StatusCode is >= 200 and < 300"
            + string.Concat(op.Responses.Where(r => r != arm && IsSuccess(r)).Select(r => $" && (int){response}.StatusCode != {r.StatusCode}"));

    /// <summary>Every method returns the result of its operation (ADR 0040, addendum of #297).</summary>
    private static string BuildReturnType(RestOperation op, RestResource resource)
        => $"global::System.Threading.Tasks.Task<{BuildUnionTypeName(resource, op)}>";

    /// <summary>
    /// What <c>EnsureSuccess()</c> returns (#297): the type of the success arm's value, <c>""</c>
    /// where the arm has no body, and null where the result has no <c>EnsureSuccess()</c>. It has
    /// one where the operation has exactly one success arm, a 2xx it declares, or every 2xx of an
    /// action that says nothing about its success (ADR 0040, 7), and that arm has one value; and
    /// where it has several success arms that all carry the same body, or all none (option F of
    /// the addendum); and where arms with the same untyped body stand beside arms without one
    /// (#321, <see cref="UntypedBesideNone"/>): <c>object?</c>. Not where it has no success arm, success arms with different bodies, or one
    /// with several forms (#269): C# has no union of their bodies, and a method added later breaks
    /// nothing, while one changed later would. See <see cref="WhyNoEnsureSuccess"/>.
    /// </summary>
    private static string? SuccessValueType(RestOperation op, TypeNameResolver typeNames)
    {
        if (WhyNoEnsureSuccess(op) is not null)
            return null;
        // An untyped body beside arms without one (#321): the type of the arm with the body.
        var successes = op.Responses.Where(IsSuccess).ToList();
        var success = successes.FirstOrDefault(s => s.BodyTypes.Count > 0) ?? successes[0];
        return success.BodyTypes.Count == 0 ? "" : ArmValueType(success, typeNames);
    }

    /// <summary>
    /// A success arm whose one JSON body has to be there: the method reads it from the stream, not
    /// from the text (#297). Not a string, which may be text (#232), nor a body that may be absent
    /// or null, which the text says (ADR 0017, #246).
    /// </summary>
    private static bool ReadsFromStream(RestResponse resp)
        => IsSuccess(resp) && !resp.TakesAnySuccessStatus && resp.BodyTypes.Count == 1 && FormsOf(resp) is null
            && !IsBinary(resp) && !ReadsUntyped(resp) && !resp.IsBodyOptional && !resp.IsBodyNullable && !IsStringArm(resp);

    /// <summary>A success arm: a 2xx status. The catch-all arm is none, whatever its status.</summary>
    private static bool IsSuccess(RestResponse response) => response.StatusCode is >= 200 and < 300;

    /// <summary>
    /// The type of an arm's <c>Value</c>. An error arm's value is nullable (ADR 0027): the response
    /// may not carry the JSON. So is a body read by its content type (#267), which may be none.
    /// </summary>
    private static string ArmValueType(RestResponse resp, TypeNameResolver typeNames)
        => BodyTypeExpression(resp, typeNames) + (resp.IsBodyOptional || resp.IsBodyNullable || IsLenientErrorArm(resp) || ReadsUntyped(resp) ? "?" : "");

    /// <summary>
    /// The body's type. Several merged bodies (ADR 0017) have no common C# type, so they fall
    /// back to <c>JsonElement</c>; the extractor has already warned about them. The framework's
    /// <c>ProblemDetails</c> next to a validation problem is the base of both (#358).
    /// </summary>
    private static string BodyTypeExpression(RestResponse response, TypeNameResolver typeNames)
        => IsBinary(response) ? "FileResponse"
            : ReadsUntyped(response) ? "object"
            : response.BodyTypes.Count == 1
                ? CSharpTypeRenderer.Render(response.BodyTypes[0], typeNames)
                : FrameworkProblems.UntoldPairBase(response) is { } problem
                    ? CSharpTypeRenderer.Render(problem, typeNames)
                    : "global::System.Text.Json.JsonElement";

    /// <summary>A file arm (ADR 0026); a status that merged a file with other bodies is read as a file too.</summary>
    private static bool IsBinary(RestResponse response) => response.BodyTypes.Any(t => t is BinaryRef);

    /// <summary>
    /// A declared non-2xx arm with a JSON body (ADR 0027). Something in front of the backend can
    /// answer the same status without that JSON, so the value is nullable and read without throwing.
    /// </summary>
    private static bool IsLenientErrorArm(RestResponse response)
        => response.StatusCode is < 200 or >= 300 && response.BodyTypes.Count > 0 && !IsBinary(response);

    /// <summary>
    /// An arm whose body is a string (#232). The server writes it as text or as a JSON string,
    /// and for an MVC action the request's <c>Accept</c> decides which, so the client reads it
    /// by the response's content type.
    /// </summary>
    private static bool HasStringBody(RestResponse response)
        => response.BodyTypes is [PrimitiveRef { Kind: PrimitiveKind.String }];

    /// <summary>A success arm whose body is a string; an error arm with one is read without throwing (ADR 0027).</summary>
    private static bool IsStringArm(RestResponse response)
        => response.StatusCode is >= 200 and < 300 && HasStringBody(response);

    /// <summary>
    /// An arm of several bodies of which one is a string or of no declared type (#261), such as
    /// the action's <c>BadRequest&lt;string&gt;</c> joined with a global error type. Its value is a
    /// <c>JsonElement</c>, a JSON string where the response is text.
    /// </summary>
    private static bool HasTextAmongBodies(RestResponse response)
        => response.BodyTypes.Count > 1 && response.BodyTypes.Any(t => t is PrimitiveRef { Kind: PrimitiveKind.String or PrimitiveKind.Object });

    private static bool HasLenientErrorArm(RestResource resource, bool withStringBody)
        => resource.Operations.Any(op => HasStatusResult(op) && op.Responses.Any(arm => IsLenientErrorArm(arm) && FormsOf(arm) is null && !HasUntypedBody(arm) && HasStringBody(arm) == withStringBody));

    /// <summary>
    /// An arm whose body nobody declares (<c>object?</c>): the placeholder of an untyped result
    /// (#267) and the value of a result class such as <c>OkObjectResult</c> or
    /// <c>BadRequestObjectResult</c> (#241). A success body declared as <c>object</c>, which has
    /// to be there, is JSON as declared.
    /// </summary>
    internal static bool HasUntypedBody(RestResponse response)
        => response.BodyTypes is [PrimitiveRef { Kind: PrimitiveKind.Object }] && (response.IsBodyOptional || response.StatusCode is < 200 or >= 300);

    /// <summary>An untyped body the method reads and hands out (<c>ReadUntypedAsync</c>); a HEAD response has none.</summary>
    internal static bool HandsOutUntyped(RestResponse response, RestOperation op)
        => ReadsUntyped(response) && op.Method != RestMethod.Head;

    /// <summary>
    /// An arm read by its content type (<c>ReadUntypedAsync</c>): one whose body nobody declares,
    /// and one of several bodies of which one nobody declares, which no client tells apart (#267).
    /// Its value is an <c>object?</c>.
    /// </summary>
    internal static bool ReadsUntyped(RestResponse response)
        => HasUntypedBody(response)
            || (response.BodyTypes.Count > 1 && FormsOf(response) is null && !IsBinary(response) && response.BodyTypes.Any(t => t is PrimitiveRef { Kind: PrimitiveKind.Object }));

    /// <summary>Whether some path of the method hands the response out: a file, or an untyped body that may be one.</summary>
    private static bool HandsOutResponse(RestOperation op) => HasBinary(op) || op.Responses.Any(r => HandsOutUntyped(r, op));

    /// <summary>An arm the method reads no body for: one without a body, and an untyped body of a HEAD request.</summary>
    private static bool IsBodyless(RestResponse response, RestOperation op)
        => response.BodyTypes.Count == 0 || (ReadsUntyped(response) && op.Method == RestMethod.Head);

    private static bool HasBinary(RestOperation op) => op.Responses.Any(IsBinary);

    /// <summary>
    /// True when the body renders as a C# value type in the generated client: the primitives
    /// other than string/Uri/byte[]/object, enums, and the JsonElement fallback for several
    /// bodies. Records are always emitted as (reference-type) records.
    /// </summary>
    private static bool IsValueTypeBody(RestResponse response, Model model)
        => (response.BodyTypes.Count != 1 && FrameworkProblems.UntoldPairBase(response) is null) || response.BodyTypes[0] switch
        {
            PrimitiveRef primitive => primitive.Kind is not (PrimitiveKind.String or PrimitiveKind.Uri or PrimitiveKind.Bytes or PrimitiveKind.Object),
            NamedTypeRef named => IsEnumType(named, model),
            _ => false,
        };

    private static string BuildParameterList(RestOperation op, TypeNameResolver typeNames, RestResource resource)
    {
        // Required parameters MUST precede optional ones, otherwise C# rejects the
        // signature (CS1737: optional parameters must appear after all required parameters).
        // Optional params are emitted with `= null` defaults, and the body comes before any of
        // them. Emission order: required path → required query → body → required
        // header (#240) → optional path (an optional route segment, #153) → optional query →
        // optional header → ct = default LAST. The
        // method body references params by name, so this reordering does not affect path
        // substitution, the query list, or body serialization. Mirrors the TypeScript emitter's
        // ordering (TS1016). An optional body (#337) keeps its place, so that no positional call
        // changes its meaning: before a required header it is nullable and has no default.
        var parts = new List<string>();
        // The names of the parameters the method adds itself; they step aside for the action's (#159).
        var names = new RestMethodNames(op, ClassName(resource));

        // Path params first (in the order they appear in the route template — keep parameter declaration order; ASP.NET aligns these).
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Path && x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        // Required query params (preserve declaration order).
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Query && x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        // Body or form, if any. A form is always required.
        var requiredHeaders = op.Parameters.Where(x => x.Location == RestParameterLocation.Header && x.IsRequired).ToList();
        if (op.Body is not null)
            parts.Add(CSharpTypeRenderer.Render(op.Body.Type, typeNames) + (op.Body.IsOptional ? "? " : " ") + names.Body + (op.Body.IsOptional && requiredHeaders.Count == 0 ? " = null" : ""));
        else if (op.Form is { IsRaw: true })
            parts.Add("global::System.Net.Http.MultipartFormDataContent " + names.Form);
        else if (op.Form is not null)
            parts.Add(FormRecordName(resource, op) + " " + names.Form);

        // Required header params (#240) come last among the required ones, behind the body:
        // the parameters a method had before it sent headers keep their places.
        foreach (var p in requiredHeaders)
            parts.Add(BuildParameterDecl(p, typeNames));

        // Optional path params, then optional query params (preserve declaration order), then
        // the optional header params, before the CancellationToken.
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Path && !x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Query && !x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Header && !x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        parts.Add($"global::System.Threading.CancellationToken {names.CancellationToken} = default");

        return string.Join(", ", parts);
    }

    private static string BuildParameterDecl(RestParameter p, TypeNameResolver typeNames)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type, typeNames);
        // Mark nullable if explicitly nullable OR if optional — optional params default to null,
        // so the type must carry ? for value types as well.
        if (p.IsNullable || !p.IsRequired)
            typeExpr += "?";

        var decl = $"{typeExpr} {CSharpIdentifier.Escape(p.Name)}";

        if (!p.IsRequired)
            decl += " = null";

        return decl;
    }

    /// <summary>
    /// Whether the parameter's value is written into the path: a path parameter, or a parameter
    /// that fills a placeholder no path parameter does (#209).
    /// </summary>
    private static bool IsPathValue(RestParameter p) => p.Location == RestParameterLocation.Path || p.FillsPlaceholder is not null;

    /// <summary>The name of the placeholder the parameter's value is written into.</summary>
    private static string PlaceholderOf(RestParameter p) => p.Location == RestParameterLocation.Path ? p.BinderName ?? p.Name : p.FillsPlaceholder!;

    private static string Combine(string prefix, string path)
    {
        // An operation path starting with "/" is absolute and replaces the prefix (IR RestOperation.Path).
        var p = path.StartsWith('/') ? string.Empty : prefix.Trim('/');
        var s = path.Trim('/');
        if (string.IsNullOrEmpty(p))
            return s;
        if (string.IsNullOrEmpty(s))
            return p;
        return p + "/" + s;
    }

    private static string EscapeForStringLiteral(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
    private static string EscapeForInterpolatedStringLiteral(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("{", "{{").Replace("}", "}}");
}
