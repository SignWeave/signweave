using SignWeave.Roslyn.Extraction;
using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #259: which classes ASP.NET Core serves as controllers, pinned against a hosted backend
/// (MVC's <c>ControllerFeatureProvider</c>: a public, top-level, non-abstract, non-generic class
/// whose name ends with <c>Controller</c> or that has <c>[Controller]</c>, which
/// <c>ControllerBase</c> and <c>[ApiController]</c> bring, and no <c>[NonController]</c>, also not
/// on a base class), and the extractor held to the same rule: a class it generates and the
/// server answers 404 for is a client that cannot work.
/// </summary>
public sealed class ControllerDiscoveryTests
{
    private const string Backend = """
        using Microsoft.AspNetCore.Mvc;

        namespace Backend;

        [ApiController, Route("a")]
        public class AController : ControllerBase { [HttpGet] public int Get() => 1; }

        [NonController, ApiController, Route("b")]
        public class BController : ControllerBase { [HttpGet] public int Get() => 2; }

        [NonController]
        public abstract class HiddenBase : ControllerBase { }

        [ApiController, Route("c")]
        public class CController : HiddenBase { [HttpGet] public int Get() => 3; }

        [ApiController, Route("d")]
        internal class DController : ControllerBase { [HttpGet] public int Get() => 4; }

        public static class Outer
        {
            [ApiController, Route("e")]
            public class EController : ControllerBase { [HttpGet] public int Get() => 5; }
        }

        [ApiController, Route("f")]
        public class Fancy : ControllerBase { [HttpGet] public int Get() => 6; }

        [ApiController, Route("g")]
        public class Gadget { [HttpGet] public int Get() => 7; }

        [Route("h")]
        public class HelperController { [HttpGet] public int Get() => 8; }
        """;

    private static readonly string[] Paths = ["a", "b", "c", "d", "e", "f", "g", "h"];

    [Fact]
    public async Task The_Extractor_Generates_The_Controllers_AspNetCore_Serves()
    {
        await using var backend = await InlineBackend.HostAsync(Backend);
        var served = new List<string>();
        foreach (var path in Paths)
        {
            if ((await backend.GetAsync("/" + path)).StartsWith("200", StringComparison.Ordinal))
                served.Add(path);
        }
        Assert.Equal(["a", "f", "g", "h"], served);

        var model = SymbolExtractor.ExtractFromCompilation(InlineBackend.Compile(Backend), new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Backend",
            Target = "dotnet",
        }).Model;
        Assert.Equal(["/a", "/f", "/g", "/h"], model.Rest.SelectMany(r => r.Operations.Select(o => "/" + (r.RoutePrefix + o.Path).Trim('/'))).Order(StringComparer.Ordinal));
    }
}
