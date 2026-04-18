using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Analysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>
/// Maps an MVC controller class to a <see cref="RestResource"/> with all of
/// its <see cref="RestOperation"/>s.
/// </summary>
internal static class RestExtractor
{
    private const string RouteAttributeFullName = "Microsoft.AspNetCore.Mvc.RouteAttribute";
    private const string NonActionAttributeFullName = "Microsoft.AspNetCore.Mvc.NonActionAttribute";
    private const string FromBodyAttributeFullName = "Microsoft.AspNetCore.Mvc.FromBodyAttribute";
    private const string FromRouteAttributeFullName = "Microsoft.AspNetCore.Mvc.FromRouteAttribute";
    private const string FromQueryAttributeFullName = "Microsoft.AspNetCore.Mvc.FromQueryAttribute";
    private const string FromHeaderAttributeFullName = "Microsoft.AspNetCore.Mvc.FromHeaderAttribute";

    private static readonly Regex RouteParamRegex = new(@"\{([^:?\}]+)", RegexOptions.Compiled);

    private static readonly Dictionary<string, RestMethod> HttpMethodAttributes = new(StringComparer.Ordinal)
    {
        ["Microsoft.AspNetCore.Mvc.HttpGetAttribute"] = RestMethod.Get,
        ["Microsoft.AspNetCore.Mvc.HttpPostAttribute"] = RestMethod.Post,
        ["Microsoft.AspNetCore.Mvc.HttpPutAttribute"] = RestMethod.Put,
        ["Microsoft.AspNetCore.Mvc.HttpPatchAttribute"] = RestMethod.Patch,
        ["Microsoft.AspNetCore.Mvc.HttpDeleteAttribute"] = RestMethod.Delete,
        ["Microsoft.AspNetCore.Mvc.HttpHeadAttribute"] = RestMethod.Head,
        ["Microsoft.AspNetCore.Mvc.HttpOptionsAttribute"] = RestMethod.Options,
    };

    public static RestResource? Extract(INamedTypeSymbol controller, TypeRegistry registry, FilterContext filter)
    {
        // Apply filter: skip excluded controllers entirely.
        var decision = filter.Resolve(controller);
        if (!decision.IsIncluded)
            return null;

        // If [ClientRename] is set, use it verbatim; otherwise strip "Controller" suffix.
        var name = decision.RenamedTo
            ?? (controller.Name.EndsWith("Controller", StringComparison.Ordinal)
                ? controller.Name[..^"Controller".Length]
                : controller.Name);

        var routePrefix = ReadStringAttribute(controller, RouteAttributeFullName) ?? string.Empty;

        var operations = new List<RestOperation>();
        foreach (var member in controller.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary)
                continue;
            if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public)
                continue;
            if (HasAttribute(member, NonActionAttributeFullName))
                continue;

