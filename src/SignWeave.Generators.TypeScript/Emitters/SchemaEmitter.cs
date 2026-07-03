using System.Text;
using Scriban;
using Scriban.Runtime;
using SignWeave.Core.IR;

namespace SignWeave.Generators.TypeScript.Emitters;

/// <summary>
/// Renders schema.ts from <see cref="Model.Types"/>: records → interfaces,
/// enums → string-literal unions, unions → discriminated unions, generics
/// preserved.
/// </summary>
internal static class SchemaEmitter
{
    public static EmittedFile Emit(Model model, GeneratorOptions options)
    {
        var body = BuildBody(model);
        var template = TemplateLoader.Load("schema");

        var ctx = new TemplateContext();
        var so = new ScriptObject();
        so["banner"] = options.EmitBanner;
        so["generator_version"] = options.GeneratorVersion;
        so["ir_version"] = options.IrVersion;
        so["body"] = body;
        ctx.PushGlobal(so);

        var rendered = template.Render(ctx);
        return new EmittedFile("schema.ts", rendered);
    }

    private static string BuildBody(Model model)
    {
        var sb = new StringBuilder();
        var propertyNaming = model.Serialization.Rest.PropertyNaming;

        // P3: build the set of owned type IDs so TypeRenderer can fall back to
        // `unknown` for any NamedTypeRef whose target is an external/unmapped type.
        var ownedIds = new HashSet<TypeId>(model.Types.Select(t => t.Id));

        // A polymorphic hierarchy is represented in the IR as two sibling
        // TypeDefinitions: a RecordType for the abstract base (id = "Foo") and
        // a UnionType for the discriminated union (id = "Foo:union"). In
        // TypeScript the UnionType takes the exported identifier; also
        // emitting the base record as an interface would produce TS2300
        // duplicate identifier. Collect those bases and skip them below.
        var shadowedBases = new HashSet<string>(StringComparer.Ordinal);
        foreach (var union in model.Types.OfType<UnionType>())
        {
            var value = union.Id.Value;
            if (value.EndsWith(":union", StringComparison.Ordinal))
                shadowedBases.Add(value[..^":union".Length]);
        }

        foreach (var type in model.Types)
        {
            switch (type)
            {
                case RecordType record when shadowedBases.Contains(record.Id.Value):
                    // Base of a polymorphic hierarchy — the UnionType carries the name.
                    break;
                case RecordType record:
                    AppendRecord(sb, record, propertyNaming, ownedIds);
                    break;
                case EnumType enumType:
                    AppendEnum(sb, enumType);
                    break;
                case UnionType union:
                    AppendUnion(sb, union, model);
                    break;
                case AliasType alias:
                    AppendAlias(sb, alias, ownedIds);
                    break;
                    // PrimitiveType: skip — primitives are inlined via TypeRenderer.
            }
        }

        return sb.ToString();
    }

    private static void AppendRecord(StringBuilder sb, RecordType record, NamingConvention propertyNaming, HashSet<TypeId> ownedIds)
    {
        AppendXmlDocComment(sb, record.XmlDoc);

        var name = Naming.TypeIdToTsName(record.Id);
        sb.Append("export interface ").Append(name);

        if (record.TypeParameters.Count > 0)
        {
            sb.Append('<').Append(string.Join(", ", record.TypeParameters.Select(p => p.Name))).Append('>');
        }

        sb.AppendLine(" {");

        foreach (var field in record.Fields)
        {
            AppendXmlDocComment(sb, field.XmlDoc, indent: "    ");
            var nameOut = Naming.FieldName(field, propertyNaming);
            var typeExpr = TypeRenderer.Render(field.Type, ownedIds);
            var optionalMark = field.IsRequired ? "" : "?";
            var nullSuffix = field.IsNullable ? " | null" : "";
            sb.Append("    ").Append(nameOut).Append(optionalMark).Append(": ").Append(typeExpr).Append(nullSuffix).AppendLine(";");
        }

        sb.AppendLine("}").AppendLine();
    }

    private static void AppendEnum(StringBuilder sb, EnumType enumType)
    {
        AppendXmlDocComment(sb, enumType.XmlDoc);
        var name = Naming.TypeIdToTsName(enumType.Id);

        switch (enumType.WireFormat)
        {
            case StringEnumWireFormat:
                sb.Append("export type ").Append(name).Append(" = ");
                sb.Append(string.Join(" | ", enumType.Members.Select(m => $"\"{m.WireName}\"")));
                sb.AppendLine(";").AppendLine();
                break;

            case IntegerEnumWireFormat:
                sb.Append("export const enum ").Append(name).AppendLine(" {");
                foreach (var member in enumType.Members)
                {
                    sb.Append("    ").Append(member.Name).Append(" = ").Append(member.IntegerValue).AppendLine(",");
                }
                sb.AppendLine("}").AppendLine();
                break;
        }
    }

    private static void AppendUnion(StringBuilder sb, UnionType union, Model model)
    {
        AppendXmlDocComment(sb, union.XmlDoc);
        var name = Naming.TypeIdToTsName(union.Id);

        sb.Append("export type ").Append(name).Append(" =");

        var first = true;
        foreach (var variant in union.Variants)
        {
            sb.AppendLine();
            sb.Append(first ? "    " : "    | ");
            sb.Append("({ ").Append(union.Discriminator.PropertyName).Append(": \"").Append(variant.Discriminator).Append("\" } & ");
            sb.Append(Naming.TypeIdToTsName(variant.Target));
            sb.Append(')');
            first = false;
        }

        sb.AppendLine(";").AppendLine();
    }

    private static void AppendAlias(StringBuilder sb, AliasType alias, HashSet<TypeId> ownedIds)
    {
        AppendXmlDocComment(sb, alias.XmlDoc);
        sb.Append("export type ").Append(Naming.TypeIdToTsName(alias.Id))
          .Append(" = ").Append(TypeRenderer.Render(alias.Target, ownedIds)).AppendLine(";").AppendLine();
    }

    private static void AppendXmlDocComment(StringBuilder sb, string? xmlDoc, string indent = "")
    {
        if (string.IsNullOrWhiteSpace(xmlDoc))
            return;
        sb.Append(indent).Append("/** ").Append(xmlDoc.Replace("\n", " ")).AppendLine(" */");
    }
}
