using System.Reflection;
using Scriban;

namespace SignWeave.Generators.TypeScript;

/// <summary>
/// Loads <c>.scriban</c> templates from this assembly's embedded resources.
/// Caches parsed <see cref="Template"/> instances keyed by template name.
/// </summary>
internal static class TemplateLoader
{
    private static readonly Assembly Assembly = typeof(TemplateLoader).Assembly;
    private static readonly Dictionary<string, Template> Cache = new(StringComparer.Ordinal);
    private static readonly object Lock = new();

    /// <summary>
    /// Load and parse a template by its short name (without extension).
    /// E.g. <c>Load("schema")</c> finds <c>Templates/schema.scriban</c>.
    /// </summary>
    public static Template Load(string templateName)
    {
        lock (Lock)
        {
            if (Cache.TryGetValue(templateName, out var cached))
                return cached;

            var resourceName = ResolveResourceName(templateName);
            using var stream = Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException(
                    $"Template '{templateName}' not found. Resolved resource name: '{resourceName}'.");

            using var reader = new StreamReader(stream);
            var source = reader.ReadToEnd();

            var parsed = Template.Parse(source, sourceFilePath: templateName);
            if (parsed.HasErrors)
            {
                throw new InvalidOperationException(
                    $"Template '{templateName}' failed to parse:\n"
                    + string.Join("\n", parsed.Messages.Select(m => m.ToString())));
            }

            Cache[templateName] = parsed;
            return parsed;
        }
    }

    private static string ResolveResourceName(string templateName)
    {
        // Default-namespace + "Templates" + filename.
        // Default namespace defaults to RootNamespace in csproj, which defaults to PackageId.
        // We embed Templates/<name>.scriban; the resource ends up named
        // "SignWeave.Generators.TypeScript.Templates.<name>.scriban".
        var asmName = Assembly.GetName().Name;
        return $"{asmName}.Templates.{templateName}.scriban";
    }
}
