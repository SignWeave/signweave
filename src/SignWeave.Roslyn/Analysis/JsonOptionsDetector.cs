using SignWeave.Core.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Config;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Walks Program.cs (and any other source) for the standard ASP.NET Core JSON
/// configuration patterns and extracts a <see cref="SerializationContext"/>.
/// Falls back to <see cref="NamingConvention.AsWritten"/> defaults plus warnings
/// when configuration is not statically detectable.
/// </summary>
internal static class JsonOptionsDetector
{
    /// <param name="compilation">The source compilation to scan for JSON registration patterns.</param>
    /// <param name="overrides">
    /// Optional <c>serialization</c> block from <c>signweave.yaml</c>. When
    /// <c>serialization.rest.propertyNaming</c> is set it overrides the detected
    /// REST property-naming policy (precedence: config override &gt; detector &gt;
    /// default) and suppresses the "no JSON registration" fallback warning for the
    /// REST surface. When <c>serialization.rest.enumNaming</c> is set it overrides the
    /// detected REST enum-naming policy with the same precedence, and additionally forces
    /// string (not numeric) enum emission — pinning a naming policy implies the enum is
    /// meant to be serialized as a string. When <c>serialization.rest.defaultIgnoreCondition</c>
    /// is set it overrides the detected <c>DefaultIgnoreCondition</c> (ADR 0033); it says
    /// nothing about names, so it does not suppress the fallback warning. The keys of
    /// <c>serialization.signalR</c> do the same for the hubs' options (#62).
    /// </param>
    public static (SerializationContext Context, IReadOnlyList<SignWeaveDiagnostic> Warnings) Detect(
        Compilation compilation,
        SerializationOverride? overrides = null)
    {
        var detection = DetectAll(compilation, overrides);
        return (detection.Context, detection.Warnings);
    }

    /// <summary>
    /// <see cref="Detect"/> plus the context of the HTTP JSON options
    /// (<c>Microsoft.AspNetCore.Http.Json.JsonOptions</c>), which serialize the responses of
    /// controller actions that return <c>IResult</c> (#138, ADR 0025). That context is null when
    /// no REST registration was found and none is pinned, because SW1001 already reports that.
    /// </summary>
    public static JsonDetection DetectAll(Compilation compilation, SerializationOverride? overrides = null)
    {
        var rest = new SurfaceFindings();
        var signalR = new SurfaceFindings();
        var http = new SurfaceFindings();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            var semanticModel = compilation.GetSemanticModel(tree);

            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member)
                    continue;

                var calleeName = member.Name.Identifier.ValueText;

