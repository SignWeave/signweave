using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #311: an enum whose member names differ only in case (<c>Mode</c>, <c>mode</c>, <c>MODE</c>),
/// asked of a hosted backend (<see cref="InlineBackends.CaseNames"/>). Model binding reads a name
/// without regard to case and takes the first member that matches, so <c>v=mode</c> binds
/// <c>Mode</c>. The number binds the right member, so the client sends the number of such an
/// enum at every place. The caller's type stays the enum.
/// </summary>
public sealed class CaseNameEnumTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.CaseNames));

    private const string Consumer = """
        using System.Collections.Generic;
        using System.Net.Http;
        using System.Threading.Tasks;
        using Backend.Client;
        using Backend.Client.Contracts;
        using Backend.Client.Rest;

        namespace Consumer;

        public static class Calls
        {
            public static async Task<string> RunAsync(HttpClient http)
            {
                var client = new CsClient(http);
                var lines = new List<string>();
                async Task Add(Task<string[]> call) => lines.Add(string.Join(",", await call));
                var holder = new Holder(Cs.mode, Cs.MODE, new Inner(Cs.mode), new List<Cs> { Cs.mode, Cs.MODE }, Fc.read | Fc.Write);
                var map = new Dictionary<Cs, Cs> { [Cs.mode] = Cs.MODE };
                await Add(client.RAsync(Cs.mode).EnsureSuccess());
                await Add(client.QAsync(Cs.mode, Cs.MODE, Fc.read).EnsureSuccess());
                await Add(client.HAsync(Cs.MODE).EnsureSuccess());
                await Add(client.OAsync(holder).EnsureSuccess());
                await Add(client.DAsync(map).EnsureSuccess());
                await Add(client.FAsync(new CsFForm(Cs.mode, Fc.read, Cs.MODE, new Inner(Cs.mode), new List<Cs> { Cs.MODE })).EnsureSuccess());
                await Add(client.FDAsync(new CsFDForm(map)).EnsureSuccess());
                // A route constraint that only a name passes: the name is all that gets through.
                lines.Add(client.AUrl(Cs.mode).PathAndQuery + " → " + string.Join(",", await client.AAsync(Cs.mode).EnsureSuccess()));
                return string.Join("\n", lines);
            }
        }
        """;

    [Fact]
    public async Task Model_Binding_Reads_A_Name_As_The_First_Member_Of_Any_Case_And_The_Number_As_The_Member()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.CaseNames);

        Assert.Equal(
            [
                """["0:Mode null 1"]""",
                """["1:mode 2:MODE 2"]""",
                """["0:Mode"]""",
            ],
            [
                await backend.Http.GetStringAsync("/api/cs/q?v=mode&f=read"),
                await backend.Http.GetStringAsync("/api/cs/q?v=1&n=2&f=2"),
                await backend.Http.GetStringAsync("/api/cs/r/MODE"),
            ]);
    }

    [Fact]
    public async Task The_Client_Sends_The_Number_At_Every_Place_And_The_Member_Arrives()
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.CaseNames);
        var calls = Client.Value.CompileWith(Consumer).GetType("Consumer.Calls")!;

        var actual = await (Task<string>)calls.GetMethod("RunAsync")!.Invoke(null, [backend.Http])!;

        Assert.Equal(
            """
            1:mode
            1:mode 2:MODE 2
            2:MODE
            1:mode 2:MODE 1:mode [1:mode,2:MODE] 6
            1:mode=2:MODE
            1:mode 2:MODE 1:mode [2:MODE] 2
            1:mode=2:MODE
            /api/cs/a/mode → 0:Mode
            """,
            actual);
        Assert.Contains("query.Add(\"v=\" + global::System.Uri.EscapeDataString(v.ToString(\"D\")));", Client.Value.RestClients, StringComparison.Ordinal);
    }
}
