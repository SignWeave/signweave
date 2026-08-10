using System.Text;
using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.DotNet.Emitters;

/// <summary>
/// Renders Contracts.cs with one declaration per IR <see cref="TypeDefinition"/>:
/// records become positional <c>sealed record</c>s, enums become C# enums with
/// the JSON string converter attribute, polymorphic unions are emitted as the
/// abstract base record carrying [JsonPolymorphic] + [JsonDerivedType] attributes,
/// generic records preserve their type parameters.
/// </summary>
internal static class ContractsEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("contracts");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["root_namespace"] = options.RootNamespace;
        so["body"] = body;
        ctx.PushGlobal(so);

        return new EmittedFile("Contracts.cs", template.Render(ctx));
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        ObsoleteRendering.AppendPragmaSuppression(sb, model);
        var stringEnumsEnabled = model.Serialization.Rest.StringEnumsEnabled;

        // P3: build the set of owned type IDs so CSharpTypeRenderer can fall back to
        // `object` for any NamedTypeRef whose target is a non-framework external type.
        var ownedIds = new HashSet<TypeId>(model.Types.Select(t => t.Id));

        // Build a quick map: TypeId → UnionType (so we know which records have polymorphism wired).
        var unionByBaseId = model.Types.OfType<UnionType>()
            .ToDictionary(u => StripUnionSuffix(u.Id.Value), u => u, StringComparer.Ordinal);

        // Build a quick map: variant TypeId → base TypeId, so we can emit `: BaseType`
        // on derived records.
        var baseOfVariant = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var union in model.Types.OfType<UnionType>())
        {
            foreach (var variant in union.Variants)
                baseOfVariant[variant.Target.Value] = StripUnionSuffix(union.Id.Value);
        }

        foreach (var type in model.Types)
        {
            switch (type)
            {
                case RecordType record:
                    AppendRecord(sb, record, unionByBaseId, baseOfVariant, ownedIds);
                    break;
                case EnumType enumType:
                    AppendEnum(sb, enumType, stringEnumsEnabled);
                    break;
                case UnionType:
                    // Handled inline as part of the corresponding RecordType.
                    break;
            }
        }

        return sb.ToString();
    }

    private static void AppendRecord(
        StringBuilder sb,
        RecordType record,
        IReadOnlyDictionary<string, UnionType> unionByBaseId,
        IReadOnlyDictionary<string, string> baseOfVariant,
        HashSet<TypeId> ownedIds)
    {
        AppendDocComment(sb, record.XmlDoc, indent: "");
        ObsoleteRendering.AppendAttribute(sb, record.Obsolete, indent: "");

        // Polymorphic base: prepend [JsonPolymorphic] + [JsonDerivedType] attributes.
        if (unionByBaseId.TryGetValue(record.Id.Value, out var union))
        {
            sb.Append("[global::System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = \"")
              .Append(union.Discriminator.PropertyName).AppendLine("\")]");

            foreach (var variant in union.Variants)
            {
                sb.Append("[global::System.Text.Json.Serialization.JsonDerivedType(typeof(")
                  .Append(Naming.TypeIdToCsName(variant.Target))
                  .Append("), \"")
                  .Append(variant.Discriminator)
                  .AppendLine("\")]");
            }
        }

        var name = Naming.TypeIdToCsName(record.Id);
        var modifier = unionByBaseId.ContainsKey(record.Id.Value) ? "abstract" : "sealed";

        sb.Append("public ").Append(modifier).Append(" record ").Append(name);

        if (record.TypeParameters.Count > 0)
        {
            sb.Append('<').Append(string.Join(", ", record.TypeParameters.Select(p => p.Name))).Append('>');
        }

        // Emit positional record parameters from FieldShape list (only when there are fields and the record is not abstract,
        // OR when fields exist on an abstract record we could still emit them as primary-ctor params; for simplicity emit
        // primary ctor for every record with non-zero fields).
        if (record.Fields.Count > 0)
        {
            sb.Append('(');
            sb.Append(string.Join(", ", record.Fields.Select(f => RenderRecordParameter(f, ownedIds))));
            sb.Append(')');
        }

        // Inheritance — derived records of polymorphic unions inherit from the base.
        if (baseOfVariant.TryGetValue(record.Id.Value, out var baseTypeId))
        {
            sb.Append(" : ").Append(Naming.TypeIdToCsName(new TypeId(baseTypeId)));
        }

        sb.AppendLine(";").AppendLine();
    }

    private static string RenderRecordParameter(FieldShape field, HashSet<TypeId> ownedIds)
    {
        var typeExpr = CSharpTypeRenderer.Render(field.Type, ownedIds);
        if (field.IsNullable)
            typeExpr += "?";

        // Default values: only meaningful when not required AND there's a literal we can render.
        // For v1, skip default-value emission and rely on optional-default semantics handled by callers.

        return $"{typeExpr} {field.Name}";
    }

    private static void AppendEnum(StringBuilder sb, EnumType enumType, bool stringEnumsEnabled)
    {
        AppendDocComment(sb, enumType.XmlDoc, indent: "");
        ObsoleteRendering.AppendAttribute(sb, enumType.Obsolete, indent: "");

        // Only emit the JsonStringEnumConverter attribute when string-enum serialization is
        // explicitly enabled for this surface. When false, System.Text.Json serialises the
        // enum numerically (the framework default), so no attribute is needed.
        if (stringEnumsEnabled)
            sb.AppendLine("[global::System.Text.Json.Serialization.JsonConverter(typeof(global::System.Text.Json.Serialization.JsonStringEnumConverter))]");

        var name = Naming.TypeIdToCsName(enumType.Id);
        sb.Append("public enum ").Append(name).AppendLine();
        sb.AppendLine("{");
        for (var i = 0; i < enumType.Members.Count; i++)
        {
            var member = enumType.Members[i];
            AppendDocComment(sb, member.XmlDoc, indent: "    ");
            sb.Append("    ").Append(member.Name).Append(" = ").Append(member.IntegerValue);
            sb.AppendLine(i < enumType.Members.Count - 1 ? "," : ",");
        }
        sb.AppendLine("}").AppendLine();
    }

    private static void AppendDocComment(StringBuilder sb, string? doc, string indent)
    {
        if (string.IsNullOrWhiteSpace(doc))
            return;
        sb.Append(indent).Append("/// <summary>").Append(doc.Replace("\n", " ")).AppendLine("</summary>");
    }

    private static string StripUnionSuffix(string id)
        => id.EndsWith(":union", StringComparison.Ordinal) ? id[..^":union".Length] : id;
}
