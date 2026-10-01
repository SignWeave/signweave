using System.Net;
using Xunit;

namespace SampleBackend.Tests.Files;

/// <summary>The sample's file downloads (ADR 0026) answer with the bytes, type and name the clients read.</summary>
public sealed class FilesEndpointsTests : IClassFixture<ApiFactoryFixture>
{
    private readonly ApiFactoryFixture _factory;

    public FilesEndpointsTests(ApiFactoryFixture factory) => _factory = factory;

    [Fact]
    public async Task Report_Is_A_Named_Csv_File()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/files/report");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("report.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal("id,name\n1,Demo\n", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Image_Is_A_Named_Png_Or_A_Problem()
    {
        using var client = _factory.CreateClient();

        using var logo = await client.GetAsync("/files/images/logo");
        Assert.Equal("image/png", logo.Content.Headers.ContentType?.MediaType);
        Assert.Equal("logo.png", logo.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        Assert.Equal([0x89, (byte)'P', (byte)'N', (byte)'G'], (await logo.Content.ReadAsByteArrayAsync())[..4]);

        using var missing = await client.GetAsync("/files/images/nope");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("No such image", await missing.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Upload_Echoes_The_File_And_The_Form_Value()
    {
        using var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent
        {
            { new ByteArrayContent("hello"u8.ToArray()) { Headers = { ContentType = new("text/plain") } }, "file", "a.txt" },
            { new StringContent("Greeting"), "title" },
        };

        using var response = await client.PostAsync("/files/uploads", form);

        response.EnsureSuccessStatusCode();
        var receipt = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"fileName\":\"a.txt\"", receipt);
        Assert.Contains("\"text\":\"hello\"", receipt);
        Assert.Contains("\"title\":\"Greeting\"", receipt);
    }

    [Fact]
    public async Task A_Document_Form_Binds_Its_Members()
    {
        using var client = _factory.CreateClient();
        using var form = new MultipartFormDataContent
        {
            { new StringContent("Report"), "title" },
            { new ByteArrayContent("x"u8.ToArray()), "attachment", "r.pdf" },
            { new StringContent("a"), "tags" },
            { new StringContent("b"), "tags" },
        };

        using var response = await client.PostAsync("/files/documents", form);

        response.EnsureSuccessStatusCode();
        var receipt = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"title\":\"Report\"", receipt);
        Assert.Contains("\"tags\":[\"a\",\"b\"]", receipt);
    }
}
