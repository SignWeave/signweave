using Scriban.Runtime;
using SignWeave.Core.IR;
using SignWeave.Templating;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class ReadmeEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("readme");

        var ctx = TemplateContexts.Create();
        var so = new ScriptObject();
        so["root_namespace"] = options.RootNamespace;
        // The names the façade has, so the README shows this client and not an example (#78).
        so["client_name"] = Naming.ClientPrefix(model, options);
        // As the façade has them: a name it has to change is listed as it is written in code.
        so["rest"] = model.Rest.Select(resource => FacadeEmitter.RestMember(resource.Name)).ToList();
        so["hubs"] = model.Hubs.Select(hub =>
        {
            var entry = new ScriptObject();
            entry["name"] = hub.Name;
            entry["member"] = FacadeEmitter.HubMember(hub.Name);
            return entry;
        }).ToList();
        so["example_method"] = RestClientEmitter.ExampleMethod(model);
        so["file_response"] = FileResponseEmitter.IsNeeded(model);
        so["file_upload"] = FormsEmitter.IsNeeded(model);
        // Where the package versions come from (#127).
        var references = PackageReferences.Of(model, options).DistinctBy(r => r.Id).ToList();
        so["packages_paragraph"] = options.CentralPackageManagement
            ? "Its package versions come from the `Directory.Packages.props` of your repository (`centralPackageManagement: true` in `signweave.yaml`), "
              + $"which needs a `PackageVersion` for each of {string.Join(", ", references.Select(r => $"`{r.Id}`"))}."
            : $"It references {string.Join(", ", references.Select(r => $"`{r.Id}` `{r.Version}`"))}. "
              + "A version with `*` floats: each restore takes the newest patch of its line, so security fixes arrive without a new client. "
              + "For a build that restores the same packages every time, pin them with `packageVersions` of the target in `signweave.yaml`, "
              + "restore with a lock file (`RestorePackagesWithLockFile`), or take the versions from your repository's `Directory.Packages.props` with `centralPackageManagement: true`.";
        so["generator_version"] = options.GeneratorVersion;
        ctx.PushGlobal(so);

        return new EmittedFile("README.md", template.Render(ctx));
    }
}
