using SignWeave.Core.Diagnostics;
using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// ADR 0017: response arms that share a status code merge into one arm instead of the first
/// one silently winning.
/// </summary>
public sealed class ResponseMergeTests
{
    private static (RestOperation Operation, List<SignWeaveDiagnostic> Warnings) Extract(string returnType)
    {
        var compilation = CompilationFixture.Build($$"""
            using Microsoft.AspNetCore.Http.HttpResults;
            using Microsoft.AspNetCore.Mvc;
            namespace Test;
            public sealed record A(int X);
            public sealed record B(string Y);
            [ApiController, Route("t")]
            public sealed class TController : ControllerBase
            {
                [HttpGet] public {{returnType}} Get() => default!;
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        var warnings = new List<SignWeaveDiagnostic>();
        var controller = Assert.Single(Discovery.Run(compilation).Controllers);
        var resource = RestExtractor.Extract(controller, new TypeRegistry(), new FilterContext("typescript", null), diagnostics: warnings)!;
        return (Assert.Single(resource.Operations), warnings);
    }

    private static TypeId Target(TypeRef typeRef) => Assert.IsType<NamedTypeRef>(typeRef).Target;

    [Fact]
    public void Same_Status_Different_Bodies_Merge_Into_One_Arm_With_Both_Bodies_And_Warn()
    {
        var (op, warnings) = Extract("Results<Ok<A>, Ok<B>>");

        var ok = Assert.Single(op.Responses);
        Assert.Equal(200, ok.StatusCode);
        Assert.Equal([new TypeId("Test.A"), new TypeId("Test.B")], ok.BodyTypes.Select(Target));
        Assert.False(ok.IsBodyOptional);
        var warning = Assert.Single(warnings);
        Assert.Equal("SW2004", warning.Code);
        Assert.Equal("T.Get", warning.Subject);
        Assert.Contains("200", warning.Message);
    }

    [Theory]
    [InlineData("Results<NotFound, NotFound<A>>")]
    [InlineData("Results<NotFound<A>, NotFound>")]
    public void Bodyless_And_Typed_Arm_Of_One_Status_Make_The_Body_Optional_In_Either_Order(string returnType)
    {
        var (op, warnings) = Extract(returnType);

        var notFound = Assert.Single(op.Responses);
        Assert.Equal(404, notFound.StatusCode);
        Assert.Equal(new TypeId("Test.A"), Target(Assert.Single(notFound.BodyTypes)));
        Assert.True(notFound.IsBodyOptional);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Identical_Bodies_Merge_Without_Warning()
    {
        var (op, warnings) = Extract("Results<Ok<A>, Ok<A>>");

        var ok = Assert.Single(op.Responses);
        Assert.Equal(new TypeId("Test.A"), Target(Assert.Single(ok.BodyTypes)));
        Assert.False(ok.IsBodyOptional);
        Assert.Empty(warnings);
    }

    [Fact]
    public void Two_Bodyless_Arms_Stay_Bodyless()
    {
        var (op, _) = Extract("Results<Ok<A>, ForbidHttpResult, ForbidHttpResult>");

        var forbidden = Assert.Single(op.Responses, r => r.StatusCode == 403);
        Assert.Empty(forbidden.BodyTypes);
        Assert.False(forbidden.IsBodyOptional);
    }

    [Fact]
    public void Arms_Are_Ordered_Success_First_Then_By_Ascending_Status()
    {
        var (op, _) = Extract("Results<NotFound, Created<A>, BadRequest<string>, Ok<A>, Conflict>");

        Assert.Equal([200, 201, 400, 404, 409], op.Responses.Select(r => r.StatusCode));
    }
}
