using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using SignWeave.Core.IR;

namespace SignWeave.Roslyn.Analysis;

/// <summary>
/// Walks Program.cs (and any other source) for the standard ASP.NET Core JSON
/// configuration patterns and extracts a <see cref="SerializationContext"/>.
/// Falls back to <see cref="NamingConvention.AsWritten"/> defaults plus warnings
/// when configuration is not statically detectable.
/// </summary>
internal static class JsonOptionsDetector
{
    public static (SerializationContext Context, IReadOnlyList<string> Warnings) Detect(Compilation compilation)
    {
        var rest = new SurfaceFindings();
        var signalR = new SurfaceFindings();

        foreach (var tree in compilation.SyntaxTrees)
        {
            var root = tree.GetRoot();
            var semanticModel = compilation.GetSemanticModel(tree);

            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member)
                    continue;

                var calleeName = member.Name.Identifier.ValueText;

                if (calleeName == "AddJsonOptions")
                    AbsorbLambda(invocation, rest, semanticModel);
                else if (calleeName == "AddJsonProtocol")
                    AbsorbLambda(invocation, signalR, semanticModel);
            }
        }

        var warnings = new List<string>();
        var restContext = BuildJsonContext(rest, "REST (AddJsonOptions)", warnings);
        var signalRContext = BuildJsonContext(signalR, "SignalR (AddJsonProtocol)", warnings);

        return (
            new SerializationContext { Rest = restContext, SignalR = signalRContext },
            warnings);
    }

    private static void AbsorbLambda(InvocationExpressionSyntax invocation, SurfaceFindings findings, SemanticModel semanticModel)
    {
        if (invocation.ArgumentList.Arguments.Count != 1)
            return;

        var arg = invocation.ArgumentList.Arguments[0].Expression;
        SyntaxNode? body = arg switch
        {
            SimpleLambdaExpressionSyntax simple => simple.Body,
            ParenthesizedLambdaExpressionSyntax parens => parens.Body,
            _ => null,
        };
        if (body is null)
            return;

        // Pass 1: walk the lambda body itself for the two patterns we recognise.
        AbsorbBody(body, findings);

        // Pass 2: if the lambda body delegates to a local method (e.g. `o => ConfigureJson(o.X)`),
        // resolve that method and walk its body too. One level deep.
        foreach (var nestedInvocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            var symbol = semanticModel.GetSymbolInfo(nestedInvocation).Symbol;
            if (symbol is not IMethodSymbol method)
                continue;
            if (method.DeclaringSyntaxReferences.Length == 0)
                continue;

            foreach (var syntaxRef in method.DeclaringSyntaxReferences)
            {
                if (syntaxRef.GetSyntax() is MethodDeclarationSyntax decl
                    && decl.Body is not null)
                {
                    AbsorbBody(decl.Body, findings);
                }
                else if (syntaxRef.GetSyntax() is LocalFunctionStatementSyntax localFunction
                    && localFunction.Body is not null)
                {
                    AbsorbBody(localFunction.Body, findings);
                }
            }
        }
    }

    private static void AbsorbBody(SyntaxNode body, SurfaceFindings findings)
    {
        foreach (var assignment in body.DescendantNodesAndSelf().OfType<AssignmentExpressionSyntax>())
        {
            if (assignment.Left is MemberAccessExpressionSyntax leftMember
                && leftMember.Name.Identifier.ValueText == "PropertyNamingPolicy")
            {
                if (TryReadJsonNamingPolicy(assignment.Right, out var naming))
                    findings.PropertyNaming = naming;
            }
        }

        foreach (var add in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
        {
            if (add.Expression is not MemberAccessExpressionSyntax addMember)
                continue;
            if (addMember.Name.Identifier.ValueText != "Add")
                continue;
            if (!IsConvertersAdd(addMember))
                continue;
            if (add.ArgumentList.Arguments.Count != 1)
                continue;
            if (add.ArgumentList.Arguments[0].Expression is not ObjectCreationExpressionSyntax creation)
                continue;

            var typeName = creation.Type switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                QualifiedNameSyntax qn => qn.Right.Identifier.ValueText,
                _ => null,
            };

            if (typeName != "JsonStringEnumConverter")
                continue;

            if (creation.ArgumentList?.Arguments.Count >= 1
                && TryReadJsonNamingPolicy(creation.ArgumentList.Arguments[0].Expression, out var enumNaming))
            {
                findings.EnumNaming = enumNaming;
            }
        }
    }

    private static bool IsConvertersAdd(MemberAccessExpressionSyntax addMember)
    {
        if (addMember.Expression is MemberAccessExpressionSyntax convertersMember
            && convertersMember.Name.Identifier.ValueText == "Converters")
        {
            return true;
        }
        return false;
    }

    private static bool TryReadJsonNamingPolicy(ExpressionSyntax expr, out NamingConvention naming)
    {
        if (expr is MemberAccessExpressionSyntax member)
        {
            var enumName = member.Expression switch
            {
                IdentifierNameSyntax id => id.Identifier.ValueText,
                MemberAccessExpressionSyntax inner => inner.Name.Identifier.ValueText,
                _ => null,
            };

            if (enumName == "JsonNamingPolicy")
            {
                naming = MapPolicy(member.Name.Identifier.ValueText);
                return true;
            }
        }

        naming = NamingConvention.AsWritten;
        return false;
    }

    private static NamingConvention MapPolicy(string memberName) => memberName switch
    {
        "CamelCase" => NamingConvention.CamelCase,
        "SnakeCaseLower" => NamingConvention.SnakeCase,
        "KebabCaseLower" => NamingConvention.KebabCase,
        "SnakeCaseUpper" => NamingConvention.ScreamingSnakeCase,
        _ => NamingConvention.AsWritten,
    };

    private static JsonContext BuildJsonContext(SurfaceFindings findings, string surfaceLabel, List<string> warnings)
    {
        if (findings.PropertyNaming is null && findings.EnumNaming is null)
        {
            warnings.Add(
                $"No JSON naming configuration detected for {surfaceLabel}. Falling back to AsWritten policy "
                + $"for property and enum naming. Set serialization.{(surfaceLabel.StartsWith("REST") ? "rest" : "signalR")}.* "
                + "in signweave.yaml to override.");
        }

        return new JsonContext
        {
            PropertyNaming = findings.PropertyNaming ?? NamingConvention.AsWritten,
            DefaultEnumNaming = findings.EnumNaming ?? NamingConvention.AsWritten,
        };
    }

    private sealed class SurfaceFindings
    {
        public NamingConvention? PropertyNaming;
        public NamingConvention? EnumNaming;
    }
}
