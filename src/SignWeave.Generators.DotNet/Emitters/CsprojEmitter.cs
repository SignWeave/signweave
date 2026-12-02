using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Templating;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class CsprojEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("csproj");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["root_namespace"] = options.RootNamespace;
        so["central"] = options.CentralPackageManagement;
        // One item group per framework condition, in the order of the references (#127).
        so["groups"] = PackageReferences.Of(model, options)
            .GroupBy(r => r.Framework)
            .Select(g => new ScriptObject
            {
                ["framework"] = g.Key,
                ["references"] = g.Select(r => new ScriptObject { ["id"] = r.Id, ["version"] = r.Version }).ToList(),
            })
            .ToList();
        ctx.PushGlobal(so);

        return new EmittedFile($"{options.RootNamespace}.csproj", template.Render(ctx));
    }
}
