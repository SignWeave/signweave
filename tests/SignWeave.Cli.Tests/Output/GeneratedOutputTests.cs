using System.Text.Json;
using SignWeave.Output;
using Xunit;

namespace SignWeave.Cli.Tests.Output;

/// <summary>
/// #125, ADR 0024 decision 3: every run writes a manifest of the files it generated, and the next
/// run deletes what the previous manifest lists but is no longer generated. Nothing else is touched.
/// </summary>
public sealed class GeneratedOutputTests : IDisposable
{
    private const string Version = "1.0.0-beta.2";

    private readonly string _out = Path.Combine(Path.GetTempPath(), "signweave-output-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        { Directory.Delete(_out, recursive: true); }
        catch { /* best effort */ }
    }

    private string At(string relative) => Path.Combine(_out, relative);

    private void Seed(string relative, string contents = "hand-written")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(At(relative))!);
        File.WriteAllText(At(relative), contents);
    }

    private static IReadOnlyList<(string RelativePath, string Contents)> Files(params string[] paths)
        => paths.Select(p => (p, "// " + p)).ToList();

    private string[] ManifestEntries()
        => JsonDocument.Parse(File.ReadAllText(At(GeneratedOutput.ManifestFileName)))
            .RootElement.GetProperty("files").EnumerateArray().Select(e => e.GetString()!).ToArray();

    [Fact]
    public void Writes_A_Sorted_Manifest_Of_The_Generated_Files()
    {
        GeneratedOutput.Write(_out, Files("schema.ts", "composables/useB.ts", "composables/useA.ts"), Version, skipUnchanged: false);

        Assert.Equal(["composables/useA.ts", "composables/useB.ts", "schema.ts"], ManifestEntries());
        Assert.Equal("// schema.ts", File.ReadAllText(At("schema.ts")));
        Assert.EndsWith("}\n", File.ReadAllText(At(GeneratedOutput.ManifestFileName)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_Manifest_Names_The_Tool_Version()
    {
        // #408: the one place a program reads it from. The same files and version give the same bytes.
        GeneratedOutput.Write(_out, Files("schema.ts", "rest-client.ts"), Version, skipUnchanged: false);

        Assert.Equal(
            """
            {
              "comment": "Written by SignWeave. A later run deletes the listed files it no longer generates; other files are never touched.",
              "generatorVersion": "1.0.0-beta.2",
              "files": [
                "rest-client.ts",
                "schema.ts"
              ]
            }

            """.Replace("\r\n", "\n", StringComparison.Ordinal),
            File.ReadAllText(At(GeneratedOutput.ManifestFileName)));
    }

    [Fact]
    public void Skip_Unchanged_Rewrites_The_Manifest_For_Another_Tool_Version()
    {
        GeneratedOutput.Write(_out, Files("schema.ts"), "0.9.0", skipUnchanged: true);

        var result = GeneratedOutput.Write(_out, Files("schema.ts"), Version, skipUnchanged: true);

        Assert.Empty(result.Written);
        Assert.Contains($"\"generatorVersion\": \"{Version}\"", File.ReadAllText(At(GeneratedOutput.ManifestFileName)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_First_Run_Without_A_Manifest_Deletes_Nothing()
    {
        Seed("composables/useOld.ts", "// from a run before manifests existed");
        Seed("notes.md");

        var result = GeneratedOutput.Write(_out, Files("schema.ts"), Version, skipUnchanged: false);

        Assert.Empty(result.Deleted);
        Assert.True(File.Exists(At("composables/useOld.ts")));
        Assert.True(File.Exists(At("notes.md")));
    }

    [Fact]
    public void Files_No_Longer_Generated_Are_Deleted_With_Directories_They_Leave_Empty()
    {
        GeneratedOutput.Write(_out, Files("schema.ts", "hub-client.ts", "composables/useHub.ts", "hooks/x/useY.ts", "hooks/keep.ts"), Version, skipUnchanged: false);
        Seed("composables/mine.ts");

        var result = GeneratedOutput.Write(_out, Files("schema.ts", "hooks/keep.ts"), Version, skipUnchanged: false);

        Assert.Equal(
            new[] { "composables/useHub.ts", "hooks/x/useY.ts", "hub-client.ts" }.Select(p => Path.GetFullPath(At(p))),
            result.Deleted.Order());
        Assert.False(File.Exists(At("hub-client.ts")));
        Assert.False(Directory.Exists(At("hooks/x")));       // emptied by the deletion
        Assert.True(Directory.Exists(At("hooks")));          // still holds keep.ts
        Assert.True(File.Exists(At("composables/mine.ts"))); // never listed, never touched
        Assert.Equal(["hooks/keep.ts", "schema.ts"], ManifestEntries());
    }

    [Fact]
    public void A_Case_Only_Rename_Keeps_The_New_File()
    {
        GeneratedOutput.Write(_out, Files("composables/useorders.ts"), Version, skipUnchanged: false);

        GeneratedOutput.Write(_out, Files("composables/useOrders.ts"), Version, skipUnchanged: false);

        Assert.Equal("// composables/useOrders.ts", File.ReadAllText(At("composables/useOrders.ts")));
        Assert.Equal(["composables/useOrders.ts"], ManifestEntries());
    }

    [Fact]
    public void Manifest_Entries_Outside_The_Output_Folder_Are_Ignored()
    {
        Directory.CreateDirectory(_out);
        var outside = Path.Combine(Path.GetDirectoryName(_out)!, Path.GetFileName(_out) + "-outside.txt");
        File.WriteAllText(outside, "not ours");
        try
        {
            File.WriteAllText(At(GeneratedOutput.ManifestFileName), JsonSerializer.Serialize(new
            {
                files = new[] { "../" + Path.GetFileName(outside), Path.GetFullPath(outside), "schema.ts" },
            }));

            var result = GeneratedOutput.Write(_out, Files("rest-client.ts"), Version, skipUnchanged: false);

            Assert.True(File.Exists(outside));
            Assert.Empty(result.Deleted);
        }
        finally
        {
            File.Delete(outside);
        }
    }

    [Fact]
    public void An_Unreadable_Manifest_Deletes_Nothing_And_Is_Replaced()
    {
        Seed("schema.ts");
        Seed(GeneratedOutput.ManifestFileName, "{ not json");

        var result = GeneratedOutput.Write(_out, Files("rest-client.ts"), Version, skipUnchanged: false);

        Assert.Empty(result.Deleted);
        Assert.True(File.Exists(At("schema.ts")));
        Assert.Equal(["rest-client.ts"], ManifestEntries());
    }

    [Fact]
    public void Skip_Unchanged_Leaves_Identical_Files_And_The_Manifest_Alone()
    {
        GeneratedOutput.Write(_out, Files("schema.ts"), Version, skipUnchanged: true);
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(At("schema.ts"), stamp);
        File.SetLastWriteTimeUtc(At(GeneratedOutput.ManifestFileName), stamp);

        var result = GeneratedOutput.Write(_out, Files("schema.ts"), Version, skipUnchanged: true);

        Assert.Empty(result.Written);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(At("schema.ts")));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(At(GeneratedOutput.ManifestFileName)));
    }
}
