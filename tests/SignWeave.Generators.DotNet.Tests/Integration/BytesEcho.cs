using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace BytesEcho;

// A real controller for the tests of #171: bytes in every position a client writes or reads
// them. The tests host it and call it with what a client sends for a body, a path value, a query
// value, a query member and a form field. An action that reads from the URL or a form answers the
// bytes it was given as hex. The file is embedded as a resource as well, so a client can be
// generated from this very source.

/// <summary>Every kind of byte collection the serializer knows.</summary>
public sealed class Packet
{
    public byte[] Data { get; set; } = [];

    public byte[]? Maybe { get; set; }

    public ReadOnlyMemory<byte> Frozen { get; set; }

    public Memory<byte> Buffer { get; set; }

    /// <summary>Chunks of a file.</summary>
    public List<byte[]> Chunks { get; set; } = [];

    public List<byte> Listed { get; set; } = [];

    public byte?[] Sparse { get; set; } = [];
}

public sealed class Search
{
    public byte[]? Hash { get; set; }

    public string? Name { get; set; }
}

public sealed class Upload
{
    public byte[]? Hash { get; set; }

    public string? Name { get; set; }
}

public static class Startup
{
    public static IMvcBuilder Configure(IServiceCollection services) => services.AddControllers();
}

[ApiController]
[Route("packets")]
public sealed class PacketsController : ControllerBase
{
    private static string Hex(byte[]? bytes) => bytes is null ? "none" : Convert.ToHexString(bytes);

    /// <summary>A packet the server writes.</summary>
    [HttpGet("sample")]
    public ActionResult<Packet> Sample() => new Packet
    {
        Data = [0xFB, 0xFF, 0xFE, 0x00],
        Maybe = null,
        Frozen = new byte[] { 1, 2, 3 },
        Buffer = new byte[] { 4, 5 },
        Chunks = [[1], [2, 3]],
        Listed = [6, 7],
        Sparse = [8, null],
    };

    /// <summary>What the server read of a packet a client sent.</summary>
    [HttpPost("describe")]
    public ActionResult<string[]> Describe(Packet packet) => new[]
    {
        Hex(packet.Data),
        Hex(packet.Maybe),
        Hex(packet.Frozen.ToArray()),
        Hex(packet.Buffer.ToArray()),
        string.Join("|", packet.Chunks.Select(Hex)),
        Hex(packet.Listed.ToArray()),
        string.Join(",", packet.Sparse.Select(b => b?.ToString() ?? "null")),
    };

    /// <summary>Bytes as the whole body, there and back.</summary>
    [HttpPost("raw")]
    public ActionResult<byte[]> Raw([FromBody] byte[] data) => data.Reverse().ToArray();

    // [FromRoute] and [FromQuery] are needed: [ApiController] takes a byte[] for a complex type
    // and would read it from the body.
    [HttpGet("path/{p}")]
    public ActionResult<string[]> ByPath([FromRoute] byte[] p) => new[] { Hex(p) };

    [HttpGet("query")]
    public ActionResult<string[]> ByQuery([FromQuery] byte[] q, [FromQuery] byte[]? n = null) => new[] { Hex(q), Hex(n) };

    /// <summary>Model binding cannot read a memory type: this action fails whatever is sent.</summary>
    [HttpGet("memory")]
    public ActionResult<string[]> ByMemory([FromQuery] ReadOnlyMemory<byte> q) => new[] { Hex(q.ToArray()) };

    [HttpGet("search")]
    public ActionResult<string[]> BySearch([FromQuery] Search search) => new[] { Hex(search.Hash), search.Name ?? "none" };

    [HttpPost("form")]
    public ActionResult<string[]> ByForm([FromForm] byte[] hash, [FromForm] string? name = null) => new[] { Hex(hash), name ?? "none" };

    [HttpPost("upload")]
    public ActionResult<string[]> ByUpload([FromForm] Upload upload) => new[] { Hex(upload.Hash), upload.Name ?? "none" };
}
