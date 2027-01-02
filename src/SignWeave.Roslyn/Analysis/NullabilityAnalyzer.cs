using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Derives the orthogonal IsNullable and IsRequired flags for properties and
/// parameters. ADR 0002 documents why these are two separate flags rather than
/// a single tristate.
/// </summary>
internal static class NullabilityAnalyzer
{
    /// <summary>
    /// True if the wire value at this property may be null. Both
    /// reference-type <c>NullableAnnotation.Annotated</c> (NRT-on, <c>string?</c>)
    /// and value-type <c>Nullable&lt;T&gt;</c> (<c>int?</c>) count.
    /// </summary>
    public static bool IsNullable(IPropertySymbol prop) => IsNullable(prop.Type);

    /// <summary>
    /// True if the wire value at this parameter may be null. Same rules as
    /// for properties.
    /// </summary>
    public static bool IsNullable(IParameterSymbol param) => IsNullable(param.Type);

    /// <summary>
    /// Whether a REST body (#246) or the result of a hub method (#474) of this type may be
    /// <c>null</c>: a nullable value type, an annotated reference type, and a reference type
    /// without annotations. Code that is not compiled with nullable annotations says nothing
    /// about null, and returns it for "none" like any other, so its references count as possibly
    /// null, as ADR 0033 has it for properties.
    /// </summary>
    public static bool MayBeNull(ITypeSymbol type)
        => type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            || (type.IsReferenceType && type.NullableAnnotation != NullableAnnotation.NotAnnotated);

    /// <summary>
    /// Whether the value of a member of a JSON type may be <c>null</c> (#354): that of a nullable
    /// one, and that of a reference without annotations, by the rule for a body. Such a reference
    /// with <c>[Required]</c> is never null: the server refuses a request with a null for it. A
    /// member whose type is a type parameter says it with its type argument.
    /// </summary>
    public static bool MayBeNull(IPropertySymbol prop) => IsNullable(prop) || (IsUnannotatedReference(prop.Type) && !HasValidatedRequired(prop));

    /// <summary><see cref="MayBeNull(IPropertySymbol)"/> for a field (ADR 0042).</summary>
    public static bool MayBeNull(IFieldSymbol field) => IsNullable(field) || (IsUnannotatedReference(field.Type) && !HasValidatedRequired(field));

    /// <summary>A reference type of code without nullable annotations; a type parameter is what its argument is.</summary>
    public static bool IsUnannotatedReference(ITypeSymbol type)
        => type is { IsReferenceType: true, NullableAnnotation: NullableAnnotation.None } and not ITypeParameterSymbol;

    // The framework validates a positional record by the attributes of its parameters, and refuses
    // to run with one on the property.
    private static bool HasValidatedRequired(ISymbol member)
        => Extraction.InheritedAttributes.Of(member)
            .Concat(member is IPropertySymbol { ContainingType: { IsRecord: true } record } property
                ? FindPositionalRecordParameter(property, record)?.GetAttributes() ?? []
                : [])
            .Any(a => Derives(a.AttributeClass, RequiredAttribute));

    /// <summary>True if the wire value of this field may be null (ADR 0042). Same rules as for properties.</summary>
    public static bool IsNullable(IFieldSymbol field) => IsNullable(field.Type);

    /// <summary>
    /// <see cref="IsRequired(IPropertySymbol, INamedTypeSymbol)"/> for a field (ADR 0042): the
    /// <c>required</c> modifier or an attribute that requires it, else no initializer and a type
    /// that is not nullable.
    /// </summary>
    public static bool IsRequired(IFieldSymbol field)
    {
        if (IsExplicitlyRequired(field))
            return true;
        var initialized = field.DeclaringSyntaxReferences
            .Select(r => r.GetSyntax())
            .OfType<VariableDeclaratorSyntax>()
            .Any(d => d.Initializer is not null);
        return !initialized && !IsNullable(field);
    }

