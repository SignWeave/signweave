using SignWeave.Templating;
using System.Text;
using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Routing;

namespace SignWeave.Generators.TypeScript.Emitters;

internal static class RestClientEmitter
{
    public static IReadOnlyList<EmittedFile> Emit(Model model, GeneratorOptions options)
    {
        return new[]
        {
            EmitMainClient(model, options),
            EmitRuntime("runtime_http_adapter", "runtime/http-adapter.ts", options),
            // The adapter SignWeave ships (ADR 0034). It is a file of its own, so a project that
            // writes its adapter for another HTTP library never loads it.
            EmitRuntime("runtime_http_client", "runtime/http-client.ts", options),
        };
    }

    private static EmittedFile EmitMainClient(Model model, GeneratorOptions options)
    {
        // The schema's types under an alias where they are named like a global the file uses (#243)
        // or like a type of a params object, which the file declares (ADR 0044).
        var paramsObjects = new ParamsObjects(model);
        var typeNames = TypeNameResolver.For(model).ImportingInto(paramsObjects.Names);
        var body = BuildBody(model, typeNames, paramsObjects);
        var template = TemplateLoader.Load("rest_client");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["body"] = body;
        so["schema_import"] = BuildSchemaImport(model, typeNames);
        so["runtime_import"] = BuildRuntimeImport(model, typeNames);
        so["adapter_import"] = BuildAdapterImport(model);
        ctx.PushGlobal(so);

        return new EmittedFile("rest-client.ts", template.Render(ctx));
    }

