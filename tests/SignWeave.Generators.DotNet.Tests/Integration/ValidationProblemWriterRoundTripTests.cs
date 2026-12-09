using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #367: under <c>AddProblemDetails()</c>, registered after <c>AddControllers()</c>, a validation
/// problem that a controller action declares for 400 and answers through the problem writer
/// arrives without its <c>errors</c>, next to model validation's 400, which has them. The client
/// has <c>errors</c> nullable, the arm stays; one client reads both answers against a hosted
/// backend.
/// </summary>
public sealed class ValidationProblemWriterRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(ValidationProblemWriterBackends.Harbor(ValidationProblemWriterBackends.After), validationArm: true));

    [Fact]
    public void The_Errors_Are_Nullable_And_The_Operation_Is_Named()
    {
        var contracts = Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents;

        Assert.Contains("global::System.Collections.Generic.IReadOnlyDictionary<string, string[]>? Errors", contracts, StringComparison.Ordinal);
        Assert.Equal(["Crates.Upload"], Client.Value.Diagnostics.Where(d => d.Code == "SW2037").Select(d => d.Subject));
        Assert.Contains("public sealed record BadRequest(global::Backend.Client.Contracts.HttpValidationProblemDetails? Value) : CratesUploadResult(400);", Client.Value.RestClients, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_AddProblemDetails_Nothing_Changes()
    {
        var client = InlineDotNetClient.Generate(ValidationProblemWriterBackends.Harbor(ValidationProblemWriterBackends.Without), validationArm: true);

        Assert.Contains("global::System.Collections.Generic.IReadOnlyDictionary<string, string[]> Errors", client.Files.Single(f => f.RelativePath == "Contracts.cs").Contents, StringComparison.Ordinal);
        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2037");
    }

    [Theory]
    [InlineData(ValidationProblemWriterBackends.After, false)]
    [InlineData(ValidationProblemWriterBackends.Without, true)]
    public async Task The_Actions_Own_400_Has_Its_Errors_Only_Where_Mvcs_Writer_Does_Not_Write_It(string setup, bool withErrors)
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(ValidationProblemWriterBackends.Harbor(setup));

        var empty = client.Create("CratesUploadForm", Activator.CreateInstance(client.Type("FileUpload"), new MemoryStream(), "empty.txt", "text/plain"));
        var (_, result) = await client.ResultAsync(backend, "CratesClient", "UploadAsync", empty);

        Assert.Equal("BadRequest", result!.GetType().Name);
        var problem = Member(result, "Value")!;
        Assert.Equal(400, Member(problem, "Status"));
        var errors = (IReadOnlyDictionary<string, string[]>?)Member(problem, "Errors");
        if (withErrors)
            Assert.Equal(["Empty."], errors!["file"]);
        else
            Assert.Null(errors);

        var full = client.Create("CratesUploadForm", Activator.CreateInstance(client.Type("FileUpload"), new MemoryStream("crate"u8.ToArray()), "crate.txt", "text/plain"));
        var (_, created) = await client.ResultAsync(backend, "CratesClient", "UploadAsync", full);
        Assert.Equal("Created", created!.GetType().Name);
    }

    [Theory]
    [InlineData(ValidationProblemWriterBackends.After)]
    [InlineData(ValidationProblemWriterBackends.Without)]
    public async Task Model_Validations_400_Has_Its_Errors_In_Every_Set_Up(string setup)
    {
        await using var backend = await InlineBackend.HostAsync(ValidationProblemWriterBackends.Harbor(setup));

        // A form without the file: model validation refuses it.
        using var form = new MultipartFormDataContent { { new StringContent("x"), "other" } };
        using var response = await backend.Http.PostAsync("/crates/upload", form);

        Assert.Equal(400, (int)response.StatusCode);
        Assert.Contains("\"errors\":{\"file\":", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static object? Member(object value, string name) => value.GetType().GetProperty(name)!.GetValue(value);
}