    /// <summary><see cref="IsExplicitlyRequired(IPropertySymbol)"/> for a field.</summary>
    public static bool IsExplicitlyRequired(IFieldSymbol field)
        => field.IsRequired || field.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString()
            is "System.ComponentModel.DataAnnotations.RequiredAttribute" or "System.Text.Json.Serialization.JsonRequiredAttribute");

    /// <summary>
    /// True if the JSON key for this property must be present in a payload.
    /// Evaluation order (first match wins):
    /// 1. C# 11 <c>required</c> modifier ⇒ required.
    /// 2. <c>[Required]</c> attribute (System.ComponentModel.DataAnnotations) or
    ///    <c>[JsonRequired]</c>, which is to the serializer what the modifier is ⇒ required.
    /// 3. Property is a positional record parameter ⇒ required unless the
    ///    parameter declares an explicit default value (contract-additive
    ///    members appended with defaults stay optional for consumers).
    /// 4. Property has an initializer in source ⇒ NOT required.
    /// 5. Default: required iff the type is non-nullable (reference or value).
    /// </summary>
    public static bool IsRequired(IPropertySymbol prop, INamedTypeSymbol containingType)
    {
        // 1. required modifier
        if (prop.IsRequired)
            return true;

        // 2. [Required] attribute
        if (HasRequiredAttribute(prop))
            return true;

        // 3. Positional record parameter — does the type have a primary constructor
        //    with a parameter matching this property's name? A default value on the
        //    parameter (e.g. `record Foo(string? Bar = null)`) makes the member
        //    optional: callers may omit it and the constructor fills the default.
        if (containingType.IsRecord
            && FindPositionalRecordParameter(prop, containingType) is { } recordParam)
        {
            return !recordParam.HasExplicitDefaultValue;
        }

        // 4. Initializer in source, unless it leaves a reference that may not be null at null
        //    (`= default!`, `= null!`): [ApiController] refuses a request without the key then,
        //    in a JSON body, a query object and a form alike (#274).
        if (HasInitializer(prop) && !(IsNonNullableReference(prop.Type) && HasNullInitializer(prop)))
            return false;

        // 5. Default: required iff non-nullable
        return !IsNullable(prop);
    }

    /// <summary>
    /// True if the backend itself says that a payload needs the key (rules 1 and 2 of
    /// <see cref="IsRequired(IPropertySymbol, INamedTypeSymbol)"/>): the server refuses a request
    /// without it. A member that is required by rule 3 or 5 is read as its default when its key
    /// is missing (ADR 0033).
    /// </summary>
    public static bool IsExplicitlyRequired(IPropertySymbol prop) => prop.IsRequired || HasRequiredAttribute(prop);

    /// <summary>
    /// True if a parameter must be supplied by the caller (no default value).
    /// </summary>
    public static bool IsRequired(IParameterSymbol param) => !param.HasExplicitDefaultValue;

    /// <summary>
    /// True if the backend itself says that a request needs a value for the action's parameter,
    /// whatever its C# default (#242): <c>[BindRequired]</c> refuses a request without the key,
    /// and <c>[Required]</c> refuses a parameter that was not bound, of any type. The same idea
    /// as <see cref="IsExplicitlyRequired(IPropertySymbol)"/> for a member. Established against a
    /// hosted backend (<c>RequiredValueBindingTests</c>).
    /// </summary>
    public static bool IsExplicitlyRequired(IParameterSymbol param)
        => Extraction.InheritedAttributes.Of(param).Any(a => Derives(a.AttributeClass, BindRequiredAttribute) || Derives(a.AttributeClass, RequiredAttribute));

    private const string BindRequiredAttribute = "Microsoft.AspNetCore.Mvc.ModelBinding.BindRequiredAttribute";

    /// <summary>Whether the parameter has <c>[BindRequired]</c> (or an attribute derived from it), which refuses a request without its key.</summary>
    public static bool HasBindRequired(IParameterSymbol param)
        => Extraction.InheritedAttributes.Of(param).Any(a => Derives(a.AttributeClass, BindRequiredAttribute));
    private const string RequiredAttribute = "System.ComponentModel.DataAnnotations.RequiredAttribute";

    /// <summary>
    /// Whether the server accepts a request without a body for a parameter it reads from the body
    /// (#337). Established against a hosted backend (<c>OptionalBodyBindingTests</c>); the same
    /// with and without <c>[ApiController]</c>.
    /// <list type="bullet">
    ///   <item><c>[Required]</c>, also on the parameter an override overrides, refuses it.
    ///   <c>[BindRequired]</c> does not: it asks for a key, and a body has none.</item>
    ///   <item><c>EmptyBodyBehavior.Disallow</c> refuses it. <c>Allow</c> accepts it, but the
    ///   null is refused for a reference annotated as never null. Both count on the parameter
    ///   itself only: the framework does not inherit them. An attribute derived from
    ///   <c>[FromBody]</c> may set one in its constructor, which is not read, so the body stays
    ///   required.</item>
    ///   <item>Otherwise a nullable parameter accepts it, and one with a C# default.</item>
    /// </list>
    /// A reference in code without nullable annotations is not nullable here: the framework
    /// refuses it like one that is never null, unless <c>MvcOptions.AllowEmptyInputInBodyModelBinding</c>
    /// is set, which is not read.
    /// </summary>
    public static bool IsOptionalBody(IParameterSymbol param)
    {
        if (Extraction.InheritedAttributes.Of(param).Any(a => Derives(a.AttributeClass, RequiredAttribute)))
            return false;

        // Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior: Default is 0.
        const int Allow = 1, Disallow = 2;
        var fromBody = param.GetAttributes().FirstOrDefault(a => Derives(a.AttributeClass, FromBodyAttribute));
        var behavior = fromBody?.NamedArguments.FirstOrDefault(argument => argument.Key == "EmptyBodyBehavior").Value.Value;
        if (behavior is null && fromBody is not null && fromBody.AttributeClass!.ToDisplayString() != FromBodyAttribute)
            return false;
        return behavior switch
        {
            Disallow => false,
            Allow when !IsNonNullableReference(param.Type) => true,
            _ => (IsNullable(param) && !IsUnannotatedTypeParameter(param)) || param.HasExplicitDefaultValue,
        };

        // The T of a base in code without annotations: the framework looks at the base's
        // parameter, which says nothing about null, whatever "Base<Item?>" gives it.
        static bool IsUnannotatedTypeParameter(IParameterSymbol param)
            => param.Type.IsReferenceType && param.OriginalDefinition.Type is ITypeParameterSymbol { NullableAnnotation: NullableAnnotation.None };
    }

    private const string FromBodyAttribute = "Microsoft.AspNetCore.Mvc.FromBodyAttribute";

    private static bool Derives(INamedTypeSymbol? type, string baseName)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == baseName)
                return true;
        }
        return false;
    }

    /// <summary>True if a value of this type may be null on the wire: a parameter's, a property's, or the result of a hub method (#474).</summary>
    public static bool IsNullable(ITypeSymbol type)
    {
        // Value type wrapped in Nullable<T>.
        if (type is INamedTypeSymbol named
            && named.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
            return true;

        // Reference type with NRT annotation. A value type has the annotation and is no
        // Nullable<T> where it stands for the T of a T? without "where T : struct": such a T? is
        // T itself, which is never null (Range<DateOnly>.From of Range<T> { T? From }, #477).
        return type.NullableAnnotation == NullableAnnotation.Annotated && !type.IsValueType;
    }

    /// <summary>
    /// Whether the property has <c>[Required]</c>, also from a property it overrides, as model
    /// validation reads it, or <c>[JsonRequired]</c>, which the serializer reads on the property alone.
    /// </summary>
    public static bool HasRequiredAttribute(IPropertySymbol prop)
        => Extraction.InheritedAttributes.Of(prop).Any(a => a.AttributeClass?.ToDisplayString() == RequiredAttribute)
           || prop.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == "System.Text.Json.Serialization.JsonRequiredAttribute");

    /// <summary>
    /// Finds the primary-constructor parameter backing a positional record
    /// property, or null when the property is not a positional parameter.
    /// Exposed so extraction can read <see cref="IParameterSymbol.ExplicitDefaultValue"/>.
    /// </summary>
    public static IParameterSymbol? FindPositionalRecordParameter(IPropertySymbol prop, INamedTypeSymbol record)
    {
        // The synthesized backing property of a positional record parameter shares
        // the same name as the parameter and is auto-implemented. Roslyn surfaces
        // the primary-constructor parameters as constructor.Parameters; matching by
        // name (case-sensitive) is sufficient because positional record params
        // produce same-cased properties.
        foreach (var ctor in record.InstanceConstructors)
        {
            // Primary constructor of a positional record has at least one parameter
            // and is the one whose syntax is the record declaration itself.
            if (ctor.DeclaringSyntaxReferences.Length == 0)
                continue;

            foreach (var syntaxRef in ctor.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is not RecordDeclarationSyntax)
                    continue;

                foreach (var parameter in ctor.Parameters)
                {
                    if (parameter.Name == prop.Name)
                        return parameter;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Whether model binding refuses a query or a form without the key of the member (#275,
    /// <c>CollectionBindingTests</c>): <c>[BindRequired]</c> on it, or a member that is null
    /// without its key and that model validation demands. Null without the key is a property
    /// without an initializer or with the null-forgiving one, and a positional record's parameter
    /// without a default; demanded is a member with <c>[Required]</c> or a reference annotated as
    /// never null. The <c>required</c> modifier demands nothing of model binding.
    /// <para>
    /// A property counts as null without its key only where nothing in the source of the bound
    /// type can have set it: no constructor of the type or of a base sets it or calls a method
    /// (which might set it), every base's source is at hand, and its getter is the compiler's.
    /// Otherwise the member may have a value, and nothing is refused.
    /// </para>
    /// </summary>
    /// <param name="prop">The member.</param>
    /// <param name="boundType">The type model binding creates, which has the member or inherits it.</param>
    /// <param name="parameter">The constructor's parameter model binding asks instead of the property, or null.</param>
    /// <param name="bindRequired">Whether <c>[BindRequired]</c> applies to the member.</param>
    public static bool IsRefusedWithoutKey(IPropertySymbol prop, INamedTypeSymbol boundType, IParameterSymbol? parameter, bool bindRequired)
    {
        if (bindRequired)
            return true;
        if (!prop.Type.IsReferenceType && prop.Type.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T)
            return false;

        var nullWithoutKey = parameter is not null
            ? !parameter.HasExplicitDefaultValue
            : (!HasInitializer(prop) || HasNullInitializer(prop)) && !MayBeSetWithoutKey(prop, boundType);
        var demanded = HasRequiredAttribute(prop)
            || (parameter is not null && parameter.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == RequiredAttribute))
            || IsNonNullableReference(prop.Type);
        return nullWithoutKey && demanded;
    }

    /// <summary>
    /// Whether something in the source can give the property a value before model binding looks
    /// for its key (#275): a getter of its own, a constructor of the bound type or of a base that
    /// assigns it or calls a method, or a base whose source is not at hand.
    /// </summary>
    private static bool MayBeSetWithoutKey(IPropertySymbol prop, INamedTypeSymbol boundType)
    {
        foreach (var reference in prop.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax() is PropertyDeclarationSyntax declaration
                && (declaration.ExpressionBody is not null
                    || declaration.AccessorList?.Accessors.Any(a => a.Body is not null || a.ExpressionBody is not null) == true))
            {
                return true;
            }
        }

        for (var type = boundType; type is { SpecialType: not SpecialType.System_Object }; type = type.BaseType)
        {
            if (type.DeclaringSyntaxReferences.Length == 0)
                return true;
            foreach (var constructor in type.InstanceConstructors.Where(c => !c.IsImplicitlyDeclared))
            {
                foreach (var reference in constructor.DeclaringSyntaxReferences)
                {
                    if (reference.GetSyntax() is not ConstructorDeclarationSyntax syntax)
                        continue;
                    SyntaxNode? body = (SyntaxNode?)syntax.Body ?? syntax.ExpressionBody;
                    if (body is null)
                        continue;
                    if (body.DescendantNodesAndSelf().Any(n => n is InvocationExpressionSyntax
                        || (n is AssignmentExpressionSyntax assignment && Names(assignment.Left, prop.Name))))
                    {
                        return true;
                    }
                }
            }
        }
        return false;

        static bool Names(ExpressionSyntax target, string name) => target switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText == name,
            MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax or BaseExpressionSyntax } access => access.Name.Identifier.ValueText == name,
            _ => false,
        };
    }

    /// <summary>A reference type the nullable context annotates as never null.</summary>
    private static bool IsNonNullableReference(ITypeSymbol type)
        => type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.NotAnnotated;

    /// <summary>
    /// Whether the property's initializer is <c>null</c> or <c>default</c>, behind any number of
    /// null-forgiving operators and parentheses: <c>= default!</c>, <c>= null!</c>,
    /// <c>= default(string)!</c>. Such an initializer gives a reference no value (#274).
    /// </summary>
    private static bool HasNullInitializer(IPropertySymbol prop)
    {
        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not PropertyDeclarationSyntax { Initializer.Value: { } value })
                continue;

            while (true)
            {
                if (value is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SuppressNullableWarningExpression))
                    value = postfix.Operand;
                else if (value is ParenthesizedExpressionSyntax parenthesized)
                    value = parenthesized.Expression;
                else
                    break;
            }

            return value is DefaultExpressionSyntax
                || (value is LiteralExpressionSyntax literal
                    && (literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.NullLiteralExpression)
                        || literal.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.DefaultLiteralExpression)));
        }
        return false;
    }

    /// <summary>
    /// Whether the property's initializer creates the object with no arguments and no object
    /// initializer: <c>= new()</c> or <c>= new T()</c> (#294). Such an object has only what its
    /// type's own code gives it, so a member it demands is still missing.
    /// </summary>
    public static bool HasPlainNewInitializer(IPropertySymbol prop)
    {
        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is not PropertyDeclarationSyntax { Initializer.Value: { } value })
                continue;
            while (value is PostfixUnaryExpressionSyntax postfix && postfix.IsKind(Microsoft.CodeAnalysis.CSharp.SyntaxKind.SuppressNullableWarningExpression))
                value = postfix.Operand;
            return value is BaseObjectCreationExpressionSyntax { Initializer: null } creation
                && (creation.ArgumentList is null || creation.ArgumentList.Arguments.Count == 0);
        }
        return false;
    }

    private static bool HasInitializer(IPropertySymbol prop)
    {
        foreach (var syntaxRef in prop.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax() is PropertyDeclarationSyntax decl
                && decl.Initializer is not null)
            {
                return true;
            }
        }
        return false;
    }
}
