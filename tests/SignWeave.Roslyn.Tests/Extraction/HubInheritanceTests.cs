using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #69: the hub methods a client can invoke are those SignalR finds, of the hub and of its base
/// classes; the events are the methods of the receiver interface and of the interfaces it
/// extends. What SignalR does is pinned by <c>HubInheritanceRoundTripTests</c> in the .NET
/// generator's tests.
/// </summary>
public sealed class HubInheritanceTests
{
    private const string Usings = """
        using System;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.SignalR;
        using SignWeave;
        namespace Test;

        """;

    [Fact]
    public void A_Hub_Has_The_Public_Instance_Methods_Of_Its_Base_Classes_Once()
    {
        var result = Extract("""
            public record Item(int Id);
            public interface ICommon { Task Notice(string text); }
            public interface IEvents : ICommon { Task Tick(int n); }

            public abstract class RootHub<T> : Hub<T> where T : class
            {
                public Task<Item> Root(int id) => Task.FromResult(new Item(id));
            }

            public abstract class BaseHub<T> : RootHub<T> where T : class, ICommon
            {
                public Task Join(string group) => Task.CompletedTask;
                public virtual Task<string> Greet() => Task.FromResult("");
                public abstract Task<string> Shape();
                [ClientRename("Renamed")] public Task Inherited() => Task.CompletedTask;
                [ClientExclude] public Task Skipped() => Task.CompletedTask;
                public static Task Static() => Task.CompletedTask;
                protected Task Protected() => Task.CompletedTask;
                internal Task Internal() => Task.CompletedTask;
                public override string ToString() => "";
                public override bool Equals(object? other) => false;
                public override int GetHashCode() => 0;
                public override Task OnConnectedAsync() => Task.CompletedTask;
                protected override void Dispose(bool disposing) { }
            }

            public sealed class DerivedHub : BaseHub<IEvents>
            {
                public Task<int> Ping() => Task.FromResult(1);
                public override Task<string> Greet() => Task.FromResult("");
                public override Task<string> Shape() => Task.FromResult("");
                public override Task OnDisconnectedAsync(Exception? exception) => Task.CompletedTask;
            }
            """);

        var hub = Assert.Single(result.Model.Hubs);
        Assert.Equal(["Greet", "Join", "Ping", "Renamed", "Root", "Shape"], hub.ServerMethods.Select(m => m.Name));
        Assert.Equal(["Notice", "Tick"], hub.ReceiverMethods.Select(m => m.Name));
        // The type of an inherited method's signature is generated.
        Assert.Contains(result.Model.Types, t => t.Name == "Item");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008");
    }

    [Fact]
    public void A_Warning_About_An_Inherited_Method_Names_The_Hub_It_Is_Generated_For()
    {
        var result = Extract("""
            public interface INone { }

            [HubReceiver(typeof(INone))]
            public abstract class BaseHub : Hub
            {
                public Task Wait(System.Threading.CancellationToken token) => Task.CompletedTask;
                public System.Collections.Generic.IAsyncEnumerable<int> Count() => throw null!;
                public Task Upload(System.Collections.Generic.IAsyncEnumerable<int> items) => Task.CompletedTask;
            }

            public sealed class FirstHub : BaseHub { }
            public sealed class SecondHub : BaseHub { }
            """);

        Assert.Equal(
            [
                "SW3001 FirstHub.Wait", "SW3001 SecondHub.Wait", "SW3002 FirstHub.Count", "SW3002 SecondHub.Count",
                "SW3003 FirstHub.Upload", "SW3003 SecondHub.Upload",
            ],
            result.Diagnostics.Where(d => d.Code.StartsWith("SW3", StringComparison.Ordinal) && d.Code != "SW3008").Select(d => $"{d.Code} {d.Subject}").Order(StringComparer.Ordinal));
        Assert.All(result.Diagnostics.Where(d => d.Code.StartsWith("SW300", StringComparison.Ordinal) && d.Code != "SW3008"),
            d => Assert.Contains("declared in BaseHub", d.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void A_Method_Hidden_With_New_Is_A_Second_Method_Of_Its_Name()
    {
        var result = Extract("""
            public abstract class PlainBase : Hub
            {
                public Task<string> Hidden() => Task.FromResult("base");
            }

            public sealed class HidingHub : PlainBase
            {
                public new Task<string> Hidden() => Task.FromResult("derived");
                public Task Ping() => Task.CompletedTask;
            }
            """);

        Assert.Equal(["Ping"], Assert.Single(result.Model.Hubs).ServerMethods.Select(m => m.Name));
        Assert.Equal("HidingHub.Hidden", Assert.Single(result.Diagnostics, d => d.Code == "SW3004").Subject);
    }

    [Fact]
    public void An_Event_Of_A_Base_Interface_Is_Named_By_Its_HubMethodName()
    {
        var result = Extract("""
            public interface ICommon { [HubMethodName("note")] Task Notice(string text); }
            public interface IEvents : ICommon { }

            public sealed class FeedHub : Hub<IEvents>
            {
                public Task Ping() => Task.CompletedTask;
            }
            """);

        var notice = Assert.Single(Assert.Single(result.Model.Hubs).ReceiverMethods);
        Assert.Equal(("Notice", "note"), (notice.Name, notice.InvocationName));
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
