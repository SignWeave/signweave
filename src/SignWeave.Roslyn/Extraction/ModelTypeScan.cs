using Microsoft.CodeAnalysis;

namespace SignWeave.Roslyn.Extraction;

/// <summary>A type the model reads that the compilation cannot resolve: where it was met, and the assembly it is missing from.</summary>
/// <param name="Subject">The type, controller or hub it was met in.</param>
/// <param name="Where">How the subject uses it (<c>base type</c>, <c>type of property Parts</c>, …).</param>
/// <param name="Type">The type as written.</param>
/// <param name="Assembly">The assembly the compilation does not reference.</param>
/// <param name="Decisive">
/// Whether resolving the type changes the result whatever its assembly: a base type or an
/// interface (inherited members), an attribute's class or a type it names (a converter, a naming,
/// a derived type). A member's type, a type argument or a signature's type is the any-type unless
/// the type is one of the backend's own projects, which would have been generated.
/// </param>
internal sealed record UnresolvedModelType(string Subject, string Where, string Type, string Assembly, bool Decisive);

/// <summary>
/// Finds the types the model reads that the compilation cannot resolve because their assembly is
/// not one of its references (#260): a project or package that a referenced project has and the
/// backend does not, typically because the backend was not restored. The compiler reports such a
/// type only where the backend's own code needs it; the extraction would make it the any-type, or
/// lose what it decides (inherited members, an enum's converter), without a sign.
/// <para>
/// What is read: the controllers and hubs with their base classes and attributes, the parameters,
/// results and attributes of their actions, hub methods and receiver methods, and every type the
/// walk reached in the backend's own projects with its base types, interfaces, type arguments,
/// attributes and the public members it serializes. An attribute counts with its class and its
/// <c>typeof</c> arguments. Code the model never reaches, such as an internal class of a library,
/// is not read.
/// </para>
/// </summary>
internal static class ModelTypeScan
{
    public static List<UnresolvedModelType> Find(
        Compilation compilation, DiscoveryResult discovery, IEnumerable<INamedTypeSymbol> reached, IReadOnlySet<IAssemblySymbol>? ownedAssemblies)
    {
        var referenced = compilation.ReferencedAssemblyNames.Select(n => n.Name).Append(compilation.AssemblyName ?? "").ToHashSet(StringComparer.Ordinal);
        var result = new List<UnresolvedModelType>();

        void Check(string subject, string where, ITypeSymbol? type, bool decisive = false)
        {
            foreach (var error in ErrorTypes(type))
            {
                if (error.ContainingAssembly?.Identity.Name is { Length: > 0 } assembly && !referenced.Contains(assembly))
                    result.Add(new UnresolvedModelType(subject, where, error.ToDisplayString(), assembly, decisive));
            }
        }

        void CheckAttributes(string subject, string where, ISymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                var name = attribute.AttributeClass?.ToDisplayString() ?? "?";
                Check(subject, $"attribute on {where}", attribute.AttributeClass, decisive: true);
                foreach (var argument in attribute.ConstructorArguments.Concat(attribute.NamedArguments.Select(n => n.Value)))
                    foreach (var type in TypesIn(argument))
                        Check(subject, $"argument of [{name}] on {where}", type, decisive: true);
            }
        }

        void CheckClassChain(string subject, INamedTypeSymbol type)
        {
            for (var t = type; t is not null; t = t.BaseType)
            {
                Check(subject, "base type", t.BaseType, decisive: true);
                CheckAttributes(subject, t.Name, t);
                if (t.BaseType is { TypeKind: TypeKind.Error })
                    break;
            }
        }

        void CheckMethod(string subject, IMethodSymbol method)
        {
            Check(subject, $"result of {method.Name}", method.ReturnType);
            CheckAttributes(subject, method.Name, method);
            foreach (var parameter in method.Parameters)
            {
                Check(subject, $"parameter {parameter.Name} of {method.Name}", parameter.Type);
                CheckAttributes(subject, $"parameter {parameter.Name} of {method.Name}", parameter);
            }
        }

        foreach (var controller in discovery.Controllers)
        {
            var subject = controller.ToDisplayString();
            CheckClassChain(subject, controller);
            foreach (var method in controller.GetMembers().OfType<IMethodSymbol>()
                .Where(m => m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Public)
                .Concat(ControllerActions.Methods(controller))
                .Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
                CheckMethod(subject, method);
        }

        foreach (var hub in discovery.Hubs)
        {
            var subject = hub.HubClass.ToDisplayString();
            CheckClassChain(subject, hub.HubClass);
            foreach (var method in HubExtractor.InvocableMethods(hub.HubClass))
                CheckMethod(subject, method);
            if (hub.ReceiverInterface is not null)
            {
                foreach (var method in HubExtractor.ReceiverMethods(hub.ReceiverInterface))
                    CheckMethod(subject, method);
            }
        }

        foreach (var type in reached.Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default))
        {
            // A type of a package or the framework is not generated (ADR 0014); its own references are its business.
            if (type.TypeKind != TypeKind.Error && ownedAssemblies?.Contains(type.ContainingAssembly) == false)
                continue;
            var subject = type.ToDisplayString();
            if (type.TypeKind == TypeKind.Error)
            {
                Check(subject, "a type the client uses", type);
                continue;
            }

            CheckClassChain(subject, type);
            foreach (var implemented in type.AllInterfaces)
                Check(subject, "interface", implemented, decisive: true);
            foreach (var argument in type.TypeArguments)
                Check(subject, "type argument", argument);
            foreach (var member in type.GetMembers())
            {
                // What the serializer reads: the public members, and those that opt in with an attribute.
                if (member.IsStatic && type.TypeKind != TypeKind.Enum)
                    continue;
                if (member.DeclaredAccessibility != Accessibility.Public && member.GetAttributes().Length == 0)
                    continue;
                switch (member)
                {
                    case IPropertySymbol property:
                        Check(subject, $"type of property {property.Name}", property.Type);
                        CheckAttributes(subject, $"property {property.Name}", property);
                        break;
                    case IFieldSymbol field when !field.IsImplicitlyDeclared:
                        Check(subject, $"type of field {field.Name}", field.Type);
                        CheckAttributes(subject, $"field {field.Name}", field);
                        break;
                }
            }
        }

        return result.Distinct().ToList();
    }

    private static IEnumerable<ITypeSymbol> TypesIn(TypedConstant constant)
    {
        if (constant.Kind == TypedConstantKind.Array)
        {
            foreach (var element in constant.Values)
                foreach (var type in TypesIn(element))
                    yield return type;
        }
        else if (constant.Kind == TypedConstantKind.Type && constant.Value is ITypeSymbol type)
        {
            yield return type;
        }
        else if (constant.Kind == TypedConstantKind.Error && constant.Type is { } errorType)
        {
            yield return errorType;
        }
    }

    private static IEnumerable<ITypeSymbol> ErrorTypes(ITypeSymbol? type)
    {
        switch (type)
        {
            case null:
                yield break;
            case { TypeKind: TypeKind.Error }:
                yield return type;
                if (type is INamedTypeSymbol errorNamed)
                    foreach (var argument in errorNamed.TypeArguments)
                        foreach (var inner in ErrorTypes(argument))
                            yield return inner;
                yield break;
            case IArrayTypeSymbol array:
                foreach (var inner in ErrorTypes(array.ElementType))
                    yield return inner;
                yield break;
            case INamedTypeSymbol named:
                foreach (var argument in named.TypeArguments)
                    foreach (var inner in ErrorTypes(argument))
                        yield return inner;
                yield break;
        }
    }
}
