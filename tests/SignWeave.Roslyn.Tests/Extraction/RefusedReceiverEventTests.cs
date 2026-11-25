using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #258: an event of a receiver interface that is generic, or has a parameter passed by reference,
/// is left out of the client with <c>SW3004</c>, as such a hub method is (#253).
/// <c>RefusedReceiverEventPremiseTests</c> asks a hosted hub: SignalR sends a generic event with
/// whatever type it is called with, and its typed client throws at the first use of <c>Clients</c>
/// for an interface with a parameter passed by reference.
/// </summary>
public sealed class RefusedReceiverEventTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;

        namespace Test;

        """;

    [Theory]
    [InlineData("Task Notify<T>(T value);", "OddHub.Notify", "is generic")]
    [InlineData("Task TryGet(out int n);", "OddHub.TryGet", "the out parameter 'n'")]
    [InlineData("Task Bump(ref int n);", "OddHub.Bump", "the ref parameter 'n'")]
    [InlineData("Task Read(in int n);", "OddHub.Read", "the in parameter 'n'")]
    [InlineData("[HubMethodName(\"peek\")] Task Look(ref readonly int n);", "OddHub.peek", "the ref readonly parameter 'n'")]
    public void An_Event_No_Client_Can_Subscribe_To_Is_Left_Out_With_SW3004(string evt, string subject, string why)
    {
        var result = Extract($$"""
            public interface IOddEvents
            {
                Task Plain(string text);
                {{evt}}
            }
            public class OddHub : Hub<IOddEvents>
            {
                public Task Ping() => Task.CompletedTask;
            }
            """);

        Assert.Equal(["Plain"], Assert.Single(result.Model.Hubs).ReceiverMethods.Select(m => m.Name));
        var warning = Assert.Single(result.Diagnostics, d => d.Code == "SW3004");
        Assert.Equal(subject, warning.Subject);
        Assert.Contains(why, warning.Message, StringComparison.Ordinal);
        Assert.Contains("The event is not in the client", warning.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_Event_Of_A_Base_Interface_And_Of_A_HubReceiver_Interface_Is_Left_Out_As_Well()
    {
        var result = Extract("""
            public interface ICommonEvents { Task Notify<T>(T value); }
            public interface IOddEvents : ICommonEvents { Task Plain(string text); }
            public class OddHub : Hub<IOddEvents> { public Task Ping() => Task.CompletedTask; }

            public interface ILegacyEvents { Task Bump(ref int n); Task Plain(string text); }
            [SignWeave.HubReceiver(typeof(ILegacyEvents))]
            public class LegacyHub : Hub { public Task Ping() => Task.CompletedTask; }
            """);

        Assert.All(result.Model.Hubs, hub => Assert.Equal(["Plain"], hub.ReceiverMethods.Select(m => m.Name)));
        Assert.Equal(["LegacyHub.Bump", "OddHub.Notify"], result.Diagnostics.Where(d => d.Code == "SW3004").Select(d => d.Subject).Order(StringComparer.Ordinal));
        Assert.Contains("(through IOddEvents)", result.Diagnostics.Single(d => d.Subject == "OddHub.Notify").Message, StringComparison.Ordinal);
    }

    private static ExtractionResult Extract(string source)
    {
        var compilation = CompilationFixture.Build(Usings + source);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, "Compilation errors:\n" + string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            IrVersion = "0.1.0",
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }
}
