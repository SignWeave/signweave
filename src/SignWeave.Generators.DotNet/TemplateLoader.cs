using System.Reflection;
using Scriban;

namespace SignWeave.Generators.DotNet;

internal static class TemplateLoader
{
    private static readonly Assembly Assembly = typeof(TemplateLoader).Assembly;
    private static readonly Dictionary<string, Template> Cache = new(StringComparer.Ordinal);
    private static readonly object Lock = new();

    public static Template Load(string templateName)
    {
        lock (Lock)
        {
            if (Cache.TryGetValue(templateName, out var cached))
                return cached;

            var resourceName = $"{Assembly.GetName().Name}.Templates.{templateName}.scriban";
            using var stream = Assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Template '{templateName}' not found as '{resourceName}'.");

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
}
