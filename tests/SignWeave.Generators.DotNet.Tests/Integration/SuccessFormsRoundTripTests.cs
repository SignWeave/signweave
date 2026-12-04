using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #269, ADR 0038 (addendum): a method whose success side has several forms returns a result,
/// called against a hosted backend (<see cref="InlineBackends.SuccessForms"/>). Forms a client
/// tells apart are members of the case, forms it cannot a <c>JsonElement</c>.
/// </summary>
public sealed class SuccessFormsRoundTripTests
{
    private static readonly Lazy<InlineDotNetClient> Client = new(() => InlineDotNetClient.Generate(InlineBackends.SuccessForms));

    [Fact]
    public async Task Forms_A_Client_Tells_Apart_Arrive_In_The_Member_Of_Their_Form()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        Assert.DoesNotContain(client.Diagnostics, d => d.Code == "SW2004" && d.Subject == "Stock.Get");
        Assert.Contains("global::System.Threading.Tasks.Task<StockGetResult> GetAsync(int id, ", client.RestClients, StringComparison.Ordinal);
        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Shelf? Shelf = null, global::Backend.Client.Contracts.Crate? Crate = null) : StockGetResult(200);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("GET /api/stock/1 → Ok { Shelf = Shelf { Label = top }, Crate =  }", await client.CallAsync(backend, "StockClient", "GetAsync", 1));
        Assert.Equal("GET /api/stock/2 → Ok { Shelf = , Crate = Crate { Count = 3 } }", await client.CallAsync(backend, "StockClient", "GetAsync", 2));
    }

    [Fact]
    public async Task Forms_A_Client_Cannot_Tell_Apart_Arrive_As_Json()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        Assert.Contains(client.Diagnostics, d => d.Code == "SW2004" && d.Subject == "Stock.Vague");
        Assert.Contains("public sealed record Ok(global::System.Text.Json.JsonElement Value) : StockVagueResult(200);", client.RestClients, StringComparison.Ordinal);
        // One arm: what EnsureSuccess() returns is the JsonElement itself.
        var (_, result) = await client.ResultAsync(backend, "StockClient", "VagueAsync", 2);
        Assert.Equal("""{"hint":"h"}""", ((System.Text.Json.JsonElement)result!).GetRawText());
    }

    [Fact]
    public async Task Two_Success_Statuses_Are_Two_Cases()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        Assert.Equal("POST /api/stock/1 → Ok { Value = Shelf { Label = top } }", await client.CallAsync(backend, "StockClient", "StoreAsync", 1));
        Assert.Equal("POST /api/stock/2 → Created { Value = Crate { Count = 3 } }", await client.CallAsync(backend, "StockClient", "StoreAsync", 2));
    }

    [Fact]
    public async Task Forms_That_May_Be_Null_Leave_Every_Member_Null_For_Null()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        Assert.Contains("public sealed record Ok(global::Backend.Client.Contracts.Shelf? Shelf = null, global::Backend.Client.Contracts.Crate? Crate = null) : StockMaybeResult(200);", client.RestClients, StringComparison.Ordinal);
        Assert.Equal("GET /api/stock/maybe/1 → Ok { Shelf = Shelf { Label = top }, Crate =  }", await client.CallAsync(backend, "StockClient", "MaybeAsync", 1));
        Assert.Equal("GET /api/stock/maybe/2 → Ok { Shelf = , Crate = Crate { Count = 3 } }", await client.CallAsync(backend, "StockClient", "MaybeAsync", 2));
        Assert.Equal("GET /api/stock/maybe/3 → Ok { Shelf = , Crate =  }", await client.CallAsync(backend, "StockClient", "MaybeAsync", 3));
    }

    [Fact]
    public async Task One_Success_Form_Is_Still_The_Body_Itself()
    {
        var client = Client.Value;
        await using var backend = await InlineBackend.HostAsync(InlineBackends.SuccessForms);

        Assert.Equal("Shelf", client.Success("StockOneResult"));
        Assert.Equal("GET /api/stock/one → Shelf { Label = one }", await client.CallAsync(backend, "StockClient", "OneAsync"));
    }

    [Fact]
    public void A_File_Next_To_A_Json_Body_Is_Still_The_File_Itself()
    {
        // As before #269: the file form is the form of its arm, read as a file.
        Assert.Equal("FileResponse", Client.Value.Success("StockDownloadResult"));
        Assert.Contains("new StockDownloadResult.Ok(await FileResponse.ReadAsync(response).ConfigureAwait(false))", Client.Value.RestClients, StringComparison.Ordinal);
        Assert.DoesNotContain("record Ok(Shelf", Client.Value.Result("StockDownloadResult"), StringComparison.Ordinal);
    }
}
