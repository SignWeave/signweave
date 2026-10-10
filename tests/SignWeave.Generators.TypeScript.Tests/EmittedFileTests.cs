namespace SignWeave.Generators.TypeScript.Tests;

public sealed class EmittedFileTests
{
    [Fact]
    public void Contents_Have_Lf_Line_Endings_On_Every_Os()
    {
        var file = new EmittedFile("schema.ts", "export {};\r\n// end\r\n");

        Assert.Equal("export {};\n// end\n", file.Contents);
    }

    [Fact]
    public void Contents_Set_Through_A_With_Expression_Have_Lf_Line_Endings_Too()
    {
        var file = new EmittedFile("schema.ts", "") with { Contents = "a\r\nb" };

        Assert.Equal("a\nb", file.Contents);
    }
}
