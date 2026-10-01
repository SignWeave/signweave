using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

internal static class CsprojEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var template = TemplateLoader.Load("csproj");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["root_namespace"] = options.RootNamespace;
        // [JsonStringEnumMemberName] needs System.Text.Json 9 (ADR 0023); otherwise stay on 8.
        so["enum_member_names"] = EnumMemberNames.AnyIn(model);
        ctx.PushGlobal(so);

        return new EmittedFile($"{options.RootNamespace}.csproj", template.Render(ctx));
    }
}
