using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #354: the members of a backend without nullable annotations, against the hosted
/// <see cref="UnannotatedBackend"/>. The server writes null for a reference nobody set, or leaves
/// its key out, and accepts a null for it, except with <c>[Required]</c>.
/// </summary>
public sealed class UnannotatedMemberRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(UnannotatedBackend.Source));

    private static readonly Lazy<InlineHubClient> HubClient = new(() => InlineHubClient.Generate(UnannotatedBackend.Source));

    private static string Contracts => Client.Value.Files.Single(f => f.RelativePath == "Contracts.cs").Contents.Replace("\r\n", "\n", StringComparison.Ordinal);

    [Fact]
    public async Task Premise_The_Server_Writes_And_Reads_A_Null_Except_With_Required()
    {
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source);

        // LeftOut has no key at all.
        Assert.Equal("""200 {"id":1,"plain":null,"next":null,"tags":null,"seeded":"seed","title":"t"}""", await backend.SendAsync("GET", "/memos/1"));
        Assert.Equal(
            """200 {"id":2,"plain":null,"next":null,"tags":null,"seeded":null,"title":"t"}""",
            await backend.SendAsync("POST", "/memos", """{"id":2,"plain":null,"leftOut":null,"next":null,"tags":null,"seeded":null}"""));
        Assert.Equal("400", await backend.SendAsync("POST", "/memos", """{"title":null}"""));
    }

    [Fact]
    public void A_Reference_Without_Annotations_Is_Nullable_In_The_Record()
    {
        var memo = Record("Memo");

        Assert.Contains(" string? Plain,", memo, StringComparison.Ordinal);
        Assert.Contains(" string? LeftOut,", memo, StringComparison.Ordinal);
        Assert.Contains(" Memo? Next,", memo, StringComparison.Ordinal);
        Assert.Contains("List<string>? Tags,", memo, StringComparison.Ordinal);
        Assert.Contains(" string? Seeded", memo, StringComparison.Ordinal);
        Assert.Contains(" string Title", memo, StringComparison.Ordinal);
        Assert.Contains("(int Id,", memo, StringComparison.Ordinal);

        var filter = Record("MemoFilter");
        Assert.Contains("(string? Text,", filter, StringComparison.Ordinal);
        Assert.Contains(" string Scope", filter, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Null_And_A_Missing_Key_Arrive_As_Null()
    {
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source);

        dynamic memo = (await Client.Value.ValueAsync(backend, "MemosClient", "GetAsync", 1))!;

        Assert.Null((object?)memo.Plain);
        Assert.Null((object?)memo.LeftOut);
        Assert.Null((object?)memo.Next);
        Assert.Null((object?)memo.Tags);
        Assert.Equal("seed", (string)memo.Seeded);
    }

    [Fact]
    public async Task What_The_Server_Answered_Can_Be_Sent_Back()
    {
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source);
        var memo = (await Client.Value.ValueAsync(backend, "MemosClient", "GetAsync", 1))!;

        Assert.Equal(memo, await Client.Value.ValueAsync(backend, "MemosClient", "EchoAsync", memo));
    }

    [Fact]
    public async Task A_Null_In_A_Query_Object_Is_Left_Out()
    {
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source);
        var constructor = Client.Value.Type("MemoFilter").GetConstructors().Single(c => c.GetParameters().Length == 3);

        object Filter(string? text, string[]? tags) => constructor.Invoke([.. constructor.GetParameters().Select(p => p.Name switch
        {
            "Text" => (object?)text,
            "Tags" => tags,
            _ => "all",
        })]);

        Assert.Equal(("GET /memos/search?Scope=all", "none|none|all"), await Client.Value.ResultAsync(backend, "MemosClient", "SearchAsync", Filter(null, null)));
        Assert.Equal(("GET /memos/search?Text=a&Tags=x&Scope=all", "a|x|all"), await Client.Value.ResultAsync(backend, "MemosClient", "SearchAsync", Filter("a", ["x"])));
    }

    [Fact(Timeout = 60_000)]
    public async Task A_Null_Argument_Of_An_Event_Arrives_As_Null()
    {
        Assert.Contains("string? ", HubClient.Value.HubClients, StringComparison.Ordinal);
        await using var backend = await InlineBackend.HostAsync(UnannotatedBackend.Source, listen: true);
        await using var facade = HubClient.Value.Connect(backend);
        var hub = InlineHubClient.Hub(facade, "Memo");
        var arrived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Subscribe(hub, arrived);

        var answer = await hub.RaiseAsync(3, CancellationToken.None);

        Assert.Null((object?)answer.Plain);
        Assert.Equal("null,null", await arrived.Task);
    }

    private static void Subscribe(dynamic hub, TaskCompletionSource<string> arrived)
    {
        var method = ((object)hub).GetType().GetMethod("OnChanged", [.. ((object)hub).GetType().GetMethods().First(m => m.Name == "OnChanged").GetParameters().Select(p => p.ParameterType)])!;
        var handler = method.GetParameters()[0].ParameterType;
        var arguments = handler.GetGenericArguments();
        var record = typeof(UnannotatedMemberRoundTripTests).GetMethod(nameof(Handler), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .MakeGenericMethod(arguments[0], arguments[1]);
        method.Invoke((object)hub, [record.Invoke(null, [arrived, handler])]);
    }

    private static Delegate Handler<T1, T2>(TaskCompletionSource<string> arrived, Type handler)
        => handler == typeof(Action<T1, T2>)
            ? new Action<T1, T2>((a, b) => arrived.TrySetResult($"{a?.ToString() ?? "null"},{b?.ToString() ?? "null"}"))
            : new Func<T1, T2, Task>((a, b) =>
            {
                arrived.TrySetResult($"{a?.ToString() ?? "null"},{b?.ToString() ?? "null"}");
                return Task.CompletedTask;
            });

    private static string Record(string name)
    {
        var start = Contracts.IndexOf($"public sealed record {name}(", StringComparison.Ordinal);
        Assert.True(start >= 0, Contracts);
        return Contracts[start..Contracts.IndexOf(");\n", start, StringComparison.Ordinal)];
    }
}
