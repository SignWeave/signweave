namespace SignWeave.Tests.Backends;

/// <summary>
/// #354: a backend whose code has no nullable annotations, so nothing in it says which members may
/// be null. It answers with nulls wherever nobody gave a value, as such code does, and every
/// answer repeats what arrived. <c>#nullable disable</c> stands for a project without
/// <c>&lt;Nullable&gt;enable&lt;/Nullable&gt;</c>.
/// </summary>
internal static class UnannotatedBackend
{
    public const string Source = """
        #nullable disable
        using System.Collections.Generic;
        using System.ComponentModel.DataAnnotations;
        using System.Text.Json.Serialization;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Mvc;
        using Microsoft.AspNetCore.SignalR;
        using Microsoft.Extensions.DependencyInjection;

        namespace Backend;

        public static class Startup
        {
            public static void Configure(IServiceCollection services)
            {
                services.AddControllers();
                services.AddSignalR();
            }

            public static void Map(WebApplication app) => app.MapHub<MemoHub>("/hubs/memo");
        }

        public class Memo
        {
            public int Id { get; set; }
            public string Plain { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string LeftOut { get; set; }
            public Memo Next { get; set; }
            public List<string> Tags { get; set; }
            public string Seeded { get; set; } = "seed";
            [Required] public string Title { get; set; } = "t";
        }

        public class MemoFilter
        {
            public string Text { get; set; }
            public List<string> Tags { get; set; }
            [Required] public string Scope { get; set; }
        }

        [ApiController, Route("memos")]
        public class MemosController : ControllerBase
        {
            [HttpGet("{id}")] public Memo Get(int id) => new() { Id = id };
            [HttpPost] public Memo Echo(Memo memo) => memo;
            [HttpGet("search")] public string Search([FromQuery] MemoFilter filter) => $"{filter.Text ?? "none"}|{(filter.Tags == null ? "none" : string.Join(",", filter.Tags))}|{filter.Scope}";
            [HttpPost("form")] public string Form([FromForm] MemoFilter filter) => $"{filter.Text ?? "none"}|{filter.Scope}";
        }

        public interface IMemoClient
        {
            Task Changed(string text, Memo memo);
        }

        public class MemoHub : Hub<IMemoClient>
        {
            public async Task<Memo> Raise(int id)
            {
                await Clients.Caller.Changed(null, null);
                return new Memo { Id = id };
            }
        }
        """;
}
