using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration
{
    /// <summary>
    /// #213, the premise: a controller action without a result (<c>void</c>, <c>Task</c>,
    /// <c>ValueTask</c>) is answered with 200 and an empty body, with and without
    /// <c>[ApiController]</c>. 204 is what <c>NoContent()</c> answers. No generated client is
    /// involved: the requests are written by hand, against a real MVC pipeline.
    /// </summary>
    public sealed class VoidActionStatusTests
    {
        [Theory]
        [InlineData("void-actions/api/sync")]
        [InlineData("void-actions/api/task")]
        [InlineData("void-actions/api/value-task")]
        [InlineData("void-actions/plain/sync")]
        [InlineData("void-actions/plain/task")]
        [InlineData("void-actions/plain/value-task")]
        public async Task An_Action_Without_A_Result_Is_Answered_With_200_And_No_Body(string path)
        {
            await using var app = await StartAsync();

            using var response = await app.GetTestClient().PostAsync("/" + path, content: null);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }

        [Fact]
        public async Task NoContent_Is_What_Answers_204()
        {
            await using var app = await StartAsync();

            using var response = await app.GetTestClient().PostAsync("/void-actions/api/no-content", content: null);

            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        private static async Task<WebApplication> StartAsync()
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
            {
                parts.ApplicationParts.Clear();
                parts.ApplicationParts.Add(new AssemblyPart(typeof(VoidActions.ApiVoidController).Assembly));
            });

            var app = builder.Build();
            app.MapControllers();
            await app.StartAsync();
            return app;
        }
    }
}

namespace VoidActions
{
    [ApiController]
    [Route("void-actions/api")]
    public sealed class ApiVoidController : ControllerBase
    {
        [HttpPost("sync")]
        public void Sync() { }

        [HttpPost("task")]
        public async Task Async() => await Task.Yield();

        [HttpPost("value-task")]
        public async ValueTask ValueAsync() => await Task.Yield();

        [HttpPost("no-content")]
        public IActionResult None() => NoContent();
    }

    [Route("void-actions/plain")]
    public sealed class PlainVoidController : ControllerBase
    {
        [HttpPost("sync")]
        public void Sync() { }

        [HttpPost("task")]
        public async Task Async() => await Task.Yield();

        [HttpPost("value-task")]
        public async ValueTask ValueAsync() => await Task.Yield();
    }
}