                if (calleeName is "AddControllers" or "AddControllersWithViews" or "AddMvc")
                    rest.RegistrationFound = true;
                else if (calleeName == "AddSignalR")
                    signalR.RegistrationFound = true;
                else if (calleeName == "AddJsonOptions")
                {
                    rest.RegistrationFound = true;
                    AbsorbLambda(invocation, rest, semanticModel, compilation);
                }
                else if (calleeName == "AddJsonProtocol")
                {
                    signalR.RegistrationFound = true;
                    AbsorbLambda(invocation, signalR, semanticModel, compilation);
                }
                else if (calleeName == "ConfigureHttpJsonOptions" || ConfiguredJsonOptions(member, invocation, semanticModel) == HttpJsonOptions)
                {
                    http.RegistrationFound = true;
                    AbsorbLambda(invocation, http, semanticModel, compilation);
                }
                else if (ConfiguredJsonOptions(member, invocation, semanticModel) == MvcJsonOptions)
                {
                    // Configure<Microsoft.AspNetCore.Mvc.JsonOptions>(…) sets the options AddJsonOptions sets (#233).
                    rest.RegistrationFound = true;
                    AbsorbLambda(invocation, rest, semanticModel, compilation);
                }
            }
        }

        var warnings = new List<SignWeaveDiagnostic>();
        var restContext = BuildJsonContext(
            rest,
            "REST (AddJsonOptions)",
            RestKey,
            warnings,
            overrides?.Rest?.ResolvePropertyNaming(),
            overrides?.Rest?.ResolveEnumNaming(),
            overrides?.Rest?.ResolveDefaultIgnoreCondition());

        // The hubs' serializer has options of its own (#62, ADR 0036), with their own keys in
        // signweave.yaml. What is reported about them is about the hubs alone.
        var hubWarnings = new List<SignWeaveDiagnostic>();
        var signalRContext = BuildJsonContext(
            signalR,
            "SignalR (AddJsonProtocol)",
            SignalRKey,
            hubWarnings,
            overrides?.SignalR?.ResolvePropertyNaming(),
            overrides?.SignalR?.ResolveEnumNaming(),
            overrides?.SignalR?.ResolveDefaultIgnoreCondition());
        if (overrides?.SignalR?.ResolveEnumNaming() is null)
        {
            hubWarnings.AddRange(signalR.Unread
                .Select(w => w with
                {
                    Subject = w.Subject.Replace(RestKey, SignalRKey, StringComparison.Ordinal),
                    Message = w.Message.Replace(RestKey + ".", SignalRKey + ".", StringComparison.Ordinal),
                })
                .GroupBy(w => (w.Subject, w.Message))
                .Select(g => g.First()));
        }

        // The HTTP JSON options always exist; unconfigured they hold the web defaults
        // (camelCase properties, numeric enums), like the MVC options.
        // A policy of theirs that cannot be evaluated is not compared (SW1002 would claim a
        // difference nobody knows of): it is taken to be what the client is typed with, and
        // reported, unless AddJsonOptions has the same expression and is reported already.
        foreach (var (unreadable, restUnreadable, what) in new[]
        {
            (http.UnreadablePropertyPolicy, rest.UnreadablePropertyPolicy, "property naming policy"),
            (http.UnreadableEnumPolicy, rest.UnreadableEnumPolicy, "naming policy of the JsonStringEnumConverter"),
        })
        {
            if (unreadable is not null && unreadable != restUnreadable)
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.NamingPolicyUnreadable,
                    "serialization.rest",
                    $"The {what} of the HTTP JSON options (ConfigureHttpJsonOptions) is '{unreadable}', which cannot be evaluated from the source: "
                    + "only null and the members of JsonNamingPolicy are read. Controller actions that return IResult write their responses with "
                    + "these options; whether those match the client's types, which follow AddJsonOptions (or serialization.rest), is not checked. "
                    + "Configure both from one helper."));
            }
        }

        // The converters for one enum each (#233). The enumNaming override replaces the detection:
        // it makes every enum a string with its policy. A policy of the HTTP JSON options that
        // cannot be evaluated is taken to be what the client is typed with, as above.
        var restEnums = overrides?.Rest?.ResolveEnumNaming() is null
            ? rest.EnumConverters.ToDictionary(e => e.Key, e => e.Value.Naming, StringComparer.Ordinal)
            : [];
        var httpEnums = new Dictionary<string, NamingConvention>(StringComparer.Ordinal);
        foreach (var (enumName, converter) in http.EnumConverters.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (converter.UnreadablePolicy is null)
            {
                httpEnums[enumName] = converter.Naming;
                continue;
            }

            if (restEnums.TryGetValue(enumName, out var typedWith))
                httpEnums[enumName] = typedWith;
            if (rest.EnumConverters.GetValueOrDefault(enumName)?.UnreadablePolicy != converter.UnreadablePolicy)
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.NamingPolicyUnreadable,
                    enumName,
                    $"The naming policy of the JsonStringEnumConverter<{enumName}> in the HTTP JSON options (ConfigureHttpJsonOptions) is "
                    + $"'{converter.UnreadablePolicy}', which cannot be evaluated from the source: only null and the members of JsonNamingPolicy are read. "
                    + "Controller actions that return IResult write their responses with these options; whether those match the client's types, "
                    + "which follow AddJsonOptions (or serialization.rest), is not checked. Configure both from one helper."));
            }
        }

        // What was found and could not be read (SW1004), once where both option sets are
        // configured by the same code. The enumNaming override says what every enum is.
        if (overrides?.Rest?.ResolveEnumNaming() is null)
        {
            warnings.AddRange(rest.Unread.Concat(http.Unread)
                .GroupBy(w => (w.Subject, w.Message))
                .Select(g => g.First()));
        }

        var httpContext = rest.RegistrationFound || overrides?.Rest?.ResolvePropertyNaming() is not null || overrides?.Rest?.ResolveEnumNaming() is not null
            ? new JsonContext
            {
                PropertyNaming = http.UnreadablePropertyPolicy is not null ? restContext.PropertyNaming : http.PropertyNaming ?? NamingConvention.CamelCase,
                DefaultEnumNaming = http.UnreadableEnumPolicy is not null ? restContext.DefaultEnumNaming : http.EnumNaming ?? NamingConvention.AsWritten,
                StringEnumsEnabled = http.HasStringEnumConverter,
                DefaultIgnoreCondition = http.IgnoreCondition ?? IgnoreCondition.Never,
                IncludeFields = http.IncludeFields ?? false,
                IgnoreReadOnlyFields = http.IgnoreReadOnlyFields ?? false,
                IgnoreReadOnlyProperties = http.IgnoreReadOnlyProperties ?? false,
                NumberFormat = http.NumberFormat ?? NumberWireFormat.Number,
            }
            : null;

        var signalREnums = overrides?.SignalR?.ResolveEnumNaming() is null
            ? signalR.EnumConverters.ToDictionary(e => e.Key, e => e.Value.Naming, StringComparer.Ordinal)
            : [];

        return new JsonDetection(
            new SerializationContext { Rest = restContext, SignalR = signalRContext },
            [.. warnings, .. hubWarnings],
            httpContext,
            restEnums,
            httpEnums)
        {
            SignalREnumNaming = signalREnums,
            HubWarnings = hubWarnings,
            BothKnown = (rest.RegistrationFound || overrides?.Rest?.ResolvePropertyNaming() is not null || overrides?.Rest?.ResolveEnumNaming() is not null)
                && (signalR.RegistrationFound || overrides?.SignalR?.ResolvePropertyNaming() is not null || overrides?.SignalR?.ResolveEnumNaming() is not null),
        };
    }

    private const string RestKey = "serialization.rest";
    private const string SignalRKey = "serialization.signalR";

    private const string HttpJsonOptions = "Microsoft.AspNetCore.Http.Json.JsonOptions";
    private const string MvcJsonOptions = "Microsoft.AspNetCore.Mvc.JsonOptions";

    /// <summary>
    /// The JSON options type of <c>Configure&lt;T&gt;</c> or <c>PostConfigure&lt;T&gt;</c>:
    /// <see cref="HttpJsonOptions"/>, <see cref="MvcJsonOptions"/>, or null for any other call.
    /// The two types share the simple name, so the type argument is resolved semantically, with
    /// the written name as a fallback when the model can't bind it.
    /// </summary>
    private static string? ConfiguredJsonOptions(MemberAccessExpressionSyntax member, InvocationExpressionSyntax invocation, SemanticModel semanticModel)
    {
        if (member.Name is not GenericNameSyntax { Identifier.ValueText: "Configure" or "PostConfigure", TypeArgumentList.Arguments: [var typeArgument] })
            return null;

        if (semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { TypeArguments: [var resolved] })
            return resolved.ToDisplayString() is HttpJsonOptions or MvcJsonOptions ? resolved.ToDisplayString() : null;
        var written = typeArgument.ToString();
        return written.EndsWith("Http.Json.JsonOptions", StringComparison.Ordinal) ? HttpJsonOptions
            : written.EndsWith("Mvc.JsonOptions", StringComparison.Ordinal) ? MvcJsonOptions
            : null;
    }

    private static void AbsorbLambda(InvocationExpressionSyntax invocation, SurfaceFindings findings, SemanticModel semanticModel, Compilation compilation)
    {
        if (invocation.ArgumentList.Arguments.Count != 1)
            return;

        // The lambda's own body, then the helpers it delegates to (e.g. `o => ConfigureJson(o.X)`).
        // A call into the framework (`o.X.Converters.Add(…)`) is no helper and is not followed (#186).
        var converters = new List<ConverterOperation>();
        foreach (var body in ConfigurationLambda.BodiesWithCalls(invocation.ArgumentList.Arguments[0].Expression, semanticModel))
            AbsorbBody(body.Node, findings, ConfigurationLambda.ModelFor(body.Node, compilation), body, converters);

        // The converters in the order the code adds them: a helper's where its call stands.
        // The serializer asks them in the order of the list, and the first that takes a type
        // converts it, so the list is kept as the code leaves it (#233).
        foreach (var operation in converters.OrderBy(o => o.Position).ThenBy(o => o.Inner))
        {
            if (operation.Index is { } index)
                findings.Converters.Insert(Math.Min(index, findings.Converters.Count), operation.Converter);
            else
                findings.Converters.Add(operation.Converter);
        }
    }

    private static void AbsorbBody(
        SyntaxNode body, SurfaceFindings findings, SemanticModel? semanticModel, ConfigurationLambda.Body source, List<ConverterOperation> converters)
    {
        // Only what is set on the options that are being configured counts (#164): another
        // options object that the lambda builds or reaches says nothing about the server's.
        var configured = ConfiguredNames(body);
        bool IsConfigured(ExpressionSyntax receiver) => configured.Count == 0 || (Root(receiver) is { } root && configured.Contains(root));

        foreach (var assignment in body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is not MemberAccessExpressionSyntax target || !IsConfigured(target.Expression))
                continue;

            if (assignment.Left is MemberAccessExpressionSyntax leftMember
                && leftMember.Name.Identifier.ValueText == "PropertyNamingPolicy")
            {
                // The last assignment decides. One that cannot be evaluated is remembered, so
                // that it is reported instead of being taken for the framework default (#164).
                var read = TryReadJsonNamingPolicy(assignment.Right, out var naming);
                findings.PropertyNaming = naming;
                findings.UnreadablePropertyPolicy = read ? null : assignment.Right.ToString();
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "DefaultIgnoreCondition" }
                && TryReadIgnoreCondition(assignment.Right, out var condition))
            {
                findings.IgnoreCondition = condition;
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IncludeFields" })
            {
                // Every public field is written and read (ADR 0042). Only a constant is read.
                if (Unwrap(assignment.Right) is LiteralExpressionSyntax { Token.Value: bool include })
                {
                    findings.IncludeFields = include;
                }
                else
                {
                    findings.Unread.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.JsonSettingUnread,
                        "serialization.rest",
                        $"IncludeFields of the JSON options is '{assignment.Right}', which cannot be read from the source: only true and false are read. "
                        + "Public fields are taken as left out, as by default. Mark the fields that are on the wire [JsonInclude], or assign a constant."));
                }
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IgnoreReadOnlyFields" or "IgnoreReadOnlyProperties" } readOnlySetting)
            {
                // Read-only members are not written (ADR 0042). Only a constant is read.
                var setting = readOnlySetting.Name.Identifier.ValueText;
                if (Unwrap(assignment.Right) is LiteralExpressionSyntax { Token.Value: bool ignore })
                {
                    if (setting == "IgnoreReadOnlyFields")
                        findings.IgnoreReadOnlyFields = ignore;
                    else
                        findings.IgnoreReadOnlyProperties = ignore;
                }
                else
                {
                    findings.Unread.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.JsonSettingUnread,
                        "serialization.rest",
                        $"{setting} of the JSON options is '{assignment.Right}', which cannot be read from the source: only true and false are read. "
                        + "Read-only members are taken as written, as by default. Assign a constant."));
                }
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "NumberHandling" })
            {
                // How numbers are written (ADR 0042). Only members of JsonNumberHandling, joined with |, are read.
                if (TryReadNumberHandling(assignment.Right, out var numbers))
                {
                    findings.NumberFormat = numbers;
                }
                else
                {
                    findings.Unread.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.JsonSettingUnread,
                        "serialization.rest",
                        $"NumberHandling of the JSON options is '{assignment.Right}', which cannot be read from the source: only members of "
                        + "JsonNumberHandling, joined with |, are read. Numbers are taken as written as JSON numbers, as by default. Assign the members directly."));
                }
            }
            else if (assignment.Left is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TypeInfoResolver" })
            {
                ReportStringEnumContexts(assignment.Right, semanticModel, findings);
                ReportModifiers(assignment.Right, findings);
            }
        }

        foreach (var add in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (add.Expression is not MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Add" or "Insert" } addMember)
                continue;
            if (!IsConfigured(addMember.Expression))
                continue;
            var isInsert = addMember.Name.Identifier.ValueText == "Insert";
            var arguments = add.ArgumentList.Arguments;
            if (arguments.Count != (isInsert ? 2 : 1))
                continue;

            // A source-generation context as the options' resolver can bring its own enum converters.
            if (addMember.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "TypeInfoResolverChain" })
            {
                ReportStringEnumContexts(arguments[^1].Expression, semanticModel, findings);
                ReportModifiers(arguments[^1].Expression, findings);
                continue;
            }

            if (!IsConverters(addMember.Expression, semanticModel)
                || ReadConverter(arguments[^1].Expression, semanticModel, source, findings) is not { } converter)
            {
                continue;
            }

            // Insert(index, …) puts the converter at that place; only a constant index says which.
            int? index = null;
            if (isInsert)
            {
                index = semanticModel?.GetConstantValue(arguments[0].Expression).Value as int?
                    ?? (arguments[0].Expression is LiteralExpressionSyntax { Token.Value: int literal } ? literal : null);
                if (index is null)
                {
                    index = 0;
                    findings.Unread.Add(new SignWeaveDiagnostic(
                        DiagnosticCatalog.JsonSettingUnread,
                        "serialization.rest",
                        $"The place of a converter in the JSON options cannot be read from the source: '{add}' (only a constant index is read). "
                        + "It is taken as the first converter, which the serializer asks before every other. "
                        + "Insert it with a constant index, or add it with Add where it belongs."));
                }
            }

            // A helper's converters stand where the helper is called, in their own order there.
            var own = add.ArgumentList.SpanStart;
            converters.Add(source.CallSite is { } call
                ? new ConverterOperation(call.ArgumentList.SpanStart, own, index, converter)
                : new ConverterOperation(own, 0, index, converter));
        }
    }

    /// <summary>
    /// Whether the receiver of an <c>Add</c> or <c>Insert</c> is the converters of the options:
    /// <c>….Converters</c>, or a local that holds them (<c>var c = o.JsonSerializerOptions.Converters;</c>).
    /// </summary>
    private static bool IsConverters(ExpressionSyntax receiver, SemanticModel? semanticModel)
        => receiver is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Converters" }
            || (receiver is IdentifierNameSyntax
                && semanticModel?.GetTypeInfo(receiver).Type is INamedTypeSymbol { Name: "IList", TypeArguments: [{ Name: "JsonConverter" }] });

    /// <summary>
    /// The enum converter an expression adds to the options, or null when it is none:
    /// <c>JsonStringEnumConverter</c> for every enum, <c>JsonStringEnumConverter&lt;T&gt;</c> for
    /// one (#233), or a class derived from either. What it is is read from the expression's
    /// type, so a converter in a variable or a field counts as well; its naming policy is read
    /// only where the converter is created in the call, and is reported otherwise.
    /// </summary>
    private static EnumConverter? ReadConverter(
        ExpressionSyntax expression, SemanticModel? semanticModel, ConfigurationLambda.Body source, SurfaceFindings findings)
    {
        var creation = expression as ObjectCreationExpressionSyntax;
        var writtenName = creation?.Type switch
        {
            QualifiedNameSyntax qn => qn.Right,
            AliasQualifiedNameSyntax alias => alias.Name,
            SimpleNameSyntax simple => simple,
            _ => null,
        };

        bool isGeneric;
        bool isTheFrameworkType;
        ITypeSymbol? enumType = null;
        if (semanticModel?.GetTypeInfo(expression).Type is INamedTypeSymbol { TypeKind: not TypeKind.Error } type)
        {
            // The framework's converter, or a class derived from it.
            INamedTypeSymbol? converter = null;
            for (var current = type; current is not null && converter is null; current = current.BaseType)
            {
                if (current.Name == "JsonStringEnumConverter" && current.ContainingNamespace?.ToDisplayString() == "System.Text.Json.Serialization")
                    converter = current;
            }
            if (converter is null)
                return null;

            isGeneric = converter.TypeArguments.Length == 1;
            isTheFrameworkType = SymbolEqualityComparer.Default.Equals(converter, type);
            enumType = isGeneric ? converter.TypeArguments[0] : null;
        }
        else if (writtenName?.Identifier.ValueText == "JsonStringEnumConverter")
        {
            // Nothing binds (an incomplete reference set): what is written.
            isGeneric = writtenName is GenericNameSyntax { TypeArgumentList.Arguments.Count: 1 };
            isTheFrameworkType = true;
        }
        else
        {
            return null;
        }

        // JsonStringEnumConverter(JsonNamingPolicy? namingPolicy = null, bool allowIntegerValues = true):
        // the policy is the argument of that name, or the first one without a name. Without
        // it the converter writes the member names as written.
        var naming = NamingConvention.AsWritten;
        string? unreadable;
        if (creation is not null && isTheFrameworkType)
        {
            var arguments = creation.ArgumentList?.Arguments.ToList() ?? [];
            var policy = arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "namingPolicy")
                ?? (arguments is [{ NameColon: null } first, ..] ? first : null);
            unreadable = policy is null || TryReadJsonNamingPolicy(policy.Expression, out naming) ? null : policy.Expression.ToString();
        }
        else
        {
            // A converter that is made elsewhere, or a class of the backend's own: the call
            // does not show its policy.
            unreadable = expression.ToString();
        }

        if (!isGeneric)
            return new EnumConverter(null, naming, unreadable);

        // In a generic helper the enum is the helper's type argument at the call (AddEnum<Priority>()).
        if (enumType is ITypeParameterSymbol parameter)
        {
            // An extension method called as one is a reduced method, which keeps the type arguments.
            var called = source.Call;
            enumType = called is not null
                && parameter.DeclaringMethod is { } declaring
                && SymbolEqualityComparer.Default.Equals(declaring.OriginalDefinition, (called.ReducedFrom ?? called).OriginalDefinition)
                && parameter.Ordinal < called.TypeArguments.Length
                && called.TypeArguments[parameter.Ordinal] is { TypeKind: not (TypeKind.TypeParameter or TypeKind.Error) } argument
                    ? argument
                    : null;
            if (enumType is null)
            {
                var helper = expression.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault() is { } declaration
                    && semanticModel?.GetDeclaredSymbol(declaration) is { } method
                        ? $"{method.ContainingType.ToDisplayString()}.{method.Name}"
                        : "serialization.rest";
                findings.Unread.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.JsonSettingUnread,
                    helper,
                    $"A JsonStringEnumConverter<{parameter.Name}> is added to the JSON options for a type parameter the call does not name, so the enum "
                    + "it converts cannot be read from the source. That enum is written as names by the server and typed as a number in the client. "
                    + "Put [JsonConverter(typeof(JsonStringEnumConverter<TEnum>))] on the enum, or add the converter where the enum is named."));
                return null;
            }
        }

        var enumName = enumType?.ToDisplayString()
            ?? (writtenName as GenericNameSyntax)?.TypeArgumentList.Arguments[0].ToString();
        return enumName is null ? null : new EnumConverter(enumName, naming, unreadable);
    }

    /// <summary>
    /// Reports a source-generation context among the resolvers the options are given
    /// (<c>TypeInfoResolver = X.Default</c>, <c>TypeInfoResolverChain.Insert(0, X.Default)</c>)
    /// that has <c>UseStringEnumConverter = true</c>: the serializer then writes the enums the
    /// context serves as names (EnumConverterOptionsPremiseTests), and which types those are is
    /// not read.
    /// </summary>
    private static void ReportStringEnumContexts(ExpressionSyntax resolver, SemanticModel? semanticModel, SurfaceFindings findings)
    {
        if (semanticModel is null)
            return;

        var contexts = resolver.DescendantNodesAndSelf().OfType<ExpressionSyntax>()
            .Select(e => semanticModel.GetTypeInfo(e).Type)
            .OfType<INamedTypeSymbol>()
            .Where(t => t.GetAttributes().Any(a => a.AttributeClass?.Name == "JsonSourceGenerationOptionsAttribute"
                && a.NamedArguments.Any(n => n is { Key: "UseStringEnumConverter", Value.Value: true })))
            .Select(t => t.Name)
            .Distinct(StringComparer.Ordinal);
        foreach (var context in contexts)
        {
            findings.Unread.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.JsonSettingUnread,
                "serialization.rest",
                $"The JSON options take type information from the source-generation context '{context}', which has UseStringEnumConverter = true: "
                + "the server writes the enums that context serves as names, as written in C#. Which types a context serves is not read, so those "
                + "enums are typed as numbers. Put [JsonConverter(typeof(JsonStringEnumConverter<TEnum>))] on the enums, or set "
                + "serialization.rest.enumNaming in signweave.yaml if every enum is a string."));
        }
    }

    /// <summary>
    /// Reports a resolver with modifiers (<c>new DefaultJsonTypeInfoResolver { Modifiers = { … } }</c>,
    /// <c>….WithAddedModifier(…)</c>). A modifier is code that can change any contract at run time:
    /// add polymorphism, rename, add or drop members (ADR 0042). What it does is not read.
    /// </summary>
    private static void ReportModifiers(ExpressionSyntax resolver, SurfaceFindings findings)
    {
        if (!resolver.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>()
            .Any(n => n.Identifier.ValueText is "Modifiers" or "WithAddedModifier"))
        {
            return;
        }

        findings.Unread.Add(new SignWeaveDiagnostic(
            DiagnosticCatalog.JsonSettingUnread,
            "serialization.rest",
            $"The JSON options take type information from a resolver with modifiers: '{resolver}'. A modifier can change any type's contract "
            + "at run time (make a type polymorphic, rename, add or drop members), and what it does is not read: the client's types follow the "
            + "attributes and the options alone. Use attributes such as [JsonDerivedType] and [JsonPropertyName] where the client should know."));
    }

    /// <summary>
    /// The names the configured options go by in <paramref name="body"/>: the parameters of the
    /// lambda or the helper the body belongs to, and the locals that are set to one of them or to
    /// something of theirs (<c>var json = o.JsonSerializerOptions;</c>). Empty when the body
    /// belongs to nothing with parameters; then everything in it counts, as before.
    /// </summary>
    private static HashSet<string> ConfiguredNames(SyntaxNode body)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var owner = body.Ancestors().FirstOrDefault(n => n is AnonymousFunctionExpressionSyntax or BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax);
        var parameters = owner switch
        {
            SimpleLambdaExpressionSyntax simple => [simple.Parameter],
            ParenthesizedLambdaExpressionSyntax parenthesized => parenthesized.ParameterList.Parameters,
            AnonymousMethodExpressionSyntax { ParameterList: { } list } => list.Parameters,
            BaseMethodDeclarationSyntax method => method.ParameterList.Parameters,
            LocalFunctionStatementSyntax local => local.ParameterList.Parameters,
            _ => (IEnumerable<ParameterSyntax>)[],
        };
        names.UnionWith(parameters.Select(p => p.Identifier.ValueText));
        if (names.Count == 0)
            return names;

        // In the order of the source, so that an alias of an alias is found in one pass.
        foreach (var declarator in body.DescendantNodesAndSelf().OfType<VariableDeclaratorSyntax>())
        {
            if (declarator.Initializer?.Value is { } value && Root(value) is { } root && names.Contains(root))
                names.Add(declarator.Identifier.ValueText);
        }

        return names;
    }

    /// <summary>The identifier a member access starts from: <c>o</c> for <c>o.JsonSerializerOptions.Converters</c>.</summary>
    private static string? Root(ExpressionSyntax expression)
    {
        while (true)
        {
            switch (Unwrap(expression))
            {
                case MemberAccessExpressionSyntax member:
                    expression = member.Expression;
                    break;
                case IdentifierNameSyntax identifier:
                    return identifier.Identifier.ValueText;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Reads a naming policy from the expression that passes it: <c>null</c> (and
    /// <c>default</c>) is no policy, so the names are as written; a member of
    /// <c>JsonNamingPolicy</c> is that built-in policy. False for everything else: an instance of
    /// a class of the backend's own, a variable, a call, a condition. What such an expression
    /// does cannot be evaluated from the source, and <paramref name="naming"/> is then
    /// <see cref="NamingConvention.AsWritten"/>, which the caller reports (#164).
    /// </summary>
    internal static bool TryReadJsonNamingPolicy(ExpressionSyntax expr, out NamingConvention naming)
    {
        expr = Unwrap(expr);
        if (expr is LiteralExpressionSyntax literal && (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression))
            || expr is DefaultExpressionSyntax)
        {
            naming = NamingConvention.AsWritten;
            return true;
        }

        if (expr is MemberAccessExpressionSyntax member)
        {
            var enumName = member.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
                _ => null,
            };

            if (enumName == "JsonNamingPolicy" && MapPolicy(member.Name.Identifier.ValueText) is { } builtIn)
            {
                naming = builtIn;
                return true;
            }
        }

        naming = NamingConvention.AsWritten;
        return false;
    }

    /// <summary>The expression inside parentheses, a cast and a <c>!</c>.</summary>
    private static ExpressionSyntax Unwrap(ExpressionSyntax expr)
    {
        while (true)
        {
            switch (expr)
            {
                case ParenthesizedExpressionSyntax parenthesized:
                    expr = parenthesized.Expression;
                    break;
                case CastExpressionSyntax cast:
                    expr = cast.Expression;
                    break;
                case PostfixUnaryExpressionSyntax postfix when postfix.IsKind(SyntaxKind.SuppressNullableWarningExpression):
                    expr = postfix.Operand;
                    break;
                default:
                    return expr;
            }
        }
    }

    /// <summary>
    /// Reads <c>JsonIgnoreCondition.X</c>. Only the two conditions about a value change what the
    /// serializer writes; it accepts <c>WhenReading</c> and <c>WhenWriting</c> in its options
    /// and ignores them there, and refuses <c>Always</c> (JsonMemberPremiseTests).
    /// </summary>
    private static bool TryReadIgnoreCondition(ExpressionSyntax expr, out IgnoreCondition condition)
    {
        condition = IgnoreCondition.Never;
        if (expr is not MemberAccessExpressionSyntax { Expression: var owner, Name.Identifier.ValueText: var member })
            return false;

        var enumName = owner switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
            _ => null,
        };
        if (enumName != "JsonIgnoreCondition")
            return false;

        condition = member switch
        {
            "WhenWritingNull" => IgnoreCondition.WhenWritingNull,
            "WhenWritingDefault" => IgnoreCondition.WhenWritingDefault,
            _ => IgnoreCondition.Never,
        };
        return true;
    }

    /// <summary>
    /// Reads <c>JsonNumberHandling.X</c>, or several members joined with <c>|</c> (ADR 0042).
    /// Only the flags that change what is written count: <c>AllowReadingFromString</c> and
    /// <c>Strict</c> are read and give nothing. False for anything else.
    /// </summary>
    private static bool TryReadNumberHandling(ExpressionSyntax expr, out NumberWireFormat format)
    {
        format = NumberWireFormat.Number;
        expr = Unwrap(expr);
        if (expr is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.BitwiseOrExpression))
        {
            if (!TryReadNumberHandling(binary.Left, out var left) || !TryReadNumberHandling(binary.Right, out var right))
                return false;
            format = left | right;
            return true;
        }

        if (expr is not MemberAccessExpressionSyntax { Expression: var owner, Name.Identifier.ValueText: var member })
            return false;
        var enumName = owner switch
        {
            IdentifierNameSyntax id => id.Identifier.ValueText,
            MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
            _ => null,
        };
        if (enumName != "JsonNumberHandling")
            return false;

        switch (member)
        {
            case "WriteAsString":
                format = NumberWireFormat.String;
                return true;
            case "AllowNamedFloatingPointLiterals":
                format = NumberWireFormat.NamedFloatingPointLiterals;
                return true;
            case "Strict" or "AllowReadingFromString":
                return true;
            default:
                return false;
        }
    }

    /// <summary>The built-in policies of <c>JsonNamingPolicy</c>; null for a member that is none of them.</summary>
    private static NamingConvention? MapPolicy(string memberName) => memberName switch
    {
        "CamelCase" => NamingConvention.CamelCase,
        "SnakeCaseLower" => NamingConvention.SnakeCase,
        "SnakeCaseUpper" => NamingConvention.ScreamingSnakeCase,
        "KebabCaseLower" => NamingConvention.KebabCase,
        "KebabCaseUpper" => NamingConvention.ScreamingKebabCase,
        _ => null,
    };

    private static JsonContext BuildJsonContext(
        SurfaceFindings findings,
        string surfaceLabel,
        string configKey,
        List<SignWeaveDiagnostic> warnings,
        NamingConvention? propertyNamingOverride,
        NamingConvention? enumNamingOverride,
        IgnoreCondition? ignoreConditionOverride)
    {
        // A hub only runs with AddSignalR, so where no call is found it is made where SignWeave
        // does not read (a helper, another project), and the JSON hub protocol's defaults are the
        // likeliest options: camelCase, enums as numbers, no ignore condition
        // (SignalRJsonPremiseTests). They are still a guess, which SW1001 says.
        var isSignalR = configKey == SignalRKey;

        // A config override is the explicit escape hatch: it wins over detection and
        // suppresses the fallback warning, since the user has pinned the policy. A registration
        // without options (AddSignalR() alone) is the framework's defaults, which are known
        // (SignalRJsonPremiseTests): no warning then.
        if (propertyNamingOverride is null && enumNamingOverride is null && !findings.RegistrationFound)
        {
            warnings.Add(new SignWeaveDiagnostic(
                DiagnosticCatalog.NoJsonRegistration,
                configKey,
                isSignalR
                    ? $"No JSON registration detected for {surfaceLabel}: AddSignalR is called where SignWeave does not read. The defaults of the JSON hub protocol "
                      + $"are assumed (camelCase property names, enums as numbers). Set {configKey}.* in signweave.yaml if the hubs' options are configured otherwise."
                    : $"No JSON registration detected for {surfaceLabel}. Falling back to AsWritten policy "
                      + $"for property and enum naming. Set {configKey}.* in signweave.yaml to override."));
        }

        // A policy that was found and cannot be evaluated (#164): the names are taken as written,
        // which is no better a guess than any other, so the warning names the key that says what
        // the policy does.
        if (propertyNamingOverride is null && findings.UnreadablePropertyPolicy is { } property)
            warnings.Add(UnreadablePolicy($"{configKey}.propertyNaming", "property naming policy", surfaceLabel, property, "Property names"));
        if (enumNamingOverride is null && findings.UnreadableEnumPolicy is { } enumPolicy)
            warnings.Add(UnreadablePolicy($"{configKey}.enumNaming", "naming policy of the JsonStringEnumConverter", surfaceLabel, enumPolicy, "Enum member names"));

        // The converter for one enum (#233): the key above would make every enum a string,
        // so the remedy is on the enum.
        if (enumNamingOverride is null)
        {
            foreach (var (enumName, converter) in findings.EnumConverters.Where(e => e.Value.UnreadablePolicy is not null).OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                warnings.Add(new SignWeaveDiagnostic(
                    DiagnosticCatalog.NamingPolicyUnreadable,
                    enumName,
                    $"The naming policy of the JsonStringEnumConverter<{enumName}> of {surfaceLabel} is '{converter.UnreadablePolicy}', which cannot be "
                    + "evaluated from the source: only null and the members of JsonNamingPolicy are read. The member names are taken as written. "
                    + "Give the members their names with [JsonStringEnumMemberName], which wins over every policy."));
            }
        }

        return new JsonContext
        {
            // Precedence: config override > detector > framework default.
            PropertyNaming = propertyNamingOverride
                ?? findings.PropertyNaming
                ?? (findings.RegistrationFound || isSignalR ? NamingConvention.CamelCase : NamingConvention.AsWritten),
            DefaultEnumNaming = enumNamingOverride ?? findings.EnumNaming ?? NamingConvention.AsWritten,
            // Pinning an enum-naming override is itself the signal that the enum is meant to be
            // serialized as a string — mirroring how a detected `new JsonStringEnumConverter(naming)`
            // sets both HasStringEnumConverter and EnumNaming together.
            StringEnumsEnabled = enumNamingOverride is not null || findings.HasStringEnumConverter,
            // The framework default is Never: the web defaults write every property.
            DefaultIgnoreCondition = ignoreConditionOverride ?? findings.IgnoreCondition ?? IgnoreCondition.Never,
            IncludeFields = findings.IncludeFields ?? false,
            IgnoreReadOnlyFields = findings.IgnoreReadOnlyFields ?? false,
            IgnoreReadOnlyProperties = findings.IgnoreReadOnlyProperties ?? false,
            NumberFormat = findings.NumberFormat ?? NumberWireFormat.Number,
        };
    }

    private static SignWeaveDiagnostic UnreadablePolicy(string configKey, string what, string surfaceLabel, string expression, string names)
        => new(
            DiagnosticCatalog.NamingPolicyUnreadable,
            configKey,
            $"The {what} of {surfaceLabel} is '{expression}', which cannot be evaluated from the source: only null and the "
            + $"members of JsonNamingPolicy are read. {names} are taken as written. Set {configKey} in signweave.yaml to say what the policy does.");

    /// <param name="Context">The serialization settings of the model.</param>
    /// <param name="Warnings">What could not be read.</param>
    /// <param name="HttpResults">The context of the HTTP JSON options; null when there is nothing to compare (SW1001).</param>
    /// <param name="RestEnumNaming">
    /// The enums the REST options convert to strings one by one, with a
    /// <c>JsonStringEnumConverter&lt;T&gt;</c> (#233): the enum's full name and the converter's
    /// naming policy. Such a converter wins over the converter for every enum when it is added
    /// before it, so only those are listed.
    /// </param>
    /// <param name="HttpEnumNaming">The same for the HTTP JSON options.</param>
    internal sealed record JsonDetection(
        SerializationContext Context,
        IReadOnlyList<SignWeaveDiagnostic> Warnings,
        JsonContext? HttpResults,
        IReadOnlyDictionary<string, NamingConvention> RestEnumNaming,
        IReadOnlyDictionary<string, NamingConvention> HttpEnumNaming)
    {
        /// <summary>The same as <see cref="RestEnumNaming"/> for the hubs' options (<c>AddJsonProtocol</c>).</summary>
        public IReadOnlyDictionary<string, NamingConvention> SignalREnumNaming { get; init; } = new Dictionary<string, NamingConvention>();

        /// <summary>The warnings of <see cref="Warnings"/> that are about the hubs' options: they matter only to a backend with hubs.</summary>
        public IReadOnlyList<SignWeaveDiagnostic> HubWarnings { get; init; } = [];

        /// <summary>
        /// Whether both contexts are known: each has a registration that was found, or is pinned in
        /// signweave.yaml. Otherwise one of them is the fallback that SW1001 reports, a guess.
        /// </summary>
        public bool BothKnown { get; init; }
    }

    /// <summary>An enum converter in the options.</summary>
    /// <param name="Enum">The full name of the one enum it converts (<c>JsonStringEnumConverter&lt;T&gt;</c>); null for the converter for every enum.</param>
    /// <param name="Naming">Its naming policy.</param>
    /// <param name="UnreadablePolicy">The expression of a policy that cannot be evaluated, or of a converter whose policy the call does not show.</param>
    private sealed record EnumConverter(string? Enum, NamingConvention Naming, string? UnreadablePolicy);

    /// <summary>A converter the code adds to the options, and where.</summary>
    /// <param name="Position">Where the statement stands in the options lambda; for a helper's converter, where the helper is called.</param>
    /// <param name="Inner">Where it stands in the helper; 0 for the lambda's own.</param>
    /// <param name="Index">The index of an <c>Insert</c>; null for an <c>Add</c>.</param>
    /// <param name="Converter">The converter.</param>
    private sealed record ConverterOperation(int Position, int Inner, int? Index, EnumConverter Converter);

    private sealed class SurfaceFindings
    {
        public NamingConvention? PropertyNaming;
        public string? UnreadablePropertyPolicy;
        public IgnoreCondition? IgnoreCondition;
        public bool? IncludeFields;
        public bool? IgnoreReadOnlyFields;
        public bool? IgnoreReadOnlyProperties;
        public NumberWireFormat? NumberFormat;
        public bool RegistrationFound;

        /// <summary>The enum converters of the options, in the order the serializer asks them.</summary>
        public readonly List<EnumConverter> Converters = [];

        /// <summary>What was found and could not be read (SW1004).</summary>
        public readonly List<SignWeaveDiagnostic> Unread = [];

        /// <summary>The converter for every enum: of several the first, which is the one the serializer asks.</summary>
        private EnumConverter? General => Converters.FirstOrDefault(c => c.Enum is null);

        public bool HasStringEnumConverter => General is not null;

        public NamingConvention? EnumNaming => General?.Naming;

        public string? UnreadableEnumPolicy => General?.UnreadablePolicy;

        /// <summary>
        /// The converters for one enum each that take effect, by the enum's full name: those
        /// in front of the converter for every enum, and of several for one enum the first.
        /// </summary>
        public Dictionary<string, EnumConverter> EnumConverters
        {
            get
            {
                var own = new Dictionary<string, EnumConverter>(StringComparer.Ordinal);
                foreach (var converter in Converters.TakeWhile(c => c.Enum is not null))
                    own.TryAdd(converter.Enum!, converter);
                return own;
            }
        }
    }
}