            var operation = TryBuildOperation(member, registry);
            if (operation is not null)
                operations.Add(operation);
        }

        operations = operations.OrderBy(o => o.Name, StringComparer.Ordinal).ToList();

        return new RestResource
        {
            Name = name,
            RoutePrefix = routePrefix,
            Operations = operations,
            Filter = filter.ToMetadata(decision),
        };
    }

    private static RestOperation? TryBuildOperation(IMethodSymbol method, TypeRegistry registry)
    {
        RestMethod? httpMethod = null;
        string path = string.Empty;

        foreach (var attr in method.GetAttributes())
        {
            var attrName = attr.AttributeClass?.ToDisplayString();
            if (attrName is null)
                continue;

            if (HttpMethodAttributes.TryGetValue(attrName, out var matched))
            {
                httpMethod = matched;
                if (attr.ConstructorArguments.Length > 0
                    && attr.ConstructorArguments[0].Value is string templateArg)
                {
                    path = templateArg;
                }
                break;
            }
        }

        if (httpMethod is null)
            return null;

        var routeParamNames = ExtractRouteParamNames(path);

        var parameters = new List<RestParameter>();
        RestBody? body = null;

        foreach (var param in method.Parameters)
        {
            if (ServerOnlyFilter.IsServerOnly(param))
                continue;

            // [FromBody]?
            if (HasAttribute(param, FromBodyAttributeFullName))
            {
                body = new RestBody
                {
                    Type = TypeRefBuilder.Build(param.Type, registry),
                    ContentType = "application/json",
                };
                continue;
            }

            // Explicit [From*] attributes win.
            RestParameterLocation? location = null;
            if (HasAttribute(param, FromRouteAttributeFullName))
                location = RestParameterLocation.Path;
            else if (HasAttribute(param, FromQueryAttributeFullName))
                location = RestParameterLocation.Query;
            else if (HasAttribute(param, FromHeaderAttributeFullName))
                location = RestParameterLocation.Header;

            // Implicit: route-template name match → Path.
            if (location is null && routeParamNames.Contains(param.Name))
                location = RestParameterLocation.Path;

            // Implicit: complex type on body-friendly methods → body.
            if (location is null && IsComplexType(param.Type) && IsBodyMethod(httpMethod.Value))
            {
                body ??= new RestBody
                {
                    Type = TypeRefBuilder.Build(param.Type, registry),
                    ContentType = "application/json",
                };
                continue;
            }

            // Default: Query.
            location ??= RestParameterLocation.Query;

            parameters.Add(new RestParameter
            {
                Name = param.Name,
                Type = TypeRefBuilder.Build(param.Type, registry),
                Location = location.Value,
                IsRequired = NullabilityAnalyzer.IsRequired(param),
                IsNullable = NullabilityAnalyzer.IsNullable(param),
                DefaultValue = param.HasExplicitDefaultValue ? param.ExplicitDefaultValue : null,
            });
        }

        var responses = BuildResponses(method.ReturnType, registry);

        return new RestOperation
        {
            Name = method.Name,
            Method = httpMethod.Value,
            Path = path,
            Parameters = parameters,
            Body = body,
            Responses = responses,
            XmlDoc = XmlDocReader.GetSummary(method),
            Filter = FilterMetadata.Empty,
        };
    }

    private static IReadOnlyList<RestResponse> BuildResponses(ITypeSymbol returnType, TypeRegistry registry)
    {
        var unwrapped = UnwrapTaskLike(returnType);

        // void / Task → 204.
        if (unwrapped is null
            || (unwrapped is INamedTypeSymbol voidNamed && voidNamed.SpecialType == SpecialType.System_Void))
        {
            return [new RestResponse { StatusCode = 204, Type = null, ContentType = null }];
        }

        // ActionResult<T> → 200/T.
        if (unwrapped is INamedTypeSymbol actionResultGeneric
            && actionResultGeneric.OriginalDefinition.ToDisplayString() == "Microsoft.AspNetCore.Mvc.ActionResult<TValue>"
            && actionResultGeneric.TypeArguments.Length == 1)
        {
            return [new RestResponse
            {
                StatusCode = 200,
                Type = TypeRefBuilder.Build(actionResultGeneric.TypeArguments[0], registry),
                ContentType = "application/json",
            }];
        }

        // IActionResult / ActionResult → 200/null (untyped).
        var unwrappedFullName = unwrapped.OriginalDefinition.ToDisplayString();
        if (unwrappedFullName is "Microsoft.AspNetCore.Mvc.IActionResult" or "Microsoft.AspNetCore.Mvc.ActionResult")
        {
            return [new RestResponse { StatusCode = 200, Type = null, ContentType = null }];
        }

        // Plain T.
        return [new RestResponse
        {
            StatusCode = 200,
            Type = TypeRefBuilder.Build(unwrapped, registry),
            ContentType = "application/json",
        }];
    }

    private static ITypeSymbol? UnwrapTaskLike(ITypeSymbol type)
    {
        if (type is INamedTypeSymbol named)
        {
            var openName = named.OriginalDefinition.ToDisplayString();
            if (openName is "System.Threading.Tasks.Task<TResult>" or "System.Threading.Tasks.ValueTask<TResult>"
                && named.TypeArguments.Length == 1)
            {
                return named.TypeArguments[0];
            }

            if (openName is "System.Threading.Tasks.Task" or "System.Threading.Tasks.ValueTask")
                return null;   // void-equivalent
        }

        return type;
    }

    private static bool IsComplexType(ITypeSymbol type)
    {
        // Treat anything that ISN'T a primitive-mapped scalar as complex.
        if (type.SpecialType is not SpecialType.None)
            return false;

        if (type is INamedTypeSymbol named)
        {
            var fullName = named.OriginalDefinition.ToDisplayString();
            if (fullName is "System.Guid" or "System.Uri"
                or "System.DateTime" or "System.DateTimeOffset"
                or "System.DateOnly" or "System.TimeOnly" or "System.TimeSpan")
            {
                return false;
            }

            // Nullable<T> of a primitive is still scalar.
            if (named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && named.TypeArguments.Length == 1)
            {
                return IsComplexType(named.TypeArguments[0]);
            }
        }

        return true;
    }

    private static bool IsBodyMethod(RestMethod method) => method is RestMethod.Post or RestMethod.Put or RestMethod.Patch;

    private static IReadOnlySet<string> ExtractRouteParamNames(string path)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in RouteParamRegex.Matches(path))
            names.Add(match.Groups[1].Value);
        return names;
    }

    private static string? ReadStringAttribute(ISymbol symbol, string attributeFullName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != attributeFullName)
                continue;
            if (attr.ConstructorArguments.Length > 0
                && attr.ConstructorArguments[0].Value is string s)
            {
                return s;
            }
        }
        return null;
    }

    private static bool HasAttribute(ISymbol symbol, string fullName)
    {
        foreach (var attr in symbol.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == fullName)
                return true;
        }
        return false;
    }
}
