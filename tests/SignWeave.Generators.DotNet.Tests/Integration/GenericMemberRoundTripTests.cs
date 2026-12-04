using System.Diagnostics;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #301: a generic type with a nullable member of its type parameter (<c>T? Value</c>). The
/// record parameter of such a member has no default: <c>= null</c> does not compile for an
/// unconstrained <c>T</c> (CS1750), and <c>= default</c> with a rule that leaves the default out
/// would drop a <c>0</c> or a <c>false</c> the caller gave. So the caller always gives the value,
/// and it is sent as given, <c>null</c> included, over REST and over a hub. The backend is
/// <see cref="InlineBackends.GenericMembers"/>, hosted in memory; <c>Seeded&lt;T&gt;</c> puts its
/// own value into the member where the key is missing, so a value that was left out would show.
/// </summary>
public sealed class GenericMemberRoundTripTests : IDisposable
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.GenericMembers));

    private static readonly Lazy<InlineHubClient> HubClient = new(() => InlineHubClient.Generate(InlineBackends.GenericMembers));

    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-generic-" + Guid.NewGuid());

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

    private static string Contracts => Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public void A_Nullable_Member_Of_A_Type_Parameter_Has_No_Default_And_No_Rule_To_Leave_It_Out()
    {
        Assert.Contains("public sealed record Box<T>(T? Value);", Contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record Seeded<T>(T? Value);", Contracts, StringComparison.Ordinal);
        // The member behind it keeps its default, as a member behind any argument does (#223).
        Assert.Contains(
            "public sealed record Pair<T>(T? First, [property: global::System.Text.Json.Serialization.JsonIgnore(Condition = global::System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Note = null);",
            Contracts, StringComparison.Ordinal);
    }

    /// <summary>What the caller gives arrives as given: the server echoes the value it bound.</summary>
    [Theory]
    [InlineData("NumberAsync", "Box`1", typeof(int), 0, """{"value":0}""")]
    [InlineData("NumberAsync", "Box`1", typeof(int), 5, """{"value":5}""")]
    [InlineData("FlagAsync", "Box`1", typeof(bool), false, """{"value":false}""")]
    [InlineData("TextAsync", "Box`1", typeof(string), null, """{"value":null}""")]
    [InlineData("TextAsync", "Box`1", typeof(string), "", """{"value":""}""")]
    [InlineData("SeededNumberAsync", "Seeded`1", typeof(int), 0, """{"value":0}""")]
    [InlineData("SeededFlagAsync", "Seeded`1", typeof(bool), false, """{"value":false}""")]
    public async Task The_Value_The_Caller_Gives_Arrives(string method, string type, Type argument, object? value, string echoed)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);
        var record = Create(Client.Value.Type(type), argument, value);

        var arrived = await Client.Value.ValueAsync(backend, "BoxClient", method, record);

        Assert.Equal(record, arrived);
        Assert.Equal(echoed, Json(arrived!));
    }

    [Theory]
    [InlineData("seeded-number", """{"value":7}""")]
    [InlineData("seeded-flag", """{"value":true}""")]
    public async Task Premise_Without_The_Key_The_Server_Has_A_Value_Of_Its_Own(string route, string echoed)
    {
        // So a 0 or a false that the client left out would arrive as 7 or true.
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);

        Assert.Equal(echoed, await Post(backend, route, "{}"));
    }

    [Fact]
    public async Task A_Member_Behind_One_Of_A_Type_Parameter_Can_Still_Be_Left_Out()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);
        var constructor = Client.Value.Type("Pair`1").MakeGenericType(typeof(int)).GetConstructors().Single();

        var arrived = await Client.Value.ValueAsync(backend, "BoxClient", "PairAsync", constructor.Invoke([0, Type.Missing]));

        Assert.Equal(constructor.Invoke([0, null]), arrived);
    }

    [Theory]
    [InlineData("ReadNumberAsync", typeof(int), 7)]
    [InlineData("ReadTextAsync", typeof(string), null)]
    public async Task What_The_Server_Writes_Is_Read(string method, Type argument, object? value)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);

        Assert.Equal(Create(Client.Value.Type("Box`1"), argument, value), await Client.Value.ValueAsync(backend, "BoxClient", method));
    }

    [Fact]
    public async Task Generic_Types_That_Use_Their_Type_Parameter_Elsewhere_Or_Not_At_All_Arrive()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers);
        var marker = Activator.CreateInstance(Client.Value.Type("Marker`1").MakeGenericType(typeof(int)), "m")!;
        var wrap = Activator.CreateInstance(Client.Value.Type("Wrap`1").MakeGenericType(typeof(int)), marker)!;
        var clash = Activator.CreateInstance(Client.Value.Type("Clash`2").MakeGenericType(typeof(string), typeof(int)), 3)!;

        Assert.Equal(marker, await Client.Value.ValueAsync(backend, "BoxClient", "MarkAsync", marker));
        Assert.Equal(wrap, await Client.Value.ValueAsync(backend, "BoxClient", "WrapAsync", wrap));
        Assert.Equal(clash, await Client.Value.ValueAsync(backend, "BoxClient", "ClashAsync", clash));
    }

    /// <summary>The hub's JSON protocol gets what the caller gives as well.</summary>
    [Theory]
    [InlineData("SendNumberAsync", "Box`1", typeof(int), 0, """{"value":0}""")]
    [InlineData("SendSeededAsync", "Seeded`1", typeof(int), 0, """{"value":0}""")]
    [InlineData("SendTextAsync", "Box`1", typeof(string), null, """{"value":null}""")]
    public async Task The_Value_The_Caller_Gives_Arrives_At_The_Hub(string method, string type, Type argument, object? value, string echoed)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.GenericMembers, listen: true);
        await using var facade = HubClient.Value.Connect(backend);
        object hub = InlineHubClient.Hub(facade, "Generic");
        var record = Create(HubClient.Value.Type(type), argument, value);

        var task = (Task)hub.GetType().GetMethod(method)!.Invoke(hub, [record, CancellationToken.None])!;
        await task;
        var arrived = task.GetType().GetProperty("Result")!.GetValue(task)!;

        Assert.Equal(record, arrived);
        Assert.Equal(echoed, Json(arrived));
    }

    [Fact(Timeout = 300_000)]
    public async Task The_Generated_Project_Builds_For_Every_Target_Framework()
    {
        await Task.Yield(); // make this genuinely async so xUnit Timeout is honoured
        foreach (var file in Client.Value.Files)
        {
            var path = Path.Combine(_outputDir, file.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, file.Contents);
        }

        // Without --framework: every framework of the project, netstandard2.0 included.
        var start = new ProcessStartInfo("dotnet", $"build \"{Path.Combine(_outputDir, "Backend.Client.csproj")}\" --verbosity minimal --nologo")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Failed to start dotnet.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();

        Assert.True(process.ExitCode == 0, $"dotnet build failed with exit code {process.ExitCode}.\nstdout:\n{stdout}\n\nstderr:\n{await stderr}");
    }

    private static object Create(Type generic, Type argument, object? value)
        => generic.MakeGenericType(argument).GetConstructors().Single().Invoke([value]);

    private static async Task<string> Post(InlineBackend backend, string route, string json)
    {
        using var http = new HttpClient(backend.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        using var response = await http.PostAsync($"api/box/{route}", content);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>The record that arrived, written as the server writes it.</summary>
    private static string Json(object record)
        => System.Text.Json.JsonSerializer.Serialize(new { value = record.GetType().GetProperty("Value")!.GetValue(record) });
}
