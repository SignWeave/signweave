using Xunit;

namespace SignWeave.Generators.DotNet.Tests;

public sealed class NamingTests
{
    [Theory]
    [InlineData("MyCompany.Core", "MyCompanyCore")]
    [InlineData("Company.Product.Api", "CompanyProductApi")]
    [InlineData("SampleBackend", "SampleBackend")]
    [InlineData("My-Project", "MyProject")]
    [InlineData("My Project", "MyProject")]
    [InlineData("9Lives", "_9Lives")]
    [InlineData("...", "_")]
    [InlineData("", "_")]
    public void SanitizeIdentifier_Produces_A_Valid_Bare_CSharp_Identifier(string input, string expected)
    {
        Assert.Equal(expected, Naming.SanitizeIdentifier(input));
    }
}
