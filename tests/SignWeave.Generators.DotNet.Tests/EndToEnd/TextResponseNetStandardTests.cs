using System.Diagnostics;
using System.Reflection;
using SignWeave.Generators.DotNet.Tests.Integration;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.EndToEnd;

/// <summary>
/// #232 on <c>netstandard2.0</c>: the generated project is built for that framework, and the
/// assembly that comes out of it is called against the hosted
/// <see cref="InlineBackends.TextResponses"/>. The other round trips compile the client in
/// memory against the test's own framework.
/// </summary>
public sealed class TextResponseNetStandardTests : IDisposable
{
    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-text-" + Guid.NewGuid());

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outputDir))
                Directory.Delete(_outputDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort; a failure to clean up must not replace the test's own result.
        }
    }

    [Fact(Timeout = 300_000)]
    public async Task The_Netstandard_Build_Reads_A_String_As_The_Server_Wrote_It()
    {
        foreach (var file in InlineDotNetClient.Generate(InlineBackends.TextResponses).Files)
        {
            var path = Path.Combine(_outputDir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }
        Build(Path.Combine(_outputDir, "Backend.Client.csproj"), "netstandard2.0");
        var built = Directory.GetFiles(_outputDir, "Backend.Client.dll", SearchOption.AllDirectories)
            .Single(path => path.Contains("netstandard2.0", StringComparison.Ordinal) && path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        // From bytes, so that the file is not held and the folder can be deleted. The type by
        // its name: the assembly's other types need packages this test does not load.
        var client = Assembly.Load(File.ReadAllBytes(built)).GetType("Backend.Client.Rest.TextClient", throwOnError: true)!;

        await using var backend = await InlineBackend.HostAsync(InlineBackends.TextResponses);

        async Task<object?> CallAsync(string method, string? accept, params object?[] arguments)
        {
            using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
            if (accept is not null)
                http.DefaultRequestHeaders.Add("Accept", accept);
            var task = (Task)client.GetMethod(method)!.Invoke(Activator.CreateInstance(client, http, null), [.. arguments, CancellationToken.None])!;
            await task;
            return task.GetType().GetProperty("Result")!.GetValue(task);
        }

        foreach (var accept in new[] { null, "application/json" })
        {
            Assert.Equal("plain", await CallAsync("PlainAsync", accept));
            Assert.Equal("123", await CallAsync("DigitsAsync", accept));
            Assert.Equal("\"q\"", await CallAsync("QuotedAsync", accept));
            Assert.Equal("typed", await CallAsync("TypedAsync", accept));
            Assert.Equal("grüße", await CallAsync("LatinAsync", accept));
            Assert.Equal("Ok { Value = found }", (await CallAsync("FoundAsync", accept, 1))!.ToString());
            Assert.Equal("BadRequest { Value = refused }", (await CallAsync("RefusedAsync", accept))!.ToString());
        }
    }

    private static void Build(string project, string targetFramework)
    {
        var start = new ProcessStartInfo("dotnet", $"build \"{project}\" --framework {targetFramework} --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0, $"dotnet build {targetFramework} failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{stderr.Result}");
    }
}
