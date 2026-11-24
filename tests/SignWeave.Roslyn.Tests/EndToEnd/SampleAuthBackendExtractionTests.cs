using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.EndToEnd;

/// <summary>
/// Extracts samples/SampleAuthBackend and checks the 401 arms derived from its
/// [Authorize] metadata (#44 / ADR 0018). The in-memory compilation lacks the JwtBearer
/// package, which only affects Program.cs/TokenIssuer — the extractor reads the controllers.
/// </summary>
public sealed class SampleAuthBackendExtractionTests
{
    private static Model ExtractSampleAuthBackend()
    {
        var compilation = CompilationFixture.BuildFromFolder(LocateSampleAuthBackendFolder(), "SampleAuthBackend");
        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "SampleAuthBackend",
            Target = "typescript",
        }).Model;
    }

    private static IEnumerable<int> Statuses(Model model, string resource, string operation)
        => model.Rest.Single(r => r.Name == resource).Operations.Single(o => o.Name == operation).Responses.Select(r => r.StatusCode);

    [Fact]
    public void Controller_Level_Authorize_Adds_401_To_Notifications_List()
        => Assert.Equal([200, 401], Statuses(ExtractSampleAuthBackend(), "Notifications", "List"));

    [Fact]
    public void Action_Level_Authorize_Adds_401_To_Auth_Expire()
        => Assert.Equal([200, 401], Statuses(ExtractSampleAuthBackend(), "Auth", "Expire"));

    [Fact]
    public void Login_Without_Authorization_Metadata_Has_No_401_But_The_400_Of_Its_Body()
        => Assert.Equal([200, 400], Statuses(ExtractSampleAuthBackend(), "Auth", "Login"));

    private static string LocateSampleAuthBackendFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "samples", "SampleAuthBackend");
            if (File.Exists(Path.Combine(candidate, "SampleAuthBackend.csproj")))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate samples/SampleAuthBackend from " + AppContext.BaseDirectory);
    }
}
