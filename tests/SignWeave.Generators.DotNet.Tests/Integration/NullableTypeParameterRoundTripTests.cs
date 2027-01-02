using System.Collections;
using System.Globalization;
using SignWeave.Tests.Backends;
using SignWeave.Tests.Shared;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #477 and #320: a <c>T?</c> that stands for a value type, and type arguments that are nullable,
/// against <see cref="InlineBackends.NullableTypeParameters"/>. The client compiles for each of
/// them, a value the caller gives arrives, and a null arrives as a null wherever the server's
/// member can be null. <see cref="Client"/> itself is the compile test.
/// </summary>
public sealed class NullableTypeParameterRoundTripTests : IDisposable
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.NullableTypeParameters));

    private readonly string _outputDir = Path.Combine(Path.GetTempPath(), "signweave-dotnet-typeparameter-" + Guid.NewGuid());

    private static string Contracts => Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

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

    [Fact]
    public void The_Constraint_Is_Kept_Where_The_Null_Needs_It_And_Every_Argument_Meets_It()
    {
        Assert.Contains("public sealed record Span<T>(T? From, T? To);", Contracts, StringComparison.Ordinal);
        Assert.Contains("public sealed record Window<T>(T? From, T? To) where T : struct;", Contracts, StringComparison.Ordinal);
        // Passed on to a parameter with the constraint.
        Assert.Contains("public sealed record Nested<T>(", Contracts, StringComparison.Ordinal);
        Assert.Contains("Window<T>? Inner = null) where T : struct;", Contracts, StringComparison.Ordinal);
        // Money is a record class in the client.
        Assert.Contains("public sealed record Mixed<T>(T? From, T Step, global::System.Collections.Generic.IList<T> Steps);", Contracts, StringComparison.Ordinal);
        // No T?: nothing to keep.
        Assert.Contains("public sealed record Change<T>(T Old, T New);", Contracts, StringComparison.Ordinal);
        // A base's T? with a value type for T.
        Assert.Contains("public sealed record IntSpan(int From, int To,", Contracts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Nullable_Type_Argument_Is_Written()
    {
        var rest = Client.Value.RestClients;

        Assert.Contains("JsonNumbersAsync(Span<int?> body,", rest, StringComparison.Ordinal);
        Assert.Contains("JsonTextsAsync(global::System.Collections.Generic.IList<Span<string?>> body,", rest, StringComparison.Ordinal);
        Assert.Contains("JsonWindowAsync(Window<int> body,", rest, StringComparison.Ordinal);
        Assert.Contains("JsonMoneyAsync(Mixed<Money> body,", rest, StringComparison.Ordinal);
        Assert.Contains("JsonMixedAsync(Mixed<int?> body,", rest, StringComparison.Ordinal);
        Assert.Contains("JsonChangeAsync(Change<int> body,", rest, StringComparison.Ordinal);
    }

    /// <summary>A member the caller gives no value for (null here) is left out of the query where it can be null.</summary>
    [Theory]
    [InlineData("SpansClient", "DaysAsync", "Span`1", "DateOnly", "2027-01-02", "2027-02-03", """{"from":"2027-01-02","to":"2027-02-03"}""")]
    [InlineData("DaysClient", "BaseAsync", "Span`1", "DateOnly", "2027-01-02", "2027-02-03", """{"from":"2027-01-02","to":"2027-02-03"}""")]
    [InlineData("SpansClient", "TextsAsync", "Span`1", "string", "a", null, """{"from":"a","to":null}""")]
    [InlineData("SpansClient", "NumbersAsync", "Span`1", "int?", "0", null, """{"from":0,"to":null}""")]
    [InlineData("SpansClient", "LevelsAsync", "Span`1", "Level", "High", "Low", """{"from":1,"to":0}""")]
    [InlineData("SpansClient", "WindowAsync", "Window`1", "DateOnly", null, "2027-02-03", """{"from":null,"to":"2027-02-03"}""")]
    [InlineData("SpansClient", "JsonNumbersAsync", "Span`1", "int?", null, "0", """{"from":null,"to":0}""")]
    [InlineData("SpansClient", "JsonWindowAsync", "Window`1", "int", null, "0", """{"from":null,"to":0}""")]
    public async Task A_Value_And_A_Null_Arrive(string client, string method, string type, string argument, string? from, string? to, string echoed)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var (clr, parse) = Argument(argument);
        var record = Create(type, clr, from is null ? null : parse(from), to is null ? null : parse(to));

        var arrived = await Client.Value.ValueAsync(backend, client, method, record);

        Assert.Equal(record, arrived);
        Assert.Equal(echoed, Json(arrived!));
    }

    [Theory]
    [InlineData("MixedAsync")]
    [InlineData("JsonMixedAsync")]
    public async Task A_Parameter_That_Cannot_Keep_The_Constraint_Keeps_The_Null(string method)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var record = Create("Mixed`1", typeof(int?), null, 4, new List<int?> { 5, 6 });

        var arrived = await Client.Value.ValueAsync(backend, "SpansClient", method, record);

        Assert.Equal("""{"from":null,"step":4,"steps":[5,6]}""", Json(arrived!));
    }

    /// <summary>
    /// Next to an argument the constraint refuses (a struct of the backend, a <c>DayOfWeek</c>,
    /// which is an <c>object</c> here) the others are nullable, also where the query reaches
    /// them through another record, a list or a list of a dictionary.
    /// </summary>
    [Fact]
    public async Task Such_A_Parameter_Is_Sent_From_Every_Depth()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        DateOnly? day = new DateOnly(2027, 1, 2);
        var record = Create(
            "Deep`1", typeof(DateOnly?),
            Create("Limits`1", typeof(DateOnly?), day, day), new Dictionary<string, IList<DateOnly?>> { ["a"] = [day] }, new List<DateOnly?> { day }, null);

        var arrived = await Client.Value.ValueAsync(backend, "SpansClient", "DeepAsync", record);

        Assert.Equal(DeepJson, Json(arrived!));
    }

    /// <summary>A form is a record of its own, with the members' types of the backend.</summary>
    [Fact]
    public async Task So_It_Is_In_A_Form()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var day = new DateOnly(2027, 1, 2);
        var members = new Dictionary<string, object?>
        {
            ["Limits"] = Create("Limits`1", typeof(DateOnly), day, day),
            ["Lists"] = new Dictionary<string, IList<DateOnly>> { ["a"] = [day] },
            ["Days"] = new List<DateOnly> { day },
            ["Last"] = null,
        };
        var constructor = Client.Value.Type("SpansDeepFormForm").GetConstructors().Single();
        var form = constructor.Invoke(constructor.GetParameters().Select(p => members[p.Name!]).ToArray());

        Assert.Equal(DeepJson, Json((await Client.Value.ValueAsync(backend, "SpansClient", "DeepFormAsync", form))!));
    }

    private const string DeepJson =
        """{"limits":{"low":"2027-01-02","high":"2027-01-02"},"lists":{"a":["2027-01-02"]},"days":["2027-01-02"],"last":null}""";

    [Fact]
    public async Task So_Is_One_Next_To_A_Type_That_Is_An_Object_In_The_Client()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        DateOnly? day = new DateOnly(2027, 1, 2);

        var arrived = await Client.Value.ValueAsync(
            backend, "SpansClient", "LessonAsync", Create("Lesson`1", typeof(DateOnly?), Create("Limits`1", typeof(DateOnly?), day, day), null));

        Assert.Equal("""{"limits":{"low":"2027-01-02","high":"2027-01-02"},"last":null}""", Json(arrived!));
    }

    /// <summary>System.Text.Json reads no <c>Dictionary&lt;Guid?, …&gt;</c>, so the argument of a parameter that is a key stays as it is.</summary>
    [Fact]
    public async Task A_Parameter_That_Is_A_Key_Never_Becomes_Nullable()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var day = new DateOnly(2027, 1, 2);

        var counts = await Client.Value.ValueAsync(
            backend, "SpansClient", "CountsAsync", Create("Counts`1", typeof(DateOnly), new Dictionary<DateOnly, int> { [day] = 3 }, day));
        var indexed = await Client.Value.ValueAsync(backend, "SpansClient", "IndexedAsync");

        Assert.Equal("""{"byKey":{"2027-01-02":3},"last":"2027-01-02"}""", Json(counts!));
        Assert.Equal("""{"index":{"byKey":{"High":2}},"last":1}""", Json(indexed!));
    }

    [Fact]
    public async Task A_Struct_Of_The_Backend_Stands_For_Such_A_Parameter()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var money = Client.Value.Type("Money");
        var steps = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(money))!;
        var record = Create("Mixed`1", money, null, Activator.CreateInstance(money, 3), steps);

        var arrived = await Client.Value.ValueAsync(backend, "SpansClient", "JsonMoneyAsync", record);

        Assert.Equal("""{"from":null,"step":{"cents":3},"steps":[]}""", Json(arrived!));
    }

    /// <summary>
    /// A member the server demands has no null of its own, but that of a nullable argument: the
    /// record of <c>Demanded&lt;int?&gt;</c> has an <c>int?</c>, that of a class derived from it an <c>int</c>.
    /// </summary>
    [Fact]
    public async Task A_Demanded_Member_Of_A_Nullable_Argument_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var level = Client.Value.Type("Level");
        async Task<string> SendAsync(string method, object record) => Json((await Client.Value.ValueAsync(backend, "SpansClient", method, record))!);

        Assert.Equal("""{"key":1,"size":2}""", await SendAsync("DemandedNumbersAsync", Create("Demanded`1", typeof(int?), 1, 2, null)));
        Assert.Equal("""{"key":1,"size":0,"note":"n"}""", await SendAsync(
            "DemandedLevelsAsync", Create("Demanded`1", typeof(Nullable<>).MakeGenericType(level), Enum.Parse(level, "High"), Enum.Parse(level, "Low"), "n")));
        Assert.Equal("""{"key":"a","size":"b"}""", await SendAsync("DemandedTextsAsync", Create("Demanded`1", typeof(string), "a", "b", null)));
        Assert.Equal("""{"key":"2027-01-02","size":"2027-02-03"}""", await SendAsync(
            "DemandedDaysAsync", Create("Demanded`1", typeof(DateOnly), new DateOnly(2027, 1, 2), new DateOnly(2027, 2, 3), null)));
        Assert.Contains("public sealed record DemandedInt(int Key, int Size,", Contracts, StringComparison.Ordinal);
        Assert.Equal("""{"key":1,"size":2,"extra":3}""", await SendAsync("DemandedIntAsync", Client.Value.Create("DemandedInt", 1, 2, null, 3)));
        Assert.Equal("""{"key":1,"size":2}""", await SendAsync("DemandedFormAsync", Client.Value.Create("SpansDemandedFormForm", 1, 2, null)));
        Assert.StartsWith("400", await backend.SendAsync("GET", "/api/spans/demanded-numbers?key=1", null), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Elements_Nested_Spans_And_An_Inherited_Member_Arrive()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);
        var items = Create("Items`1", typeof(int), new List<int> { 1, 0 });
        var inherited = Activator.CreateInstance(Client.Value.Type("IntSpan"), 1, 2, "n");
        var nested = Create("Nested`1", typeof(int), Create("Window`1", typeof(int), null, 2));
        object?[] members = [Create("Span`1", typeof(DateOnly), new DateOnly(2027, 1, 2), new DateOnly(2027, 2, 3)), Create("Span`1", typeof(int), 1, 0)];
        var search = Activator.CreateInstance(Client.Value.Type("Search"), members);
        var form = Activator.CreateInstance(Client.Value.Type("SpansFormForm"), members);
        const string Searched = """{"created":{"from":"2027-01-02","to":"2027-02-03"},"count":{"from":1,"to":0}}""";

        Assert.Equal("""{"all":[1,0]}""", Json((await Client.Value.ValueAsync(backend, "SpansClient", "ItemsAsync", items))!));
        Assert.Equal("""{"from":1,"to":2,"note":"n"}""", Json((await Client.Value.ValueAsync(backend, "SpansClient", "InheritedAsync", inherited))!));
        Assert.Equal("""{"inner":{"from":null,"to":2}}""", Json((await Client.Value.ValueAsync(backend, "SpansClient", "JsonNestedAsync", nested))!));
        Assert.Equal(Searched, Json((await Client.Value.ValueAsync(backend, "SpansClient", "SearchAsync", search))!));
        Assert.Equal(Searched, Json((await Client.Value.ValueAsync(backend, "SpansClient", "FormAsync", form))!));
    }

    [Fact]
    public async Task Premise_The_Server_Refuses_A_Null_For_The_Plain_T_And_Takes_One_For_A_Nullable()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.NullableTypeParameters);

        Assert.StartsWith("400", await backend.SendAsync("POST", "/api/spans/json-change", """{"old":null,"new":1}"""), StringComparison.Ordinal);
        Assert.Equal("""200 {"from":null,"to":1}""", await backend.SendAsync("POST", "/api/spans/json-window", """{"from":null,"to":1}"""));
        Assert.Equal("""200 {"from":"0001-01-01","to":"0001-01-01"}""", await backend.SendAsync("GET", "/api/spans/days", null));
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
        await DotNetProcess.SucceedAsync($"build \"{Path.Combine(_outputDir, "Backend.Client.csproj")}\" --verbosity minimal --nologo");
    }

    private static (Type Type, Func<string, object> Parse) Argument(string name) => name switch
    {
        "string" => (typeof(string), text => text),
        "int" => (typeof(int), text => int.Parse(text, CultureInfo.InvariantCulture)),
        "int?" => (typeof(int?), text => int.Parse(text, CultureInfo.InvariantCulture)),
        "DateOnly" => (typeof(DateOnly), text => DateOnly.Parse(text, CultureInfo.InvariantCulture)),
        _ => (Client.Value.Type(name), text => Enum.Parse(Client.Value.Type(name), text)),
    };

    private static object Create(string type, Type argument, params object?[] values)
        => Client.Value.Type(type).MakeGenericType(argument).GetConstructors().Single().Invoke(values);

    /// <summary>The record that arrived, written as the server writes it, enums by number.</summary>
    private static string Json(object record)
        => System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(record, record.GetType(), Options))!.ToJsonString();

    private static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web);
}
