using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Cli.Tests;

/// <summary>#463: the tests use the temp folder by its physical path.</summary>
public sealed class PhysicalTempFolderTests
{
    [Fact]
    public void Links_Are_Followed_Also_Within_The_Target_Of_A_Link()
    {
        // Creating a link needs a privilege on Windows, where the temp folder is used as it is.
        if (OperatingSystem.IsWindows())
            return;
        var root = Directory.CreateTempSubdirectory("signweave-links-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "real", "inner"));
            Directory.CreateSymbolicLink(Path.Combine(root, "first"), "real");
            Directory.CreateSymbolicLink(Path.Combine(root, "second"), Path.Combine(root, "first", "inner"));

            Assert.Equal(Path.Combine(root, "real", "inner"), PhysicalTempFolder.Physical(Path.Combine(root, "second") + "/"));
            Assert.Equal(root, PhysicalTempFolder.Physical(root));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
