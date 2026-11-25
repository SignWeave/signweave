using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #240: what <see cref="HttpClient"/> does with a header a generated method sets on a request,
/// over a real socket to Kestrel. The test server of the other tests hands the headers over as
/// objects, so it cannot show what the wire carries.
/// </summary>
public sealed class HeaderOnTheWireTests
{
    /// <summary>
    /// Sets the header as a generated method does, sends the request and says what arrived:
    /// <c>not set</c> when <c>TryAddWithoutValidation</c> refuses the header, <c>throws</c> when
    /// the request cannot be sent, else the value the server read.
    /// </summary>
    private static async Task<string> SendAsync(string method, string name, string value, Action<HttpClient>? configure = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.Run(context => context.Response.WriteAsync(context.Request.Headers.TryGetValue(name, out var values) ? string.Join("|", values.ToArray()) : "absent"));
        await app.StartAsync();

        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        configure?.Invoke(http);
        using var request = new HttpRequestMessage(new HttpMethod(method), "/");
        if (method == "POST")
            request.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
        if (!request.Headers.TryAddWithoutValidation(name, value))
            return "not set";
        try
        {
            using var response = await http.SendAsync(request);
            return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (HttpRequestException)
        {
            return "throws";
        }
    }

    [Theory]
    // A content header is no header of a request: TryAddWithoutValidation refuses it, with and without a body.
    [InlineData("Content-Type")]
    [InlineData("Content-Length")]
    [InlineData("Content-Encoding")]
    [InlineData("Content-Language")]
    [InlineData("Content-Location")]
    [InlineData("Content-MD5")]
    [InlineData("Content-Range")]
    [InlineData("Content-Disposition")]
    [InlineData("Allow")]
    [InlineData("Expires")]
    [InlineData("Last-Modified")]
    public async Task A_Content_Header_Is_Not_Set_On_A_Request(string name)
    {
        Assert.Equal("not set", await SendAsync("GET", name, "x1"));
        Assert.Equal("not set", await SendAsync("POST", name, "x1"));
    }

    [Theory]
    // What a browser does not let a page set, HttpClient sends: the host among them.
    [InlineData("Host")]
    [InlineData("Cookie")]
    [InlineData("Origin")]
    [InlineData("Referer")]
    [InlineData("Connection")]
    [InlineData("Date")]
    [InlineData("Proxy-Authorization")]
    [InlineData("Sec-Fetch-Site")]
    [InlineData("If-Match")]
    public async Task Any_Other_Header_Arrives_As_It_Was_Set(string name)
    {
        Assert.Equal("x1", await SendAsync("GET", name, "x1"));
        Assert.Equal("x1", await SendAsync("POST", name, "x1"));
    }

    [Fact]
    public async Task Transfer_Encoding_Is_The_Clients_Own_And_A_Text_Beyond_Ascii_Is_Not_Sent()
    {
        // The framing of the request is HttpClient's: a value of the caller's is refused by the server.
        Assert.Equal("400", await SendAsync("GET", "Transfer-Encoding", "x1"));
        Assert.Equal("throws", await SendAsync("GET", "X-Text", "grün"));
    }

    [Fact]
    public async Task A_Collection_Of_Entity_Tags_Is_One_Line()
        => Assert.Equal("\"a\", W/\"b,c\"", await SendAsync("GET", "If-None-Match", "\"a\", W/\"b,c\""));

    [Fact]
    public async Task A_Header_Of_The_Request_Wins_Over_A_Default_Header_Of_The_Client()
        => Assert.Equal("param", await SendAsync("GET", "X-Tenant", "param", http => http.DefaultRequestHeaders.Add("X-Tenant", "default")));
}
