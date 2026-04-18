using Microsoft.CodeAnalysis;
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
            foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (invocation.Expression is not MemberAccessExpressionSyntax member)
                    continue;

                var calleeName = member.Name.Identifier.ValueText;

                if (calleeName == "AddJsonOptions")
                    AbsorbLambda(invocation, rest);
                else if (calleeName == "AddJsonProtocol")
                    AbsorbLambda(invocation, signalR);
            }
        }

        var warnings = new List<string>();
        var restContext = BuildJsonContext(rest, "REST (AddJsonOptions)", warnings);
        var signalRContext = BuildJsonContext(signalR, "SignalR (AddJsonProtocol)", warnings);

        return (
            new SerializationContext { Rest = restContext, SignalR = signalRContext },
            warnings);
    }

    private static void AbsorbLambda(InvocationExpressionSyntax invocation, SurfaceFindings findings)
    {
        // Single argument expected: a lambda. We just walk the lambda body for both
        // patterns (PropertyNamingPolicy assignment and StringEnumConverter add).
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

            // The receiver chain should end in `.Converters` somewhere.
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

            // Constructor arg may be a JsonNamingPolicy.X reference.
            if (creation.ArgumentList?.Arguments.Count >= 1
                && TryReadJsonNamingPolicy(creation.ArgumentList.Arguments[0].Expression, out var enumNaming))
            {
                findings.EnumNaming = enumNaming;
            }
        }
    }

    private static bool IsConvertersAdd(MemberAccessExpressionSyntax addMember)
    {
        // The receiver of `.Add(...)` should be a member-access ending in `.Converters`.
        if (addMember.Expression is MemberAccessExpressionSyntax convertersMember
            && convertersMember.Name.Identifier.ValueText == "Converters")
        {
            return true;
        }
        return false;
    }

    private static bool TryReadJsonNamingPolicy(ExpressionSyntax expr, out NamingConvention naming)
    {
        // We look for `JsonNamingPolicy.X` (or `...JsonNamingPolicy.X`).
        // Extract the rightmost member-access chain.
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