    private static string BuildSchemaImport(Model model, TypeNameResolver typeNames)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var resource in model.Rest)
        {
            foreach (var op in resource.Operations)
            {
                // Only what a method's signature names: a cookie parameter is in none, and an
                // import for its type would be unused (TS6196 under noUnusedLocals).
                foreach (var p in op.Parameters.Where(p => p.Location is RestParameterLocation.Path or RestParameterLocation.Query or RestParameterLocation.Header))
                    CollectNamedTypes(p.Type, typeNames, names, TypeDirections.Sent);
                if (op.Body is not null)
                    CollectNamedTypes(op.Body.Type, typeNames, names, TypeDirections.Sent);
                foreach (var field in op.Form?.Fields ?? [])
                    CollectNamedTypes(field.Type, typeNames, names, TypeDirections.Sent);
                // An arm read by its content type names none of its bodies: it is unknown (#267).
                foreach (var body in op.Responses.Where(r => !ReadsUntyped(r)).SelectMany(r => r.BodyTypes))
                    CollectNamedTypes(body, typeNames, names, TypeDirections.Received);
            }
        }
        return names.Count > 0
            ? "import type { " + string.Join(", ", names.Select(TypeNameResolver.ImportOf)) + " } from \"./schema\";"
            : "";
    }

    internal static void CollectNamedTypes(TypeRef typeRef, TypeNameResolver typeNames, SortedSet<string> names, TypeDirections direction)
    {
        switch (typeRef)
        {
            case NamedTypeRef named:
                names.Add(typeNames.Resolve(named.Target, direction));
                foreach (var arg in named.TypeArguments)
                    CollectNamedTypes(arg, typeNames, names, direction);
                break;
            case ArrayTypeRef arr:
                CollectNamedTypes(arr.Element, typeNames, names, direction);
                break;
            case ListTypeRef list:
                CollectNamedTypes(list.Element, typeNames, names, direction);
                break;
            case MapTypeRef map:
                // The key is a string in TypeScript, whatever its type in C# (TypeRenderer).
                CollectNamedTypes(map.Value, typeNames, names, direction);
                break;
        }
    }

    /// <summary>
    /// The types of the runtime a client names: the adapter, the per-call options of every
    /// method, <c>FileResponse</c> where an operation answers with a file (ADR 0034), and the
    /// types of the arms its methods return (#292).
    /// </summary>
    private static string BuildAdapterImport(Model model)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal) { "HttpAdapter" };
        if (Callable(model).Any(op => op.Responses.Any(IsBinary)))
            names.Add("FileResponse");
        if (Callable(model).Any())
        {
            names.Add("RequestOptions");
            // What the function that reads the arms takes (#362), under an alias no C# name has:
            // a schema type named HttpResponse keeps its name.
            names.Add("HttpResponse as HttpResponse$");
        }
        // The types the methods' results name (#292). A schema type of the same name is
        // imported under an alias (TypeNameResolver.ClientGlobals).
        var typeNames = TypeNameResolver.For(model).ImportingInto();
        foreach (var op in Callable(model))
            names.UnionWith(Arms(op, typeNames, NumberWireFormat.Number).Select(a => a.Name));
        if (Callable(model).Any(TakesAnySuccessStatus))
            names.Add(SuccessStatusType);
        return "import type { " + string.Join(", ", names) + " } from \"./runtime/http-adapter\";";
    }

    private static EmittedFile EmitRuntime(string templateName, string path, GeneratorOptions options)
    {
        var template = TemplateLoader.Load(templateName);

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["expect_status_name"] = RuntimeNames.ExpectStatus;
        ctx.PushGlobal(so);

        return new EmittedFile(path, template.Render(ctx));
    }

    private static string BuildBody(Model model, TypeNameResolver typeNames, ParamsObjects paramsObjects)
    {
        var sb = new StringBuilder();
        var lookups = new EnumMemberLookups(model, typeNames);
        var fields = new QueryObjectFields(model);
        var numbers = model.Serialization.Rest.NumberFormat;

        foreach (var resource in model.Rest)
        {
            foreach (var op in resource.Operations)
                paramsObjects.AppendDeclaration(sb, resource, op, typeNames);
            AppendInterface(sb, resource, typeNames, paramsObjects, numbers);
            AppendWideInterface(sb, resource, typeNames, paramsObjects);
            AppendFactory(sb, resource, typeNames, paramsObjects, lookups, fields, numbers);
        }

        // The lookups the methods above call come first in the file.
        var declarations = new StringBuilder();
        lookups.AppendDeclarations(declarations);
        // Only in a client that needs it (#275), so the others stay as they were. No C# name
        // has a "$", so neither a parameter nor a schema type can have its name.
        if (UsesNonEmpty(model))
            declarations.Append(NonEmptyDeclaration);
        // Only in a client that sends a dictionary (#290), and the form helper only where a form does.
        if (Dictionaries.Used(model, inForm: null))
            declarations.Append(Dictionaries.EntriesDeclaration);
        if (Dictionaries.Used(model, inForm: true))
            declarations.Append(Dictionaries.AppendAllDeclaration);
        if (HasOperations(model))
            declarations.Append(UrlDeclarations);
        if (Callable(model).Any())
            declarations.Append(WithUrlDeclaration);
        if (model.Rest.Any(r => r.Operations.Any(op => op.IsStreaming)))
            declarations.Append(UrlOnlyDeclaration);
        return declarations.Append(sb).ToString();
    }

    private static void AppendInterface(StringBuilder sb, RestResource resource, TypeNameResolver typeNames, ParamsObjects paramsObjects, NumberWireFormat numbers)
    {
        sb.Append("export interface ").Append(resource.Name).AppendLine("Client {");
        foreach (var op in Callable(resource))
        {
            DocComments.Append(sb, WithRenameNote(resource, op), op.Obsolete, indent: "    ");
            sb.Append("    ").Append(TsSyntax.MethodSignatureName(ClientMethodName(resource, op))).Append('(');
            sb.Append(BuildParameterList(op, typeNames, paramsObjects));
            sb.Append("): Promise<");
            sb.Append(BuildReturnType(op, typeNames, numbers));
            sb.AppendLine(">;");
        }
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>The operations a client can call: all but those that stream their response (#268).</summary>
    private static IEnumerable<RestOperation> Callable(RestResource resource) => resource.Operations.Where(op => !op.IsStreaming);

    /// <summary>Whether the model has an operation, and with it a member with url (#272).</summary>
    private static bool HasOperations(Model model) => model.Rest.Any(r => r.Operations.Count > 0);

    /// <summary>The operations of the model a client can call.</summary>
    private static IEnumerable<RestOperation> Callable(Model model) => model.Rest.SelectMany(Callable);

    /// <summary>
    /// The interface the factory returns (#272): the client's interface, in which every method
    /// also has <c>url</c>, and a member for each operation the client cannot call, which has
    /// <c>url</c> only. A function with a property is a function, so the result goes wherever
    /// the client's interface is expected; a fake of the client's interface is no such client.
    /// </summary>
    private static void AppendWideInterface(StringBuilder sb, RestResource resource, TypeNameResolver typeNames, ParamsObjects paramsObjects)
    {
        var name = resource.Name + "Client";
        // What url is, is said once at the top of the file (UrlNote).
        sb.Append("/** ").Append(name).Append(" with url on each operation: what create").Append(name).AppendLine(" returns. */");
        sb.Append("export interface ").Append(name).Append("WithUrls extends ").Append(name).AppendLine(" {");
        foreach (var op in resource.Operations)
        {
            var method = ClientMethodName(resource, op);
            // A method's member shows the doc of the client interface's method, which it overrides,
            // on hover and in completion. A deprecation is not inherited, so an obsolete method
            // repeats its doc. A streaming operation is not in that interface: it has a doc of its own.
            var doc = WithRenameNote(resource, op);
            if (op.IsStreaming)
                DocComments.Append(sb, (string.IsNullOrWhiteSpace(doc) ? "" : doc.TrimEnd() + " ") + StreamingNote, op.Obsolete, indent: "    ");
            else if (op.Obsolete is not null)
                DocComments.Append(sb, doc, op.Obsolete, indent: "    ");
            var url = "{ url(" + BuildUrlParameterList(op, typeNames, paramsObjects) + "): string }";
            sb.Append("    ").Append(TsSyntax.Key(method)).Append(": ")
              .Append(op.IsStreaming ? url : name + "[" + Quoted(method) + "] & " + url).AppendLine(";");
        }
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>What the member of an operation that streams says about itself (#272).</summary>
    private const string StreamingNote = "The operation streams its response, which the client cannot read: it has url only, for an EventSource or a fetch of your own.";

    /// <summary>
    /// The name of the constant that says which operation a request belongs to (#266):
    /// <c>operation$&lt;controller&gt;$&lt;method&gt;</c>. No C# name has a <c>$</c>, so neither a
    /// parameter nor a schema type nor another operation's constant can have it.
    /// </summary>
    private static string OperationConstant(RestResource resource, RestOperation op)
        => "operation$" + ClientEntry.MemberName(resource.Name) + "$" + ClientMethodName(resource, op);

    /// <summary>
    /// The operations' constants, in front of the factory: the controller as the entry point
    /// names its client (<c>rest.orders</c>), the action as the method is called, and whether the
    /// operation is anonymous, which is when the IR has no authorization for it. One frozen object per
    /// operation, made once, which every request of it passes on.
    /// </summary>
    private static void AppendOperations(StringBuilder sb, RestResource resource)
    {
        // A member that is never sent needs none (#272).
        if (!Callable(resource).Any())
            return;
        foreach (var op in Callable(resource))
        {
            sb.Append("const ").Append(OperationConstant(resource, op)).Append(" = Object.freeze({ controller: ")
              .Append(Quoted(ClientEntry.MemberName(resource.Name))).Append(", action: ").Append(Quoted(ClientMethodName(resource, op)))
              .Append(", anonymous: ").Append(op.Authorization is null ? "true" : "false").AppendLine(" });");
        }
        sb.AppendLine();
    }

    private static void AppendFactory(
        StringBuilder sb, RestResource resource, TypeNameResolver typeNames, ParamsObjects paramsObjects, EnumMemberLookups lookups, QueryObjectFields fields,
        NumberWireFormat numbers)
    {
        AppendOperations(sb, resource);
        foreach (var op in resource.Operations)
        {
            AppendTarget(sb, resource, op, typeNames, paramsObjects, lookups, fields);
            if (!op.IsStreaming)
                AppendReader(sb, resource, op, typeNames, numbers);
        }

        var name = resource.Name + "Client";
        sb.Append("export function create").Append(name).Append("(adapter: HttpAdapter): ").Append(name).AppendLine("WithUrls {");

        // A method parameter named "adapter" hides the factory's; such a method reaches it
        // under a second name (#162).
        var adapterAlias = RestMethodNames.AdapterAlias(resource);
        if (adapterAlias is not null)
            sb.Append("    const ").Append(adapterAlias).Append(" = ").Append(RestMethodNames.FactoryAdapter).AppendLine(";");

        // The methods, as the client's interface has them; then each with its url (#272).
        if (Callable(resource).Any())
        {
            sb.Append("    const ").Append(Methods).Append(": ").Append(name).AppendLine(" = {");
            foreach (var op in Callable(resource))
            {
                var names = new RestMethodNames(op, RestMethodNames.HidesAdapter(op) ? adapterAlias! : RestMethodNames.FactoryAdapter);
                sb.Append("        async ").Append(ClientMethodName(resource, op)).Append('(');
                sb.Append(BuildParameterList(op, typeNames, paramsObjects));
                sb.Append("): Promise<").Append(BuildReturnType(op, typeNames, numbers)).AppendLine("> {");
                AppendOperationBody(sb, resource, op, typeNames, paramsObjects, names, lookups, fields);
                sb.AppendLine("        },");
            }
            sb.AppendLine("    };");
        }

        // No method parameter is in scope here, so "adapter" is always the factory's.
        sb.AppendLine("    return {");
        foreach (var op in resource.Operations)
        {
            var method = ClientMethodName(resource, op);
            var target = TargetFunction(resource, op);
            sb.Append("        ").Append(TsSyntax.LiteralPropertyKey(method)).Append(": ")
              .Append(op.IsStreaming ? $"urlOnly$(adapter, {target})" : $"withUrl$({Methods}{Access(method)}, adapter, {target})").AppendLine(",");
        }
        sb.AppendLine("    };").AppendLine("}").AppendLine();
    }

    /// <summary>
    /// What the file says once about url (#272), in front of the first client, and the helpers
    /// that give a method or a streaming operation its url. They stay inside the file: the
    /// runtime's public surface does not grow. No C# name has a "$".
    /// </summary>
    private const string UrlDeclarations = """
        /*
         * Each create<Controller>Client returns <Controller>ClientWithUrls: the client, in which each
         * operation also has url. url takes what the method takes for the URL, in the method's order:
         * its route values, its query objects and its params without the header values. It gives the
         * URL the call would request, without sending anything. It encodes and checks the values as
         * the call does. The HTTP adapter's url puts the base URL in front; an adapter without it
         * gives the path and the query alone. An operation that streams its response cannot be called:
         * its member has url only.
         */

        /** The path and the query an operation's method sends. */
        type Target$ = { path: string; query?: Record<string, string | readonly string[] | undefined> };

        /** The URL of a target: what the adapter's url says, or the path and the query alone. */
        function url$(adapter: HttpAdapter, target: Target$): string {
            return adapter.url !== undefined ? adapter.url(target.path, target.query) : target.path + queryString(target.query);
        }


        """;

    /// <summary>The helper that gives a method its url (#272); only in a client that has a method.</summary>
    private const string WithUrlDeclaration = """
        /** A method with its url, which builds the path and the query as the method does. */
        function withUrl$<M extends object, A extends unknown[]>(method: M, adapter: HttpAdapter, target: (...args: A) => Target$): M & { url(...args: A): string } {
            return Object.assign(method, { url: (...args: A): string => url$(adapter, target(...args)) });
        }


        """;

    /// <summary>The helper of a member that has url only (#272); only in a client with a streaming operation.</summary>
    private const string UrlOnlyDeclaration = """
        /** The member of an operation the client cannot call: its url only. */
        function urlOnly$<A extends unknown[]>(adapter: HttpAdapter, target: (...args: A) => Target$): { url(...args: A): string } {
            return { url: (...args: A): string => url$(adapter, target(...args)) };
        }


        """;

    /// <summary>The factory's object of methods; no C# name has a <c>$</c>.</summary>
    private const string Methods = "methods$";

    /// <summary>
    /// The name of the function that reads an operation's arm from its response (#362):
    /// <c>read$&lt;controller&gt;$&lt;method&gt;</c>, which no C# name can have.
    /// </summary>
    private static string ReaderFunction(RestResource resource, RestOperation op)
        => "read$" + ClientEntry.MemberName(resource.Name) + "$" + ClientMethodName(resource, op);

    /// <summary>
    /// The function that reads an operation's arm from its response (#362): the switch over the
    /// statuses, outside the method, so the method returns every arm through one exit, handledArm$,
    /// which copies the handled mark of the response into the arm and adds its headers and the
    /// operation. It has no parameter but the response, so its own names never step aside for one
    /// of the method's.
    /// </summary>
    private static void AppendReader(StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames, NumberWireFormat numbers)
    {
        var names = new RestMethodNames(op with { Parameters = [] });
        sb.Append("async function ").Append(ReaderFunction(resource, op)).Append('(').Append(names.Response).Append(": HttpResponse$): Promise<")
          .Append(BuildReturnType(op, typeNames, numbers)).AppendLine("> {");
        AppendMultiStatusSwitch(sb, op, typeNames, names, numbers, "    ");
        sb.AppendLine("}").AppendLine();
    }

    /// <summary>
    /// The name of the function that builds an operation's path and query (#272):
    /// <c>target$&lt;controller&gt;$&lt;method&gt;</c>, which no C# name can have.
    /// </summary>
    private static string TargetFunction(RestResource resource, RestOperation op)
        => "target$" + ClientEntry.MemberName(resource.Name) + "$" + ClientMethodName(resource, op);

    /// <summary>
    /// The call of the operation's target function with the method's URL parameters. It gets the
    /// params object as the caller passed it, whose header values the function does not read.
    /// </summary>
    private static string TargetCall(RestResource resource, RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects)
        => TargetFunction(resource, op) + "(" + string.Join(", ", UrlParameters(op, typeNames, paramsObjects).Select(p => p.Name)) + ")";

    /// <summary>
    /// The method's parameters that form the URL (#272), in the order the method has them: the
    /// route values, the query objects and the params object. An object whose members go into a
    /// form (#230) is none of them.
    /// </summary>
    /// <remarks>
    /// The params object is here without its header values, as <c>Omit&lt;…Params, "key"&gt;</c>,
    /// and optional where only a header value makes it required; an object with header values alone
    /// is left out. Omit and not a type of its own: it says in an editor and in an error which
    /// type it is and what is missing from it, it keeps the members' documentation, and no second
    /// type has to be found for the same values. Not Pick, which would list what stays (ADR 0044).
    /// </remarks>
    private static IEnumerable<MethodParameter> UrlParameters(RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects)
    {
        foreach (var p in MethodParameters(op, typeNames, paramsObjects))
        {
            if (p.Source is { MembersInForm: false })
            {
                yield return p;
                continue;
            }

            var inQuery = p.Values.Where(v => v.Location == RestParameterLocation.Query).ToList();
            if (inQuery.Count == 0)
                continue;
            var headers = p.Values.Where(v => v.Location == RestParameterLocation.Header).Select(v => Quoted(v.Name)).ToList();
            yield return p with
            {
                Type = headers.Count == 0 ? p.Type : $"Omit<{p.Type}, {string.Join(" | ", headers)}>",
                IsOptional = inQuery.All(v => !v.IsRequired),
            };
        }
    }

    /// <summary>The parameter list of an operation's url: its URL parameters, declared as the method declares them.</summary>
    private static string BuildUrlParameterList(RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects)
        => ParameterList(UrlParameters(op, typeNames, paramsObjects));

    /// <summary>
    /// The function that builds the path and the query of an operation (#272), which its method
    /// sends and its url hands out, so the two cannot differ. It encodes the values and refuses
    /// what can be no route value or query (ADR 0030, #275) for both.
    /// </summary>
    private static void AppendTarget(
        StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects, EnumMemberLookups lookups,
        QueryObjectFields fields)
    {
        var names = new RestMethodNames(op);
        var pathParams = op.Parameters.Where(p => IsPathValue(p)).ToList();
        // An object whose members go into a form (#230) is no part of the query.
        var queryParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Query && !p.MembersInForm).ToList();
        var pathExpr = BuildPathExpression("/" + Combine(resource.RoutePrefix, op.Path), pathParams, names, new HashSet<string>(), lookups);

        sb.Append("function ").Append(TargetFunction(resource, op)).Append('(').Append(BuildUrlParameterList(op, typeNames, paramsObjects)).AppendLine(") {");
        // A query object none of whose members can be sent is a parameter the function never
        // reads, which a consumer's compiler may refuse (noUnusedParameters).
        foreach (var q in queryParams.Where(q => q.QueryMembers is { Count: 0 }))
            sb.Append("    void ").Append(names.Parameter(q)).AppendLine(";");
        sb.AppendLine("    return {");
        sb.Append("        path: ").Append(pathExpr).AppendLine(",");
        if (queryParams.Count > 0)
        {
            const string indent = "            ";
            sb.AppendLine("        query: {");
            foreach (var q in queryParams)
            {
                if (q.QueryMembers is { } members)
                {
                    // A query object (ADR 0031): one entry per member, none under its own name.
                    AppendQueryMembers(sb, members, q.Type, names.Parameter(q), names.Parameter(q), lookups, fields, indent);
                    continue;
                }

                if (q.Type is MapTypeRef map)
                {
                    // A dictionary (#290): its indexed pairs, spread into the query.
                    var missing = Dictionaries.Missing(isParameter: true, q.IsRefusedWithoutKey);
                    sb.Append(indent).Append("...").Append(Dictionaries.Entries(Quoted(q.BinderName ?? q.Name), names.Value(q), map, missing, lookups)).AppendLine(",");
                    continue;
                }

                sb.Append(indent).Append(Key(q.BinderName ?? q.Name)).Append(": ");
                sb.Append(QueryValueExpression(q, names, lookups));
                sb.AppendLine(",");
            }
            sb.AppendLine("        },");
        }
        sb.AppendLine("    };").AppendLine("}").AppendLine();
    }

    private static void AppendOperationBody(
        StringBuilder sb, RestResource resource, RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects, RestMethodNames names,
        EnumMemberLookups lookups, QueryObjectFields fields)
    {
        var formObjects = op.Parameters.Where(p => p is { MembersInForm: true, QueryMembers.Count: > 0 }).ToList();

        // An object of form members none of which can be sent is a parameter the method never
        // reads, which a consumer's compiler may refuse (noUnusedParameters). A query object goes
        // to the target, which reads it.
        foreach (var q in op.Parameters.Where(q => q is { MembersInForm: true, QueryMembers.Count: 0 }))
            sb.Append("            void ").Append(names.Parameter(q)).AppendLine(";");

        if (op.Form is { IsRaw: false } form)
            AppendFormData(sb, form, names, lookups, fields);

        // An object's members as form fields, under the keys of a query object (#230): into the
        // form the operation has, or one of their own. A form without a part is no body:
        // ASP.NET Core refuses an empty multipart form.
        var formData = op.Form is { IsRaw: true } ? names.Form : names.FormData;
        if (formObjects.Count > 0)
        {
            if (op.Form is null)
                sb.AppendLine($"            const {formData} = new FormData();");
            foreach (var p in formObjects)
                AppendFormMembers(sb, p.QueryMembers!, p.Type, names.Parameter(p), formData, names, lookups, fields);
            if (op.Form is null)
            {
                sb.AppendLine($"            let {names.HasFormParts} = false as boolean;");
                sb.AppendLine($"            {formData}.forEach(() => {{ {names.HasFormParts} = true; }});");
            }
        }

        var response = names.Response;
        sb.Append("            const ").Append(response).Append(" = await ").Append(names.Adapter).Append(".request({");
        sb.AppendLine();
        // Which operation the request belongs to (#266), for the adapter's onUnauthorized and an adapter of one's own.
        sb.Append("                operation: ").Append(OperationConstant(resource, op)).AppendLine(",");
        sb.Append("                method: \"").Append(op.Method.ToString().ToUpperInvariant()).AppendLine("\",");
        // The path and the query, as the operation's url hands them out (#272).
        sb.Append("                ...").Append(TargetCall(resource, op, typeNames, paramsObjects)).AppendLine(",");

        // The header parameters (#240), behind the content type of a JSON body. Each is checked
        // when the request is built: what no header carries is refused before the adapter is called.
        var headerParams = op.Parameters.Where(p => p.Location == RestParameterLocation.Header).ToList();
        // An optional body that is left out or null is no body, and then there is no content type (#337).
        string WhereGiven(string members) => $"...({names.Body} != null ? {{ {members} }} : {{}})";
        var contentType = op.Body is null ? null : "\"Content-Type\": \"" + op.Body.ContentType + "\"";
        var bodyMember = $"body: JSON.stringify({names.Body})";
        if (headerParams.Count > 0 || op.Body is { IsOptional: false })
        {
            var entries = headerParams
                .Select(h => $"...requestHeader({Quoted(h.Name)}, {Quoted(h.BinderName ?? h.Name)}, {QueryValueExpression(h, names, lookups)})")
                .ToList();
            if (contentType is not null)
                entries.Insert(0, op.Body!.IsOptional ? WhereGiven(contentType) : contentType);
            sb.Append("                headers: { ").Append(string.Join(", ", entries)).AppendLine(" },");
        }

        if (op.Body is { IsOptional: true })
        {
            sb.Append("                ").Append(WhereGiven(headerParams.Count > 0 ? bodyMember : $"headers: {{ {contentType} }}, {bodyMember}")).AppendLine(",");
        }
        else if (op.Body is not null)
        {
            sb.Append("                ").Append(bodyMember).AppendLine(",");
        }
        else if (op.Form is not null)
        {
            // No Content-Type: the platform sets multipart/form-data with its boundary (ADR 0026).
            sb.Append("                body: ").Append(op.Form.IsRaw ? names.Form : names.FormData).AppendLine(",");
        }
        else if (formObjects.Count > 0)
        {
            sb.AppendLine($"                ...({names.HasFormParts} ? {{ body: {formData} }} : {{}}),");
        }

        // The per-call options (ADR 0034). Without a signal the request has no such member:
        // an explicit undefined is not allowed under exactOptionalPropertyTypes.
        sb.AppendLine($"                ...({names.Options}?.signal && {{ signal: {names.Options}.signal }}),");

        sb.AppendLine("            });");

        // Every method returns a result (#292): the arms its operation declares and the catch-all arm,
        // with the handled mark of the response (#362) and the operation it answered (#406).
        sb.Append("            return handledArm$(").Append(response).Append(", await ").Append(ReaderFunction(resource, op)).Append('(').Append(response).Append("), ")
          .Append(OperationConstant(resource, op)).AppendLine(");");
    }

    /// <summary>
    /// The runtime values the client calls: the path helpers (path values), fileResponse (file
    /// arms), readUnexpected (the catch-all arm),
    /// requestHeader (header parameters), responseText and stringBody (success arms whose body is
    /// a string), tryReadJson (error arms with a JSON body) and tryReadString (error arms whose
    /// body is a string).
    /// </summary>
    private static string BuildRuntimeImport(Model model, TypeNameResolver typeNames)
    {
        var names = new List<string>();
        if (Callable(model).Any(NeedsDiscardBody))
            names.Add("discardBody");
        if (Callable(model).Any(op => op.Responses.Any(IsBinary)))
            names.Add("fileResponse");
        // Every method returns its arm through it (#362), under an alias no C# name has: a
        // parameter named handledArm keeps its name.
        if (Callable(model).Any())
            names.Add("handledArm as handledArm$");
        if (Callable(model).Any(TakesAnySuccessStatus))
            names.Add("isSuccessStatus");
        if (Callable(model).Any(op => op.Responses.Any(NeedsJsonBody)))
            names.Add("jsonBody");
        if (Callable(model).Any(op => op.Responses.Any(r => KeepsProblem(r, op))))
            names.Add("keepProblem");
        names.AddRange(PathHelpers(model, typeNames));
        // What the url of every operation writes its query with (#272).
        if (HasOperations(model))
            names.Add("queryString");
        if (Callable(model).Any())
            names.Add("readUnexpected");
        if (Callable(model).Any(op => op.Parameters.Any(p => p.Location == RestParameterLocation.Header)))
            names.Add("requestHeader");
        if (Callable(model).Any(op => op.Responses.Any(IsStringArm)))
            names.Add("responseText");
        if (Callable(model).Any(op => op.Responses.Any(a => IsStringArm(a) && !a.IsBodyNullable)))
            names.Add("stringBody");
        if (Callable(model).Any(op => op.Responses.Any(a => IsStringArm(a) && a.IsBodyNullable)))
            names.Add("stringBodyOrNull");
        if (Callable(model).Any(op => op.Responses.Any(a => IsLenientErrorArm(a) && a.Forms is null && !HasStringBody(a) && !HasUntypedBody(a) && !HasTextAmongBodies(a))))
            names.Add("tryReadJson");
        if (Callable(model).Any(op => op.Responses.Any(a => IsLenientErrorArm(a) && HasStringBody(a))))
            names.Add("tryReadString");
        if (Callable(model).Any(op => op.Method != RestMethod.Head && op.Responses.Any(ReadsUntyped)))
            names.Add("untypedBody");
        return names.Count == 0 ? "" : "import { " + string.Join(", ", names) + " } from \"./runtime/http-adapter\";";
    }

    /// <summary>
    /// A collection a query or a form has to carry (#275): a query and a form have no
    /// representation for an empty one, so the client refuses it before the request, as it
    /// refuses an empty path value.
    /// </summary>
    private const string NonEmptyDeclaration = """
        /**
         * A collection a query or a form has to carry, as it is. A query and a form have no
         * representation for an empty collection: its key would be missing, and the server refuses a
         * request without it. Throws a RangeError that names the collection for an empty one, and for
         * none at all, before the request is sent.
         */
        function nonEmpty$<T>(name: string, value: readonly T[] | null | undefined): readonly T[] {
            if (value == null || value.length === 0)
                throw new RangeError(`The collection '${name}' must not be empty: a query or a form has no representation for an empty one, and the server refuses a request without it.`);
            return value;
        }


        """;

    /// <summary>Whether a request of the model carries a collection that must not be empty (#275): a member of a query object, a form or an object sent as form fields.</summary>
    private static bool UsesNonEmpty(Model model)
    {
        static bool InMembers(IReadOnlyList<RestQueryMember> members)
            => members.Any(m => m.Members is { } nested ? InMembers(nested) : QueryObjectFields.MustNotBeEmpty(m));
        return Dictionaries.WithCollectionValues(model)
            || model.Rest.Any(r => r.Operations.Any(op =>
                op.Parameters.Any(p => (p.IsRefusedWithoutKey && p.Type is not MapTypeRef) || (p.QueryMembers is { } members && InMembers(members)))
                || (op.Form is { IsRaw: false } form && form.Fields.Any(f => MustNotBeEmpty(f) || (f.Members is { } members && InMembers(members))))));
    }

    /// <summary>The runtime helpers the path expressions of the model call (ADR 0030), in the order of the import.</summary>
    private static IEnumerable<string> PathHelpers(Model model, TypeNameResolver typeNames)
    {
        var helpers = new SortedSet<string>(StringComparer.Ordinal);
        var lookups = new EnumMemberLookups(model, typeNames);
        foreach (var resource in model.Rest)
        {
            foreach (var op in resource.Operations)
            {
                var pathParams = op.Parameters.Where(p => IsPathValue(p)).ToList();
                BuildPathExpression("/" + Combine(resource.RoutePrefix, op.Path), pathParams, new RestMethodNames(op), helpers, lookups);
            }
        }
        return helpers;
    }

    /// <summary>Whether an operation has the success of an action that says nothing about it, which takes every 2xx status (ADR 0040).</summary>
    private static bool TakesAnySuccessStatus(RestOperation op) => op.Responses.Any(r => r.TakesAnySuccessStatus);

    /// <summary>A file arm (ADR 0026); a status that merged a file with other bodies is read as a file too.</summary>
    private static bool IsBinary(RestResponse response) => response.BodyTypes.Any(t => t is BinaryRef);

    /// <summary>
    /// A declared non-2xx arm with a JSON body (ADR 0027). Something in front of the backend can
    /// answer the same status without that JSON, so the body is optional and read without throwing.
    /// </summary>
    private static bool IsLenientErrorArm(RestResponse response)
        => response.StatusCode is < 200 or >= 300 && response.BodyTypes.Count > 0 && !IsBinary(response);

    /// <summary>
    /// An arm whose body nobody declares (<c>unknown</c>): the placeholder of an untyped result
    /// (#267) and the value of a result class such as <c>OkObjectResult</c> or
    /// <c>BadRequestObjectResult</c> (#241). It is read by its content type (<c>untypedBody</c>).
    /// A success body declared as <c>object</c>, which has to be there, is JSON as declared.
    /// </summary>
    private static bool HasUntypedBody(RestResponse response)
        => response.BodyTypes is [PrimitiveRef { Kind: PrimitiveKind.Object }] && (response.IsBodyOptional || response.StatusCode is < 200 or >= 300);

    /// <summary>
    /// An arm read by its content type (<c>untypedBody</c>): one whose body nobody declares, and
    /// one of several bodies of which one nobody declares, which no client tells apart (#267).
    /// </summary>
    private static bool ReadsUntyped(RestResponse response)
        => HasUntypedBody(response)
            || (response.BodyTypes.Count > 1 && response.Forms is null && !IsBinary(response) && response.BodyTypes.Any(t => t is PrimitiveRef { Kind: PrimitiveKind.Object }));

    /// <summary>
    /// Whether the method returns without reading the body on some path (#267): an arm without a
    /// body, a single success without one, a 204 that is the null of an arm, an untyped body of a
    /// HEAD request. Such a body is let go of (<c>discardBody</c>). Not an error arm without a body,
    /// where <see cref="KeepsProblem"/> says so.
    /// </summary>
    private static bool NeedsDiscardBody(RestOperation op)
        => op.Responses.Any(r => (r.BodyTypes.Count == 0 && !KeepsProblem(r, op)) || AnswersNullWith204(r, op) || (op.Method == RestMethod.Head && HasUntypedBody(r)));

    /// <summary>
    /// An error arm without a body (#404): JSON the server answers with all the same is read for the
    /// problem of the <c>ApiError</c> (<c>keepProblem</c>). A HEAD request has no body.
    /// </summary>
    private static bool KeepsProblem(RestResponse response, RestOperation op)
        => response.StatusCode is < 200 or >= 300 && response.BodyTypes.Count == 0 && op.Method != RestMethod.Head;

    /// <summary>
    /// An arm whose body is a string (#232). The server writes it as text or as a JSON string,
    /// and for an MVC action the request's <c>Accept</c> decides which, so the client reads it
    /// by the response's content type.
    /// </summary>
    private static bool HasStringBody(RestResponse response)
        => response.BodyTypes is [PrimitiveRef { Kind: PrimitiveKind.String }];

    /// <summary>
    /// An arm of several bodies of which one is a string or of no declared type (#261), such as
    /// the action's <c>BadRequest&lt;string&gt;</c> joined with a global error type. A text body
    /// is one of them, so the client keeps the text where the response is no JSON.
    /// </summary>
    private static bool HasTextAmongBodies(RestResponse response)
        => response.BodyTypes.Count > 1 && response.BodyTypes.Any(t => t is PrimitiveRef { Kind: PrimitiveKind.String or PrimitiveKind.Object });

    /// <summary>A success arm whose body is a string; an error arm with one is read without throwing (ADR 0027).</summary>
    private static bool IsStringArm(RestResponse response)
        => response.StatusCode is >= 200 and < 300 && HasStringBody(response);

    /// <summary>
    /// The expression that reads the text of a success arm: with the charset the response
    /// names for a string, which may be text in any encoding; as UTF-8 for JSON.
    /// </summary>
    private static string ReadText(RestResponse resp, RestMethodNames names)
        => IsStringArm(resp) ? $"responseText({names.Response})" : $"{names.Response}.text()";

    /// <summary>
    /// The expression for a success arm's body, from the expression for the response's text.
    /// <list type="bullet">
    ///   <item>A string: text or JSON, as the response's content type says (#232).</item>
    ///   <item>A body that may be null (#246): no text is null, and so is the JSON <c>null</c>.</item>
    ///   <item>An optional body (ADR 0017) is parsed where the caller found text.</item>
    ///   <item>Any other body has to be there.</item>
    /// </list>
    /// </summary>
    private static string ParsedBody(RestResponse resp, string text, TypeNameResolver typeNames, RestMethodNames names, NumberWireFormat numbers)
    {
        if (IsStringArm(resp))
            return $"{(resp.IsBodyNullable ? "stringBodyOrNull" : "stringBody")}({names.Response}, {text})";
        if (resp.IsBodyNullable)
            return $"JSON.parse({text} || \"null\") as {SuccessBodyType(resp, typeNames, numbers)}";
        return resp.IsBodyOptional
            ? $"JSON.parse({text}) as {BodyTypeExpression(resp, typeNames, numbers)}"
            : $"jsonBody<{BodyTypeExpression(resp, typeNames, numbers)}>({names.Response}, {text})";
    }

    /// <summary>A success arm whose JSON body has to be there, which <c>jsonBody</c> reads.</summary>
    private static bool NeedsJsonBody(RestResponse resp)
        => resp.StatusCode is >= 200 and < 300 && resp.BodyTypes.Count > 0 && !IsBinary(resp) && !IsStringArm(resp) && !resp.IsBodyOptional && !resp.IsBodyNullable && resp.Forms is null && !ReadsUntyped(resp);

    /// <summary>The type of a success arm's body: with <c>null</c> where the body may be null (#246).</summary>
    private static string SuccessBodyType(RestResponse resp, TypeNameResolver typeNames, NumberWireFormat numbers)
        => BodyTypeExpression(resp, typeNames, numbers) + (resp.IsBodyNullable && resp.StatusCode is >= 200 and < 300 && !IsBinary(resp) ? " | null" : "");

    /// <summary>
    /// Whether a 204 is the null of this arm (#246): MVC answers a null value with 204 whatever
    /// status the action's result has, so the arm of the value has to take it. Not where the
    /// operation has an arm for 204 of its own.
    /// </summary>
    private static bool AnswersNullWith204(RestResponse resp, RestOperation op)
        => resp.IsBodyNullable && resp.StatusCode == 200 && resp.BodyTypes.Count > 0 && !IsBinary(resp) && op.Responses.All(r => r.StatusCode != 204);

    private static void AppendMultiStatusSwitch(StringBuilder sb, RestOperation op, TypeNameResolver typeNames, RestMethodNames names, NumberWireFormat numbers, string indent)
    {
        var response = names.Response;
        var inner = indent + "    ";
        // Each arm reads the body at most once, with the reader it needs (ADR 0026).
        sb.AppendLine($"{indent}switch ({response}.status) {{");
        foreach (var resp in op.Responses.Where(r => !r.TakesAnySuccessStatus))
        {
            sb.Append(inner).Append("case ").Append(resp.StatusCode).Append(": ").Append(ArmStatement(resp, op, typeNames, names, numbers, resp.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture))).AppendLine();
            // A null the server answers with 204 is the null of the arm that may be null (#246).
            if (AnswersNullWith204(resp, op))
                sb.Append($"{inner}case 204: discardBody({response}); return {{ status: ").Append(resp.StatusCode).AppendLine(", body: null };");
        }
        // The success of an action that says nothing about it (ADR 0040): every 2xx status the
        // other arms leave, with the status that arrived.
        sb.Append(inner).Append("default:");
        if (op.Responses.FirstOrDefault(r => r.TakesAnySuccessStatus) is { } anySuccess)
        {
            // The statement may be several, which the if has to hold as one block.
            var statement = ArmStatement(anySuccess, op, typeNames, names, numbers, $"{response}.status");
            sb.Append($" if (isSuccessStatus({response}.status)) ").Append(statement.StartsWith('{') ? statement : "{ " + statement + " }");
        }
        // The catch-all arm (ADR 0020): the text, and the parsed JSON when the response is JSON (#195).
        sb.AppendLine($" return readUnexpected({response});");
        sb.Append(indent).AppendLine("}");
    }

    // The statement of one arm. status is the arm's status as the statement writes it: a number,
    // or the response's status where the arm takes several (ADR 0040).
    private static string ArmStatement(RestResponse resp, RestOperation op, TypeNameResolver typeNames, RestMethodNames names, NumberWireFormat numbers, string status)
    {
        var (response, text, body) = (names.Response, names.Text, names.ErrorBody);
        // An arm without a body has none, whatever the server sends. JSON on an error status is read
        // for the problem of the ApiError alone (#404), and any other body is let go of (#267): that
        // of a success (a value behind [ProducesResponseType(201)]), and that of a HEAD request,
        // which has none whatever its headers say.
        if (KeepsProblem(resp, op))
            return $"await keepProblem({response}); return {{ status: {status} }};";
        if (resp.BodyTypes.Count == 0 || (op.Method == RestMethod.Head && HasUntypedBody(resp)))
            return $"discardBody({response}); return {{ status: {status} }};";
        if (resp.Forms is { } forms && !IsBinary(resp))
            return FormsStatement(resp, forms, typeNames, names);
        if (IsBinary(resp))
            return $"return {{ status: {status}, body: fileResponse({response}) }};";
        var type = BodyTypeExpression(resp, typeNames, numbers);
        // An error arm (ADR 0027) has a body only when the response carries the declared JSON (#151).
        // A string of an error arm is the text or a JSON string, as the content type says (#232).
        // A body of a type nobody declares (#241, #267), on a success or an error status: read by
        // its content type, as JSON, text or a file; an error arm reads it leniently (ADR 0027).
        if (ReadsUntyped(resp))
            return $"{{ const {body} = await untypedBody({response}, {(IsLenientErrorArm(resp) ? "true" : "false")}); return {body} === undefined ? {{ status: {status} }} : {{ status: {status}, body: {body} }}; }}";
        // Several bodies, one of them a string (#261): JSON where the response is JSON, which
        // makes a JSON string the string, and the text as it is otherwise.
        if (IsLenientErrorArm(resp) && HasTextAmongBodies(resp))
            return $"{{ const {body} = await readUnexpected({response}); return {body}.body ? {{ status: {status}, body: (\"json\" in {body} ? {body}.json : {body}.body) as {type} }} : {{ status: {status} }}; }}";
        if (IsLenientErrorArm(resp))
            return $"{{ const {body} = await {(HasStringBody(resp) ? "tryReadString(" : $"tryReadJson<{type}>(")}{response}); return {body} === undefined ? {{ status: {status} }} : {{ status: {status}, body: {body} }}; }}";
        // An optional body (ADR 0017) is parsed only when the response actually has one.
        return resp.IsBodyOptional
            ? $"{{ const {text} = await {ReadText(resp, names)}; return {text} ? {{ status: {status}, body: {ParsedBody(resp, text, typeNames, names, numbers)} }} : {{ status: {status} }}; }}"
            : $"return {{ status: {status}, body: {ParsedBody(resp, $"await {ReadText(resp, names)}", typeNames, names, numbers)} }};";
    }

    /// <summary>
    /// The query entries of a query object's members (ADR 0031): each under the key model
    /// binding reads, a nested object member by member.
    /// </summary>
    /// <param name="sb">Receives one line per value.</param>
    /// <param name="members">The members of the object.</param>
    /// <param name="owner">The object's type, whose interface names the properties.</param>
    /// <param name="guarded">The object as an optional chain, which is undefined when a link is missing.</param>
    /// <param name="plain">The object as a plain chain, for where the entry has checked that it is there.</param>
    /// <param name="lookups">The enum lookups of the file.</param>
    /// <param name="fields">Names the property of a member.</param>
    /// <param name="indent">What stands in front of each line.</param>
    private static void AppendQueryMembers(
        StringBuilder sb, IReadOnlyList<RestQueryMember> members, TypeRef owner, string guarded, string plain,
        EnumMemberLookups lookups, QueryObjectFields fields, string indent)
    {
        foreach (var member in members)
        {
            // Every link is optional: at run time the declared types guarantee nothing, and a
            // member that is null or undefined is left out, like a plain query value.
            var property = fields.PropertyName(owner, member.Field);
            var guardedValue = guarded + TsSyntax.OptionalAccess(property);
            var plainValue = plain + Access(property);
            if (member.Members is { } nested)
            {
                AppendQueryMembers(sb, nested, member.Type, guardedValue, plainValue, lookups, fields, indent);
                continue;
            }

            if (member.Type is MapTypeRef map)
            {
                // A dictionary (#290): its indexed pairs; a member that is not there adds nothing.
                sb.Append(indent).Append("...").Append(Dictionaries.Entries(Quoted(member.Key), guardedValue, map, Dictionaries.Missing(isParameter: false, false), lookups)).AppendLine(",");
                continue;
            }

            sb.Append(indent).Append(Key(member.Key)).Append(": ").Append(guardedValue).Append(" == null ? undefined : ");
            var element = FlatValues.ElementOf(member.Type);
            // A collection the server needs is refused empty before the request (#275).
            var collection = QueryObjectFields.MustNotBeEmpty(member) ? $"nonEmpty$({Quoted(member.Key)}, {plainValue})" : plainValue;
            sb.Append(element is null ? lookups.ValueText(member.Type, plainValue) : $"{collection}.map((v) => {lookups.ValueText(element, "v")})");
            sb.AppendLine(",");
        }
    }

    /// <summary>
    /// Appends the members of an object to a <c>FormData</c> (#230): what
    /// <see cref="AppendQueryMembers"/> writes into the query, as form fields under the same
    /// keys. A member that is null or undefined is left out, a collection is a repeated key.
    /// </summary>
    private static void AppendFormMembers(
        StringBuilder sb, IReadOnlyList<RestQueryMember> members, TypeRef owner, string holder, string data,
        RestMethodNames names, EnumMemberLookups lookups, QueryObjectFields fields)
    {
        foreach (var member in members)
        {
            // Every link is optional, as for the query: the declared types guarantee nothing at run time.
            var value = holder + TsSyntax.OptionalAccess(fields.PropertyName(owner, member.Field));
            if (member.Members is { } nested)
            {
                AppendFormMembers(sb, nested, member.Type, value, data, names, lookups, fields);
                continue;
            }

            var key = Quoted(member.Key);
            if (member.Type is MapTypeRef map)
            {
                // A dictionary (#290): its indexed pairs as fields; a member that is not there adds nothing.
                sb.AppendLine($"            appendAll$({data}, {Dictionaries.Entries(key, value, map, Dictionaries.Missing(isParameter: false, false), lookups)});");
                continue;
            }

            var element = FlatValues.ElementOf(member.Type);
            var each = names.FormValue;
            // The value is read once: an expression with ?. is not narrowed by a check of its own.
            // A collection the server needs is refused empty before the request (#275).
            var collection = QueryObjectFields.MustNotBeEmpty(member) ? $"({value} == null ? [] : nonEmpty$({key}, {value}))" : $"{value} ?? []";
            sb.AppendLine(element is null
                ? $"            for (const {each} of [{value}]) if ({each} != null) {data}.append({key}, {lookups.ValueText(member.Type, each)});"
                : $"            for (const {each} of {collection}) {data}.append({key}, {lookups.ValueText(element, each)});");
        }
    }

    /// <summary>
    /// A query or header value as the request carries it: read from the params object, undefined
    /// where it is not there.
    /// </summary>
    private static string QueryValueExpression(RestParameter p, RestMethodNames names, EnumMemberLookups lookups)
    {
        var (guarded, name) = (names.Value(p), names.CheckedValue(p));
        // Guard EVERY scalar query value uniformly against null AND undefined before String()-ing.
        // A non-nullable optional (`?:`) value that is undefined at runtime must drop out of the
        // query rather than serialize to the literal "undefined" (which produced ?limit=undefined
        // → HTTP 400). `== null` catches both null and undefined; the guarded `undefined` is omitted
        // by the adapter. Do NOT special-case by declared nullability or scalar type — String() on a
        // string is an identity no-op.
        //
        // Collection values encode as one entry per element (repeated key on the wire —
        // ?kind=a&kind=b): the adapter receives a string[] and appends key=value per element.
        // String(array) would comma-join (?kind=a,b), which ASP.NET Core's default collection
        // binding does NOT split — the server would bind null. Null/undefined drops the key.
        //
        // An enum is written by its C# member name, which is what model binding reads (#163).
        // A type without a rule throws here rather than being written as its String() (#290).
        var element = FlatValues.ElementOf(p.Type);
        if (element is not null)
            return p.IsRefusedWithoutKey
                ? $"{guarded} == null ? undefined : nonEmpty$({Quoted(p.BinderName ?? p.Name)}, {name}).map((v) => {lookups.ValueText(element, "v")})"
                : $"{guarded} == null ? undefined : {name}.map((v) => {lookups.ValueText(element, "v")})";
        return $"{guarded} == null ? undefined : {lookups.ValueText(p.Type, name)}";
    }

    /// <summary>
    /// The request path as a template literal, each placeholder replaced by its parameter's value.
    /// <list type="bullet">
    ///   <item>A value is percent-encoded (#152): unencoded, "../../me" or "x?y=1" would reach
    ///   another route or add a query.</item>
    ///   <item>A catch-all value is the rest of the path, so each segment is encoded and the "/"
    ///   between them stay (#153).</item>
    ///   <item>A segment the route matches without is left out, with the "/" before it, when the
    ///   caller passes no value (#153). That is only possible at the end of the path, so it is
    ///   left out only when every later segment is left out too (ADR 0030).</item>
    /// </list>
    /// A placeholder without a path parameter stays as written. Each runtime helper the
    /// expression calls is added to <paramref name="helpers"/>, for the import.
    /// </summary>
    private static string BuildPathExpression(
        string path, IReadOnlyList<RestParameter> pathParams, RestMethodNames names, ISet<string> helpers, EnumMemberLookups lookups)
    {
        var parts = RouteTemplate.Parse(path);
        RestParameter? ParameterOf(RoutePart part) => pathParams.FirstOrDefault(x => RouteTemplate.Names(part, PlaceholderOf(x)));
        var slots = RouteTemplate.Slots(parts, part => ParameterOf(part) is not null, part => MayHaveNoValue(part, ParameterOf(part)!));

        var sb = new StringBuilder("`");
        for (var i = 0; i < parts.Count; i++)
        {
            if (slots[i] is not { } slot)
            {
                sb.Append(parts[i].Text);
                continue;
            }

            // A placeholder nothing fills that the route matches without is never sent, and
            // neither is the "/" or the "." before it (#177).
            if (slot.IsLeftOutAlways)
            {
                if (sb[^1] == slot.Separator[0])
                    sb.Length--;
                continue;
            }

            // The runtime helpers encode the value and refuse one that can never be a route
            // value (ADR 0030). They get the parameter's name as the backend has it. Alone in
            // its segment a value could be a dot segment; next to other text it cannot.
            var p = ParameterOf(slot.Part)!;
            var helper = slot.Part.IsCatchAll ? "pathRest" : slot.CanBeDotSegment ? "pathSegment" : "pathPart";
            helpers.Add(helper);
            // An enum is written by its C# member name (#163), or by its number where the
            // placeholder's constraint lets only a number through.
            var value = $"{helper}(\"{p.Name}\", {lookups.Raw(p.Type, names.Value(p), slot.Part)}{(slot.Part.IsCatchAll && slot.StartsPath ? ", true" : "")})";
            if (!slot.CanBeLeftOut)
            {
                sb.Append("${").Append(value).Append('}');
                continue;
            }

            // What is left out with the value: the "/" before a segment, or the "." before a
            // placeholder that ends its segment behind a dot (#177).
            var separated = sb[^1] == slot.Separator[0];
            if (separated)
                sb.Length--;
            // A value for a later segment needs one here; then the helper refuses the missing one.
            helpers.Add("hasPathValue");
            var hasValue = string.Join(" || ", slot.Later.Select(later => ParameterOf(later)!).Prepend(p).Select(x => $"hasPathValue({names.Value(x)})"));
            sb.Append("${").Append(hasValue).Append(" ? ").Append(separated ? $"\"{slot.Separator}\" + " : "").Append(value).Append(" : \"\"}");
        }
        return sb.Append('`').ToString();
    }

    /// <summary>
    /// True for an optional, default-valued or catch-all placeholder whose parameter the caller
    /// may leave empty. Whether the segment can be left out then depends on where it stands
    /// (<see cref="RouteSlot.CanBeLeftOut"/>).
    /// </summary>
    private static bool MayHaveNoValue(RoutePart part, RestParameter p)
        => (part.IsOptional || part.HasDefault || part.IsCatchAll) && (p.IsNullable || !p.IsRequired);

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

    private static string BuildParameterList(RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects)
    {
        // The per-call options are the last parameter of every method (ADR 0034).
        var options = new MethodParameter(new RestMethodNames(op).Options, "RequestOptions", IsOptional: true);
        return ParameterList(MethodParameters(op, typeNames, paramsObjects).Append(options));
    }

    /// <summary>The parameters as a signature declares them.</summary>
    internal static string ParameterList(IEnumerable<MethodParameter> parameters)
        => string.Join(", ", parameters.Select(p => p switch
        {
            { IsOptional: true, IsBeforeRequired: true } => $"{p.Name}: {p.Type} | undefined",
            { IsOptional: true } => $"{p.Name}?: {p.Type}",
            _ => $"{p.Name}: {p.Type}",
        }));

    /// <summary>One parameter of a client method, without the per-call options: its name in the method, its type (with <c>| null</c> where it may be null), and whether it may be left out.</summary>
    internal sealed record MethodParameter(string Name, string Type, bool IsOptional)
    {
        /// <summary>The action's parameter it is: a route value or an object sent member by member. Null for the body, the form and the params object.</summary>
        public RestParameter? Source { get; init; }

        /// <summary>The values of the params object (ADR 0044), in the order of the action; empty for every other parameter.</summary>
        public IReadOnlyList<RestParameter> Values { get; init; } = [];

        /// <summary>
        /// For an optional parameter: a required one follows it, so TypeScript allows no <c>?</c>
        /// on it (TS1016). A call passes <c>undefined</c> for it then (#337).
        /// </summary>
        public bool IsBeforeRequired { get; init; }
    }

    /// <summary>
    /// The parameters of an operation's client method in the method's order, without the per-call
    /// options that always come last. The TanStack Query factories (ADR 0041) take the same, and
    /// so does url, without what is no part of the URL (<see cref="UrlParameters"/>).
    /// </summary>
    internal static IReadOnlyList<MethodParameter> MethodParameters(RestOperation op, TypeNameResolver typeNames, ParamsObjects paramsObjects)
    {
        // Required parameters MUST precede optional ones, otherwise TypeScript rejects the
        // signature (TS1016: "A required parameter cannot follow an optional parameter").
        // Order (ADR 0044): required route values, required query objects, the body or the form,
        // the params object if one of its members is required, then optional route values (an
        // optional route segment, #153), optional query objects, and the params object if none
        // is. The method maps the values by name, so the order affects neither the path nor the
        // query nor the body. An optional body (#337) keeps the place it has where it is
        // required: behind a required params object it would change places with it, and a call
        // written before could compile and mean something else.
        var parts = new List<MethodParameter>();
        // The interface and the factory method both get their names from here, so they agree (#162).
        var names = new RestMethodNames(op);
        void AddOwn(RestParameterLocation location, bool required)
            => parts.AddRange(op.Parameters
                .Where(p => p.Location == location && p.IsRequired == required && !ParamsObjects.IsMember(p))
                .Select(p => new MethodParameter(names.Parameter(p), ParameterType(p, typeNames), !required) { Source = p }));

        var values = op.Parameters.Where(ParamsObjects.IsMember).ToList();
        var paramsRequired = values.Any(p => p.IsRequired);
        void AddParams() => parts.Add(new(names.Params, paramsObjects.NameOf(op), !paramsRequired) { Values = values });

        AddOwn(RestParameterLocation.Path, required: true);
        AddOwn(RestParameterLocation.Query, required: true);
        if (op.Body is not null)
            parts.Add(new(names.Body, TypeRenderer.Render(op.Body.Type, typeNames, direction: TypeDirections.Sent) + (op.Body.IsOptional ? " | null" : ""), op.Body.IsOptional) { IsBeforeRequired = paramsRequired });
        else if (op.Form is not null)
            parts.Add(new(names.Form, FormType(op.Form, typeNames), false));
        if (paramsRequired)
            AddParams();

        AddOwn(RestParameterLocation.Path, required: false);
        AddOwn(RestParameterLocation.Query, required: false);
        if (values.Count > 0 && !paramsRequired)
            AddParams();
        return parts;
    }

    /// <summary>The type of the value a caller gives for an action's parameter, with <c>| null</c> where it may be null.</summary>
    internal static string ParameterType(RestParameter p, TypeNameResolver typeNames)
    {
        var type = TypeRenderer.Render(p.Type, typeNames, direction: TypeDirections.Sent);
        // A query object or a form object has only the keys model binding sets (#293).
        if (p.QueryMembers is not null)
            type = typeNames.SentMemberByMember(p.Type, type, p.QueryMembers);
        return type + (p.IsNullable ? " | null" : "");
    }

    /// <summary>The form parameter's type: an object with one member per form key, or FormData for a whole form.</summary>
    private static string FormType(RestForm form, TypeNameResolver typeNames)
    {
        if (form.IsRaw)
            return "FormData";
        // An optional field takes an explicit undefined, which is left out of the form like a
        // missing one (#262).
        // An object sent member by member has only the keys model binding sets (#293).
        var members = form.Fields.Select(f =>
            Key(f.Name) + (f.IsRequired ? ": " : "?: ")
            + (f.Members is null ? TypeRenderer.Render(f.Type, typeNames, direction: TypeDirections.Sent) : typeNames.SentMemberByMember(f.Type, TypeRenderer.Render(f.Type, typeNames, direction: TypeDirections.Sent), f.Members))
            + (f.IsNullable ? " | null" : "")
            + (f.IsRequired ? "" : " | undefined"));
        return "{ " + string.Join("; ", members) + " }";
    }

    private static void AppendFormData(StringBuilder sb, RestForm form, RestMethodNames names, EnumMemberLookups lookups, QueryObjectFields fields)
    {
        var (data, each) = (names.FormData, names.FormValue);
        // A form none of whose fields can be sent is a parameter the method never reads, which
        // a consumer's compiler may refuse (noUnusedParameters), as for a query object (#302).
        if (form.Fields.Count == 0)
            sb.AppendLine($"            void {names.Form};");
        sb.AppendLine($"            const {data} = new FormData();");
        foreach (var field in form.Fields)
        {
            // The form key, which may be behind the prefix of the DTO's parameter (#294).
            var key = Quoted(field.Key ?? field.Name);
            var value = names.Form + Access(field.Name);
            if (field.Members is { } members)
            {
                // An object, member by member under keys behind the field's name (#294).
                AppendFormMembers(sb, members, field.Type, value, data, names, lookups, fields);
                continue;
            }

            switch (field.Type)
            {
                case ArrayTypeRef { Element: BinaryRef }:
                    sb.AppendLine($"            for (const {each} of {value} ?? []) {data}.append({key}, {each});");
                    break;
                case ArrayTypeRef { Element: var element }:
                    sb.AppendLine($"            for (const {each} of {FormCollection(field, key, value)}) {data}.append({key}, {lookups.ValueText(element, each)});");
                    break;
                case ListTypeRef { Element: var element }:
                    sb.AppendLine($"            for (const {each} of {FormCollection(field, key, value)}) {data}.append({key}, {lookups.ValueText(element, each)});");
                    break;
                case MapTypeRef map:
                    // A dictionary (#290): its indexed pairs as fields. One that cannot be null is a
                    // parameter's, or a member the server makes empty without its key: none is sent empty.
                    // [BindRequired] on a parameter refuses even the empty one, which is refused here.
                    var missing = Dictionaries.Missing(isParameter: field.IsRefusedWithoutKey || (!field.IsNullable && !field.IsRequired), field.IsRefusedWithoutKey);
                    sb.AppendLine($"            appendAll$({data}, {Dictionaries.Entries(key, value, map, missing, lookups)});");
                    break;
                default:
                    // A file goes in as is (a File keeps its name); any other value as its string
                    // form, an enum by its C# member name (#163).
                    var item = field.Type is BinaryRef ? value : lookups.ValueText(field.Type, value);
                    if (!field.IsRequired || field.IsNullable)
                        sb.Append("            if (").Append(value).Append(" != null) ");
                    else
                        sb.Append("            ");
                    sb.AppendLine($"{data}.append({key}, {item});");
                    break;
            }
        }
    }

    /// <summary>
    /// The values of a form field that is a collection: none for a field that may be left out
    /// and has no value, and a field the server needs refused empty before the request (#275).
    /// </summary>
    private static string FormCollection(RestFormField field, string key, string value)
        => MustNotBeEmpty(field) ? $"nonEmpty$({key}, {value})" : $"{value} ?? []";

    /// <summary>A form field that is a collection of values the server refuses a form without (#275).</summary>
    private static bool MustNotBeEmpty(RestFormField field)
        => field.IsRefusedWithoutKey && field.Type is ArrayTypeRef { Element: not BinaryRef } or ListTypeRef;

    private static string Key(string name) => TsSyntax.Key(name);

    private static string Access(string name) => TsSyntax.Access(name);

    /// <summary>
    /// A key or a property name as a TypeScript string literal. A key is whatever an attribute
    /// of the backend says (<c>[FromQuery(Name = "a\"b")]</c>), so it is escaped (#209).
    /// </summary>
    private static string Quoted(string text) => TsSyntax.Quoted(text);

    /// <summary>
    /// Whether the parameter's value is written into the path: a path parameter, or a parameter
    /// that fills a placeholder no path parameter does (#209).
    /// </summary>
    private static bool IsPathValue(RestParameter p) => p.Location == RestParameterLocation.Path || p.FillsPlaceholder is not null;

    /// <summary>The name of the placeholder the parameter's value is written into.</summary>
    private static string PlaceholderOf(RestParameter p) => p.Location == RestParameterLocation.Path ? p.BinderName ?? p.Name : p.FillsPlaceholder!;

    /// <summary>
    /// What every method returns (#292): the union of its operation's arms and the catch-all arm,
    /// each named by the runtime's type of its shape.
    /// </summary>
    private static string BuildReturnType(RestOperation op, TypeNameResolver typeNames, NumberWireFormat numbers)
        => string.Join(" | ", Arms(op, typeNames, numbers).Select(a => a.Type));

    /// <summary>
    /// The body's type; several merged bodies (ADR 0017) become a union. Its numbers are as the
    /// REST options write them (ADR 0042): <paramref name="numbers"/>.
    /// </summary>
    private static string BodyTypeExpression(RestResponse response, TypeNameResolver typeNames, NumberWireFormat numbers)
        => IsBinary(response) ? "FileResponse" : string.Join(" | ", response.BodyTypes.Select(t => TypeRenderer.Render(t, typeNames, numbers: NumberKinds.For(t, numbers))));

    /// <summary>
    /// The arms of an operation's result, each as the runtime's type of its shape (#292) and
    /// that type's name, for the import. The types have the shapes the arms had inline
    /// before: a status that has several forms is one arm per form (ADR 0038), a body that may be
    /// missing is optional, and the catch-all arm (ADR 0020) comes last.
    /// </summary>
    private static IEnumerable<(string Name, string Type)> Arms(RestOperation op, TypeNameResolver typeNames, NumberWireFormat numbers)
    {
        foreach (var resp in op.Responses)
        {
            // The success of an action that says nothing about it takes every 2xx status (ADR 0040).
            var status = resp.TakesAnySuccessStatus ? SuccessStatusType : resp.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (resp.BodyTypes.Count == 0)
            {
                yield return (NoBodyArm, $"{NoBodyArm}<{status}>");
            }
            else if (resp.Forms is { } forms)
            {
                // Bodies a client tells apart (#269, ADR 0038): one member per form, named by
                // its kind, and one without a body where the body may be absent.
                foreach (var form in forms)
                    yield return (KindArm, $"{KindArm}<{status}, {KindOf(form, typeNames)}, {TypeRenderer.Render(form.Type, typeNames)}>");
                // A body that may be null (#246): the JSON null, or no body, is none of the forms.
                if (resp.IsBodyNullable && !IsLenientErrorArm(resp))
                    yield return (NullWithoutKindArm, $"{NullWithoutKindArm}<{status}>");
                if (resp.IsBodyOptional || IsLenientErrorArm(resp))
                    yield return (WithoutKindArm, $"{WithoutKindArm}<{status}>");
            }
            else if (ReadsUntyped(resp))
            {
                // Read by its content type (#267): anything, or nothing. A typed body next to one
                // nobody declares is no form of its own (SW2004 says so); its union with unknown is unknown.
                yield return (OptionalBodyArm, $"{OptionalBodyArm}<{status}, unknown>");
            }
            else
            {
                var arm = resp.IsBodyOptional || IsLenientErrorArm(resp) ? OptionalBodyArm : BodyArm;
                yield return (arm, $"{arm}<{status}, {SuccessBodyType(resp, typeNames, numbers)}>");
            }
        }
        // Catch-all (ADR 0020): its `status: number` overlaps every declared status, so checking
        // `status` alone can't narrow the union. The `unexpected` flag can: after
        // `if (!r.unexpected)`, `r.status` discriminates the declared arms. `body` is the
        // response's text whatever it is; `json` is there as well when the response says it is
        // JSON and the text parses (#195).
        yield return (UnexpectedArm, UnexpectedArm);
    }

    /// <summary>The runtime's type of a declared arm with a body (#292).</summary>
    private const string BodyArm = "ApiResponse";

    /// <summary>The runtime's type of a declared arm whose body may be missing.</summary>
    private const string OptionalBodyArm = "ApiResponseOptionalBody";

    /// <summary>The runtime's type of a declared arm without a body.</summary>
    private const string NoBodyArm = "ApiResponseNoBody";

    /// <summary>The runtime's type of one form of a status with several bodies (ADR 0038).</summary>
    private const string KindArm = "ApiResponseWithKind";

    /// <summary>The runtime's type of a status with several bodies, answered without one.</summary>
    private const string WithoutKindArm = "ApiResponseWithoutKind";

    /// <summary>The runtime's type of a success status with several bodies, answered with null.</summary>
    private const string NullWithoutKindArm = "ApiResponseNullWithoutKind";

    /// <summary>The runtime's type of the catch-all arm.</summary>
    private const string UnexpectedArm = "UnexpectedResponse";

    /// <summary>The runtime's type of every 2xx status, the status of a success nothing declares (ADR 0040).</summary>
    internal const string SuccessStatusType = "SuccessStatus";

    /// <summary>The <c>kind</c> of a body form (#269): the body's type as the client writes it, as a string literal.</summary>
    private static string KindOf(BodyForm form, TypeNameResolver typeNames) => TsSyntax.Quoted(TypeRenderer.Render(form.Type, typeNames));

    /// <summary>
    /// The statement of an arm whose bodies the client tells apart (#269, ADR 0038). The body is
    /// read once: a text that is no JSON is the string form's, if there is one; JSON is tested
    /// form by form. A form without a test, the last, takes what no test took; where every form
    /// has a test, a body that passes none is the catch-all arm's. An error arm reads leniently
    /// (ADR 0027): no body, no JSON or the JSON null is the arm without a body.
    /// </summary>
    private static string FormsStatement(RestResponse resp, IReadOnlyList<BodyForm> forms, TypeNameResolver typeNames, RestMethodNames names)
    {
        var (response, read, value) = (names.Response, names.ErrorBody, names.Text);
        var status = resp.StatusCode;
        var lenient = IsLenientErrorArm(resp);
        // A success body that may be null (#246) is null where the response has none, and for the JSON null.
        var isNull = resp.IsBodyNullable && !lenient ? $"return {{ status: {status}, body: null }};" : null;
        var empty = lenient || resp.IsBodyOptional
            ? $"return {{ status: {status} }};"
            : isNull ?? $"throw new SyntaxError(`The response has status ${{{response}.status}} and no body, where the operation declares one.`);";
        var text = forms.FirstOrDefault(f => f.Type is PrimitiveRef { Kind: PrimitiveKind.String });
        var notJson = text is not null
            ? $"return {{ status: {status}, kind: {KindOf(text, typeNames)}, body: {read}.body }};"
            : lenient ? $"return {{ status: {status} }};" : $"{value} = JSON.parse({read}.body) as unknown;";
        var sb = new StringBuilder();
        sb.Append($"{{ const {read} = await readUnexpected({response}); if (!{read}.body) {empty} ");
        sb.Append($"let {value}: unknown; if (\"json\" in {read}) {value} = {read}.json; else {notJson} ");
        sb.Append(lenient
            ? $"if ({value} === null) return {{ status: {status} }}; "
            : isNull is not null
                ? $"if ({value} === null) {isNull} "
                : $"if ({value} === null) throw new TypeError(\"The response is the JSON null, where the operation declares a body that is not nullable.\"); ");
        foreach (var form in forms)
        {
            var result = $"return {{ status: {status}, kind: {KindOf(form, typeNames)}, body: {value} as {TypeRenderer.Render(form.Type, typeNames)} }};";
            sb.Append(form.Test is { } test ? $"if ({Condition(test, value, response)}) {result} " : result + " ");
        }
        // Every form has a test of its own: a body that passes none is none of them, and is the
        // catch-all arm's, with its text and its JSON.
        if (forms[^1].Test is not null)
            sb.Append($"return {{ status: {response}.status, body: {read}.body, json: {value}, unexpected: true }}; ");
        return sb.Append('}').ToString();
    }

    /// <summary>The TypeScript condition of a body test (#269) on the parsed value.</summary>
    private static string Condition(BodyTest test, string value, string response)
    {
        var isObject = $"typeof {value} === \"object\" && {value} !== null && !Array.isArray({value})";
        return test switch
        {
            JsonKindTest kinds => string.Join(" || ", new (JsonKinds Kind, string Check)[]
                {
                    (JsonKinds.String, $"typeof {value} === \"string\""),
                    (JsonKinds.Number, $"typeof {value} === \"number\""),
                    (JsonKinds.Boolean, $"typeof {value} === \"boolean\""),
                    (JsonKinds.Object, $"({isObject})"),
                    (JsonKinds.Array, $"Array.isArray({value})"),
                }.Where(k => kinds.Kinds.HasFlag(k.Kind)).Select(k => k.Check)),
            // A member's name is compared whatever its case, as the server's serializer reads it.
            MemberTest member => $"{isObject} && Object.keys({value}).some((k) => k.toLowerCase() === {TsSyntax.Quoted(member.Member.ToLowerInvariant())})",
            MemberValuesTest values => $"{isObject} && Object.entries({value}).some(([k, v]) => k.toLowerCase() === {TsSyntax.Quoted(values.Member.ToLowerInvariant())} && ([{string.Join(", ", values.Strings.Select(TsSyntax.Quoted).Concat(values.Numbers.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))))}] as unknown[]).includes(v))",
            ProblemContentTypeTest => $"/^application\\/problem\\+json\\s*(;|$)/i.test({response}.headers.get(\"Content-Type\") ?? \"\")",
            _ => "false",
        };
    }

    /// <summary>
    /// The client method of an operation: its name with the first letter in lower case (#287).
    /// <c>then</c> is not used: it would make the client object a thenable that <c>await</c>
    /// calls. That method gets a trailing underscore, and more until no other method of the
    /// controller has the name; a method that is called so already keeps it. The request is the same.
    /// </summary>
    internal static string ClientMethodName(RestResource resource, RestOperation op)
    {
        var name = LowerFirst(op.Name);
        if (name != "then")
            return name;
        var taken = resource.Operations.Select(o => LowerFirst(o.Name)).ToHashSet(StringComparer.Ordinal);
        name = TsSyntax.NotThenable(name);
        while (taken.Contains(name))
            name += "_";
        return name;
    }

    /// <summary>The doc of an operation, with a note where its method has another name than the action (#287).</summary>
    private static string? WithRenameNote(RestResource resource, RestOperation op)
    {
        var name = ClientMethodName(resource, op);
        if (name == LowerFirst(op.Name))
            return op.XmlDoc;
        var note = $"Action {op.Name} of the backend. Named {name} here because a method then would make the client a thenable, which await calls.";
        return string.IsNullOrWhiteSpace(op.XmlDoc) ? note : op.XmlDoc.TrimEnd() + " " + note;
    }

    private static string LowerFirst(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
