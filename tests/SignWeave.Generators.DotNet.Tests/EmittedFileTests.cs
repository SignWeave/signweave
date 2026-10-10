using Xunit;

namespace SignWeave.Generators.DotNet.Tests;

public sealed class EmittedFileTests
{
    [Fact]
    public void Contents_Have_Lf_Line_Endings_On_Every_Os()
    {
        var file = new EmittedFile("Contracts.cs", "namespace X;\r\n// end\r\n");

        Assert.Equal("namespace X;\n// end\n", file.Contents);
    }

    [Fact]
    public void Contents_Set_Through_A_With_Expression_Have_Lf_Line_Endings_Too()
    {
        var file = new EmittedFile("Contracts.cs", "") with { Contents = "a\r\nb" };

        Assert.Equal("a\nb", file.Contents);
    }
}
