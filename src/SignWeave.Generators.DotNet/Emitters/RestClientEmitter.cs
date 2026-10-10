using System.Text;
using System.Text.RegularExpressions;
using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class RestClientEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("rest_clients");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Rest/RestClients.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        var typeNames = TypeNameResolver.For(model);
        ObsoleteRendering.AppendPragmaSuppression(sb, model);
        foreach (var resource in model.Rest)
        {
            // Emit union records for any multi-status operations BEFORE the interface
            foreach (var op in resource.Operations.Where(o => o.Responses.Count >= 2))
                AppendUnionRecord(sb, resource, op, typeNames);
            foreach (var op in resource.Operations.Where(o => o.Form is { IsRaw: false }))
                AppendFormRecord(sb, resource, op, typeNames);
            AppendInterface(sb, resource, typeNames);
            AppendClass(sb, resource, model, typeNames);
        }
        return sb.ToString();
    }

    private static void AppendInterface(StringBuilder sb, RestResource resource, TypeNameResolver typeNames)
    {
        sb.Append("public interface I").Append(resource.Name).AppendLine("Client");
        sb.AppendLine("{");
        foreach (var op in resource.Operations)
        {
            DocComment.Append(sb, op.XmlDoc, indent: "    ");
            ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
            sb.Append("    ").Append(BuildReturnType(op, typeNames, resource)).Append(' ').Append(op.Name).Append("Async(");
            sb.Append(BuildParameterList(op, typeNames, resource));
            sb.AppendLine(");");
        }
        sb.AppendLine("}").AppendLine();
    }

    private static void AppendClass(StringBuilder sb, RestResource resource, Model model, TypeNameResolver typeNames)
    {
        var propertyPolicyExpr = BuildJsonPolicyExpr(model.Serialization.Rest.PropertyNaming);
        var enumPolicyExpr = BuildJsonPolicyExpr(model.Serialization.Rest.DefaultEnumNaming);
        var useDefaultsHelper = propertyPolicyExpr != "null"
            || model.Serialization.Rest.StringEnumsEnabled;

        sb.Append("public sealed class ").Append(resource.Name).Append("Client : I").Append(resource.Name).AppendLine("Client");
        sb.AppendLine("{");
        sb.AppendLine("    private readonly global::System.Net.Http.HttpClient _http;");
        sb.AppendLine("    private readonly global::System.Text.Json.JsonSerializerOptions _json;");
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

        foreach (var op in resource.Operations)
        {
            AppendMethodBody(sb, resource, op, model, typeNames);
        }

        if (useDefaultsHelper)
        {
            sb.AppendLine("    private static global::System.Text.Json.JsonSerializerOptions CreateDefaultJsonOptions()");
            sb.AppendLine("    {");
            sb.AppendLine("        var o = new global::System.Text.Json.JsonSerializerOptions");
            sb.AppendLine("        {");
            sb.Append("            PropertyNamingPolicy = ").Append(propertyPolicyExpr).AppendLine(",");
            sb.AppendLine("        };");
            if (model.Serialization.Rest.StringEnumsEnabled)
                sb.Append("        o.Converters.Add(new global::System.Text.Json.Serialization.JsonStringEnumConverter(").Append(enumPolicyExpr).AppendLine("));");
            sb.AppendLine("        return o;");
            sb.AppendLine("    }");
            sb.AppendLine();
        }

        if (HasLenientErrorArm(resource))
            AppendTryReadJson(sb);

        sb.AppendLine("}").AppendLine();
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

    private static string BuildJsonPolicyExpr(NamingConvention naming) => naming switch
    {
        NamingConvention.CamelCase => "global::System.Text.Json.JsonNamingPolicy.CamelCase",
        NamingConvention.SnakeCase => "global::System.Text.Json.JsonNamingPolicy.SnakeCaseLower",
        NamingConvention.KebabCase => "global::System.Text.Json.JsonNamingPolicy.KebabCaseLower",
        NamingConvention.ScreamingSnakeCase => "global::System.Text.Json.JsonNamingPolicy.SnakeCaseUpper",
        _ => "null", // PascalCase / AsWritten → .NET default (no policy applied)
    };

    private static void AppendMethodBody(StringBuilder sb, RestResource resource, RestOperation op, Model model, TypeNameResolver typeNames)
    {
        // The implementation carries [Obsolete] too, so call sites typed as the
        // concrete client class (not just the interface) also get CS0618/CS0619.
        ObsoleteRendering.AppendAttribute(sb, op.Obsolete, indent: "    ");
        sb.Append("    public async ").Append(BuildReturnType(op, typeNames, resource)).Append(' ').Append(op.Name).Append("Async(");
        sb.Append(BuildParameterList(op, typeNames, resource));
        sb.AppendLine(")");
        sb.AppendLine("    {");

        var pathParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Path).ToList();
        var queryParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Query).ToList();

        var fullPath = Combine(resource.RoutePrefix, op.Path);
        // The emitter's own local steps aside for a parameter of the same name (CS0136), which
        // is what the parameter of a catch-all is usually called.
        var path = op.Parameters.Any(p => p.Name == "path") ? "__path" : "path";
        AppendPath(sb, path, fullPath, pathParams);

        if (queryParams.Count > 0)
        {
            sb.AppendLine("        var query = new global::System.Collections.Generic.List<string>();");
            foreach (var q in queryParams)
            {
                if (q.Type is ListTypeRef or ArrayTypeRef)
                {
                    AppendCollectionQueryPairs(sb, q, model);
                    continue;
                }

                var encode = BuildQueryEncodeExpression(q);
                if (q.IsNullable || !q.IsRequired)
                {
                    sb.Append("        if (").Append(q.Name).AppendLine(" is not null)");
                    sb.Append("            query.Add(\"").Append(q.Name).Append("=\" + ").Append(encode).AppendLine(");");
                }
                else
                {
                    sb.Append("        query.Add(\"").Append(q.Name).Append("=\" + ").Append(encode).AppendLine(");");
                }
            }
            sb.Append("        var url = query.Count > 0 ? ").Append(path).Append(" + \"?\" + string.Join(\"&\", query) : ").Append(path).AppendLine(";");
        }
        else
        {
            sb.Append("        var url = ").Append(path).AppendLine(";");
        }

        // A file is streamed: the response is handed over once its headers are in (ADR 0026).
        var completion = HasBinary(op) ? ", global::System.Net.Http.HttpCompletionOption.ResponseHeadersRead" : "";
        switch (op.Method)
        {
            case RestMethod.Get:
                sb.Append("        var response = await _http.GetAsync(url").Append(completion).AppendLine(", ct).ConfigureAwait(false);");
                break;
            case RestMethod.Delete when completion.Length > 0:
                sb.AppendLine("        var request = new global::System.Net.Http.HttpRequestMessage(global::System.Net.Http.HttpMethod.Delete, url);");
                sb.Append("        var response = await _http.SendAsync(request").Append(completion).AppendLine(", ct).ConfigureAwait(false);");
                break;
            case RestMethod.Delete:
                sb.AppendLine("        var response = await _http.DeleteAsync(url, ct).ConfigureAwait(false);");
                break;
            case RestMethod.Post or RestMethod.Put or RestMethod.Patch when op.Form is not null:
                AppendFormContent(sb, op.Form);
                sb.Append("        var request = new global::System.Net.Http.HttpRequestMessage(").Append(BuildHttpMethodExpression(op.Method)).AppendLine(", url) { Content = content };");
                sb.Append("        var response = await _http.SendAsync(request").Append(completion).AppendLine(", ct).ConfigureAwait(false);");
                break;
            case RestMethod.Post:
            case RestMethod.Put:
            case RestMethod.Patch:
                sb.Append("        var content = new global::System.Net.Http.ByteArrayContent(");
                if (op.Body is not null)
                    sb.Append("global::System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(body, _json)");
                else
                    sb.Append("global::System.Array.Empty<byte>()");
                sb.AppendLine(");");
                sb.AppendLine("        content.Headers.ContentType = new global::System.Net.Http.Headers.MediaTypeHeaderValue(\"application/json\");");
                sb.Append("        var request = new global::System.Net.Http.HttpRequestMessage(").Append(BuildHttpMethodExpression(op.Method)).AppendLine(", url) { Content = content };");
                sb.Append("        var response = await _http.SendAsync(request").Append(completion).AppendLine(", ct).ConfigureAwait(false);");
                break;
            case RestMethod.Head:
            case RestMethod.Options:
                sb.Append("        var request = new global::System.Net.Http.HttpRequestMessage(").Append(BuildHttpMethodExpression(op.Method)).AppendLine(", url);");
                sb.Append("        var response = await _http.SendAsync(request").Append(completion).AppendLine(", ct).ConfigureAwait(false);");
                break;
        }

        if (op.Responses.Count >= 2)
        {
            // Multi-status: read body first, then switch on status code. No EnsureSuccessStatusCode.
            // The local is named __body (matching the __seg_* convention for emitter-internal locals)
            // so it never collides with a request-body parameter named `body` (CS0136/CS0841).
            var unionName = BuildUnionTypeName(resource, op);
            // A file arm takes the response before anything reads the body as text (ADR 0026).
            foreach (var resp in op.Responses.Where(IsBinary))
            {
                sb.Append("        if ((int)response.StatusCode == ").Append(resp.StatusCode).Append(") return new ").Append(unionName).Append('.')
                  .Append(StatusCodeToCaseName(resp.StatusCode)).AppendLine("(await FileResponse.ReadAsync(response).ConfigureAwait(false));");
            }
            sb.AppendLine("        var __body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);");
            sb.AppendLine("        return (int)response.StatusCode switch");
            sb.AppendLine("        {");
            foreach (var resp in op.Responses.Where(r => !IsBinary(r)))
            {
                var caseName = StatusCodeToCaseName(resp.StatusCode);
                sb.Append("            ").Append(resp.StatusCode).Append(" => new ").Append(unionName).Append('.').Append(caseName).Append('(');
                if (IsLenientErrorArm(resp))
                {
                    // An error arm (ADR 0027) has a value only when the response carries the declared JSON (#154).
                    sb.Append("TryReadJson<").Append(BodyTypeExpression(resp, typeNames)).Append(IsValueTypeBody(resp, model) ? "?" : "")
                      .Append(">(response, __body, _json)");
                }
                else if (resp.BodyTypes.Count > 0)
                {
                    // An optional body (ADR 0017) is deserialized only when the response has one.
                    if (resp.IsBodyOptional)
                        sb.Append("string.IsNullOrEmpty(__body) ? null : ");
                    sb.Append("global::System.Text.Json.JsonSerializer.Deserialize<").Append(BodyTypeExpression(resp, typeNames)).Append(">(__body, _json)");
                    if (!resp.IsBodyOptional)
                        sb.Append('!');
                }
                sb.AppendLine("),");
            }
            sb.Append("            _ => new ").Append(unionName).AppendLine(".Unexpected((int)response.StatusCode, __body),");
            sb.AppendLine("        };");
        }
        else
        {
            // Single-status: keep original EnsureSuccessStatusCode + deserialization shape.
            sb.AppendLine("        response.EnsureSuccessStatusCode();");

            var returnType = BuildReturnType(op, typeNames, resource);
            if (returnType == "global::System.Threading.Tasks.Task")
            {
                // Void return — nothing more to do.
            }
            else if (IsBinary(op.Responses[0]))
            {
                // A file: the caller streams and disposes it (ADR 0026).
                sb.AppendLine("        return await FileResponse.ReadAsync(response).ConfigureAwait(false);");
            }
            else if (op.Responses[0].IsBodyOptional)
            {
                // Optional body (ADR 0017): an empty response yields null instead of throwing.
                sb.AppendLine("        var __body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);");
                sb.Append("        return string.IsNullOrEmpty(__body) ? null : global::System.Text.Json.JsonSerializer.Deserialize<")
                  .Append(BodyTypeExpression(op.Responses[0], typeNames)).AppendLine(">(__body, _json);");
            }
            else
            {
                // Task<T> — unwrap T, deserialize. A value type is read as T? so the null-body
                // check below still compiles (`??` needs a nullable left operand, #99).
                var innerType = returnType["global::System.Threading.Tasks.Task<".Length..^1];
                if (IsValueTypeBody(op.Responses[0], model))
                    innerType += "?";
                sb.AppendLine("        var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);");
                sb.Append("        return await global::System.Text.Json.JsonSerializer.DeserializeAsync<").Append(innerType)
                  .AppendLine(">(stream, _json, ct).ConfigureAwait(false)");
                sb.AppendLine("            ?? throw new global::System.InvalidOperationException(\"Server returned null body.\");");
            }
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
    ///   <item>A segment the server can do without is left out, with the "/" before it, when the
    ///   caller passes no value (#153).</item>
    /// </list>
    /// A placeholder without a path parameter stays as written.
    /// </summary>
    private static void AppendPath(StringBuilder sb, string local, string fullPath, IReadOnlyList<RestParameter> pathParams)
    {
        var path = new StringBuilder();
        var interpolated = false;
        foreach (var part in RouteTemplate.Parse(fullPath))
        {
            var p = pathParams.FirstOrDefault(x => RouteTemplate.Names(part, x.Name));
            if (p is null)
            {
                path.Append(EscapeForInterpolatedStringLiteral(part.Text));
                continue;
            }

            var value = BuildPathEncodeExpression(p, part.IsCatchAll);
            if (CanBeLeftOut(part, p))
            {
                var slash = path.Length > 0 && path[^1] == '/';
                if (slash)
                    path.Length--;
                value = $"{p.Name} is null ? string.Empty : {(slash ? "\"/\" + " : "")}{value}";
            }

            sb.Append("        var __seg_").Append(p.Name).Append(" = ").Append(value).AppendLine(";");
            path.Append("{__seg_").Append(p.Name).Append('}');
            interpolated = true;
        }

        // Without a hole the path is a plain literal, so its braces are not doubled.
        sb.Append("        var ").Append(local).Append(" = ");
        if (interpolated)
            sb.Append("$\"").Append(path).Append('"');
        else
            sb.Append('"').Append(EscapeForStringLiteral(fullPath)).Append('"');
        sb.AppendLine(";");
    }

    /// <summary>
    /// True for an optional, default-valued or catch-all placeholder whose parameter the caller
    /// may leave empty: the route matches without that segment.
    /// </summary>
    private static bool CanBeLeftOut(RoutePart part, RestParameter p)
        => (part.IsOptional || part.HasDefault || part.IsCatchAll) && (p.IsNullable || !p.IsRequired);

    private static string BuildPathEncodeExpression(RestParameter p, bool isCatchAll)
    {
        const string Escape = "global::System.Uri.EscapeDataString";
        var isString = p.Type is PrimitiveRef { Kind: PrimitiveKind.String };
        if (isCatchAll && isString)
            return $"string.Join(\"/\", global::System.Linq.Enumerable.Select({p.Name}.Split('/'), __s => {Escape}(__s)))";

        // A parameter typed nullable in the signature (T?) has no ToString(IFormatProvider);
        // Convert.ToString formats every type with the invariant culture.
        if (!isString && (p.IsNullable || !p.IsRequired))
            return $"{Escape}(global::System.Convert.ToString({p.Name}, global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)";

        // Note: Guid.ToString() is culture-invariant, so no CultureInfo needed.
        return p.Type switch
        {
            PrimitiveRef prim when prim.Kind == PrimitiveKind.String
                => $"{Escape}({p.Name})",
            PrimitiveRef prim when prim.Kind == PrimitiveKind.Guid
                => $"{Escape}({p.Name}.ToString())",
            PrimitiveRef
                => $"{Escape}({p.Name}.ToString(global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)",
            _ => $"{Escape}({p.Name}?.ToString() ?? string.Empty)",
        };
    }

    private static void AppendCollectionQueryPairs(StringBuilder sb, RestParameter q, Model model)
    {
        // Collection query params encode as one repeated key=value pair per element
        // (?k=a&k=b) — ASP.NET Core's default collection binding expects repeated keys
        // and does NOT split comma-joined values. The previous fallback called
        // ToString() on the collection itself, emitting the CLR type name.
        // A null (guarded) or empty collection contributes no pairs.
        var (element, elementNullable) = q.Type switch
        {
            ListTypeRef list => (list.Element, list.ElementNullable),
            ArrayTypeRef arr => (arr.Element, arr.ElementNullable),
            _ => throw new InvalidOperationException($"Not a collection-typed parameter: {q.Name}"),
        };
        var encode = BuildQueryElementEncodeExpression(element, elementNullable, model);

        if (q.IsNullable || !q.IsRequired)
        {
            sb.Append("        if (").Append(q.Name).AppendLine(" is not null)");
            sb.Append("            foreach (var __item in ").Append(q.Name).AppendLine(")");
            sb.Append("                query.Add(\"").Append(q.Name).Append("=\" + ").Append(encode).AppendLine(");");
        }
        else
        {
            sb.Append("        foreach (var __item in ").Append(q.Name).AppendLine(")");
            sb.Append("            query.Add(\"").Append(q.Name).Append("=\" + ").Append(encode).AppendLine(");");
        }
    }

    private static string BuildQueryElementEncodeExpression(TypeRef element, bool elementNullable, Model model)
    {
        // Mirrors BuildQueryEncodeExpression, applied to the loop variable __item.
        // Enum elements use ToString() — the same casing the single-value fallback path
        // uses; ASP.NET Core binds enum names case-insensitively. Enums are non-nullable
        // value types, so the reference-type fallback (`?.`) would not compile for them.
        return element switch
        {
            PrimitiveRef prim when prim.Kind == PrimitiveKind.String
                => elementNullable
                    ? "global::System.Uri.EscapeDataString(__item ?? string.Empty)"
                    : "global::System.Uri.EscapeDataString(__item)",
            PrimitiveRef prim when prim.Kind == PrimitiveKind.Guid
                => elementNullable
                    ? "global::System.Uri.EscapeDataString(__item?.ToString() ?? string.Empty)"
                    : "global::System.Uri.EscapeDataString(__item.ToString())",
            PrimitiveRef when elementNullable
                => "global::System.Uri.EscapeDataString(__item?.ToString(global::System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty)",
            PrimitiveRef
                => "global::System.Uri.EscapeDataString(__item.ToString(global::System.Globalization.CultureInfo.InvariantCulture))",
            NamedTypeRef named when IsEnumType(named, model) && !elementNullable
                => "global::System.Uri.EscapeDataString(__item.ToString())",
            _ => "global::System.Uri.EscapeDataString(__item?.ToString() ?? string.Empty)",
        };
    }

    private static bool IsEnumType(NamedTypeRef named, Model model)
        => model.Types.Any(t => t.Id == named.Target && t is EnumType);

    private static string BuildQueryEncodeExpression(RestParameter p)
    {
        // When the param is optional or explicitly nullable, the C# type is nullable (e.g. int?).
        // After the outer `is not null` guard the value is still typed as int?, so we use .Value
        // to call the IFormatProvider overload.
        var isNullableInSignature = p.IsNullable || !p.IsRequired;
        return p.Type switch
        {
            PrimitiveRef prim when prim.Kind == PrimitiveKind.String
                => $"global::System.Uri.EscapeDataString({p.Name})",
            PrimitiveRef when isNullableInSignature
                => $"global::System.Uri.EscapeDataString({p.Name}.Value.ToString(global::System.Globalization.CultureInfo.InvariantCulture))",
            PrimitiveRef
                => $"global::System.Uri.EscapeDataString({p.Name}.ToString(global::System.Globalization.CultureInfo.InvariantCulture))",
            _ => $"global::System.Uri.EscapeDataString({p.Name}?.ToString() ?? string.Empty)",
        };
    }

    private static string BuildHttpMethodExpression(RestMethod method) => method switch
    {
        // HttpMethod.Patch does not exist on netstandard2.0 (added in .NET Core 2.1) —
        // construct the method by name so the generated client compiles on all TFMs.
        RestMethod.Patch => "new global::System.Net.Http.HttpMethod(\"PATCH\")",
        _ => "global::System.Net.Http.HttpMethod." + method,
    };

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
            .Select(f => FormFieldType(f, typeNames) + " " + FormMemberName(f.Name) + (IsMandatory(f) ? "" : " = null"));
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

    /// <summary>A form key as a C# member name: <c>file</c> → <c>File</c>, <c>x-trace</c> → <c>XTrace</c>.</summary>
    private static string FormMemberName(string key)
    {
        var parts = NonIdentifierChars.Split(key).Where(p => p.Length > 0);
        var name = string.Concat(parts.Select(p => char.ToUpperInvariant(p[0]) + p[1..]));
        return name.Length == 0 || char.IsDigit(name[0]) ? "_" + name : name;
    }

    /// <summary>Builds the multipart content: one part per form key, in declaration order; a raw form as given.</summary>
    private static void AppendFormContent(StringBuilder sb, RestForm form)
    {
        if (form.IsRaw)
        {
            sb.AppendLine("        var content = form;");
            return;
        }

        sb.AppendLine("        var content = new global::System.Net.Http.MultipartFormDataContent();");
        foreach (var field in form.Fields)
        {
            var key = "\"" + field.Name + "\"";
            var value = "form." + FormMemberName(field.Name);
            var text = "new global::System.Net.Http.StringContent(FormValues.Format({0}))";
            switch (field.Type)
            {
                case BinaryRef:
                    sb.Append("        ").Append(value).Append(IsMandatory(field) ? "" : "?").Append(".AddTo(content, ").Append(key).AppendLine(");");
                    break;
                case ArrayTypeRef { Element: BinaryRef }:
                    sb.Append("        if (").Append(value).Append(" is not null) foreach (var __item in ").Append(value)
                      .Append(") __item.AddTo(content, ").Append(key).AppendLine(");");
                    break;
                case ArrayTypeRef or ListTypeRef:
                    sb.Append("        if (").Append(value).Append(" is not null) foreach (var __item in ").Append(value)
                      .Append(") if (__item is not null) content.Add(").Append(string.Format(text, "__item")).Append(", ").Append(key).AppendLine(");");
                    break;
                default:
                    sb.Append("        ");
                    if (!IsMandatory(field))
                        sb.Append("if (").Append(value).Append(" is not null) ");
                    sb.Append("content.Add(").Append(string.Format(text, value)).Append(", ").Append(key).AppendLine(");");
                    break;
            }
        }
    }

    private static void AppendUnionRecord(StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames)
    {
        var unionName = BuildUnionTypeName(resource, op);
        sb.Append("public abstract record ").AppendLine(unionName);
        sb.AppendLine("{");
        foreach (var resp in op.Responses)
        {
            var caseName = StatusCodeToCaseName(resp.StatusCode);
            if (resp.BodyTypes.Count > 0)
                sb.Append("    public sealed record ").Append(caseName).Append('(')
                  // An error arm's value is nullable as well (ADR 0027): the response may not carry the JSON.
                  .Append(BodyTypeExpression(resp, typeNames)).Append(resp.IsBodyOptional || IsLenientErrorArm(resp) ? "?" : "")
                  .Append(" Value) : ").Append(unionName).AppendLine(";");
            else
                sb.Append("    public sealed record ").Append(caseName).Append(" : ").Append(unionName).AppendLine(";");
        }
        sb.Append("    public sealed record Unexpected(int Status, string Body) : ").Append(unionName).AppendLine(";");
        sb.AppendLine("}").AppendLine();
    }

    private static string BuildReturnType(RestOperation op, TypeNameResolver typeNames, RestResource? resource = null)
    {
        if (op.Responses.Count >= 2 && resource is not null)
            return $"global::System.Threading.Tasks.Task<{BuildUnionTypeName(resource, op)}>";
        var primary = op.Responses.FirstOrDefault();
        if (primary is null || primary.BodyTypes.Count == 0)
            return "global::System.Threading.Tasks.Task";
        return $"global::System.Threading.Tasks.Task<{BodyValueType(primary, typeNames)}>";
    }

    /// <summary>
    /// The body's type. Several merged bodies (ADR 0017) have no common C# type, so they fall
    /// back to <c>JsonElement</c>; the extractor has already warned about them.
    /// </summary>
    private static string BodyTypeExpression(RestResponse response, TypeNameResolver typeNames)
        => IsBinary(response) ? "FileResponse"
            : response.BodyTypes.Count == 1
                ? CSharpTypeRenderer.Render(response.BodyTypes[0], typeNames)
                : "global::System.Text.Json.JsonElement";

    /// <summary>A file arm (ADR 0026); a status that merged a file with other bodies is read as a file too.</summary>
    private static bool IsBinary(RestResponse response) => response.BodyTypes.Any(t => t is BinaryRef);

    /// <summary>
    /// A declared non-2xx arm with a JSON body (ADR 0027). Something in front of the backend can
    /// answer the same status without that JSON, so the value is nullable and read without throwing.
    /// </summary>
    private static bool IsLenientErrorArm(RestResponse response)
        => response.StatusCode is < 200 or >= 300 && response.BodyTypes.Count > 0 && !IsBinary(response);

    private static bool HasLenientErrorArm(RestResource resource)
        => resource.Operations.Any(op => op.Responses.Count >= 2 && op.Responses.Any(IsLenientErrorArm));

    private static bool HasBinary(RestOperation op) => op.Responses.Any(IsBinary);

    /// <summary>
    /// True when the body renders as a C# value type in the generated client: the primitives
    /// other than string/Uri/byte[]/object, enums, and the JsonElement fallback for several
    /// bodies. Records are always emitted as (reference-type) records.
    /// </summary>
    private static bool IsValueTypeBody(RestResponse response, Model model)
        => response.BodyTypes.Count != 1 || response.BodyTypes[0] switch
        {
            PrimitiveRef primitive => primitive.Kind is not (PrimitiveKind.String or PrimitiveKind.Uri or PrimitiveKind.Bytes or PrimitiveKind.Object),
            NamedTypeRef named => IsEnumType(named, model),
            _ => false,
        };

    /// <summary>The body's type as a value: nullable when the body is optional.</summary>
    private static string BodyValueType(RestResponse response, TypeNameResolver typeNames)
        => BodyTypeExpression(response, typeNames) + (response.IsBodyOptional ? "?" : "");

    private static string BuildParameterList(RestOperation op, TypeNameResolver typeNames, RestResource resource)
    {
        // Required parameters MUST precede optional ones, otherwise C# rejects the
        // signature (CS1737: optional parameters must appear after all required parameters).
        // Optional params are emitted with `= null` defaults, and the body is always
        // required, so it — like required path/query params — has to come before any
        // optional param. Emission order: required path → required query → body → optional
        // path (an optional route segment, #153) → optional query → ct = default LAST. The
        // method body references params by name, so this reordering does not affect path
        // substitution, the query list, or body serialization. Mirrors the TypeScript emitter's
        // ordering (TS1016).
        var parts = new List<string>();

        // Path params first (in the order they appear in the route template — keep parameter declaration order; ASP.NET aligns these).
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Path && x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        // Required query params (preserve declaration order).
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Query && x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        // Body or form, if any — always required.
        if (op.Body is not null)
            parts.Add(CSharpTypeRenderer.Render(op.Body.Type, typeNames) + " body");
        else if (op.Form is { IsRaw: true })
            parts.Add("global::System.Net.Http.MultipartFormDataContent form");
        else if (op.Form is not null)
            parts.Add(FormRecordName(resource, op) + " form");

        // Optional path params, then optional query params (preserve declaration order), before the CancellationToken.
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Path && !x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));
        foreach (var p in op.Parameters.Where(x => x.Location == RestParameterLocation.Query && !x.IsRequired))
            parts.Add(BuildParameterDecl(p, typeNames));

        parts.Add("global::System.Threading.CancellationToken ct = default");

        return string.Join(", ", parts);
    }

    private static string BuildParameterDecl(RestParameter p, TypeNameResolver typeNames)
    {
        var typeExpr = CSharpTypeRenderer.Render(p.Type, typeNames);
        // Mark nullable if explicitly nullable OR if optional — optional params default to null,
        // so the type must carry ? for value types as well.
        if (p.IsNullable || !p.IsRequired)
            typeExpr += "?";

        var decl = $"{typeExpr} {p.Name}";

        if (!p.IsRequired)
            decl += " = null";

        return decl;
    }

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
