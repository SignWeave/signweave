using SignWeave.Generators.TypeScript.Tests.Integration;
using SignWeave.Tests.Backends;

namespace SignWeave.Generators.TypeScript.Tests.Emitters;

/// <summary>
/// #119 for the TypeScript client: an operation under an attribute that carries its
/// authorization requirements itself has the 401 and the 403 arm. The backend is
/// <see cref="InlineBackends.RequirementData"/>; what the middleware answers for it is pinned by
/// <c>RequirementDataAuthorizationTests</c> in the .NET generator's tests.
/// </summary>
public sealed class RequirementDataArmsTests
{
    private const string Guarded =
        "Promise<ApiResponse<200, string[]> | ApiResponseNoBody<401> | ApiResponseNoBody<403> "
        + "| UnexpectedResponse>;";

    private static readonly Lazy<string> Client = new(()
        => RecordedRequests.Generate(InlineBackend.Compile(InlineBackends.RequirementData)).First(f => f.RelativePath == "rest-client.ts").Contents);

    [Theory]
    [InlineData("perm")]
    [InlineData("staff")]
    [InlineData("inherited")]
    public void A_Guarded_Operation_Has_The_401_And_The_403_Arm(string method)
    {
        Assert.Contains($"    {method}(options?: RequestOptions): {Guarded}", Client.Value);
    }

    [Fact]
    public void AllowAnonymous_Leaves_The_Value()
    {
        Assert.Contains("    open(options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client.Value);
        Assert.Contains("    free(options?: RequestOptions): Promise<ApiResponse<200, string[]> | UnexpectedResponse>;", Client.Value);
    }
}
