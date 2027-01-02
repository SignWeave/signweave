using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

public sealed class HubExtractorTests
{
    [Fact]
    public void Extracts_Strongly_Typed_Hub_With_Server_And_Receiver_Methods()
    {
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient
            {
                Task OrderStatusChanged(string orderId, string newStatus);
                Task DriverPing(string orderId, double lat, double lng);
            }
            public sealed class OrderHub : Hub<IClient>
            {
                public Task SubscribeToOrder(string orderId) => Task.CompletedTask;
                public Task UnsubscribeFromOrder(string orderId) => Task.CompletedTask;
            }
            """);

        Assert.Equal("Order", contract.Name);
        Assert.Equal(2, contract.ServerMethods.Count);
        Assert.Equal(2, contract.ReceiverMethods.Count);
        Assert.NotNull(contract.ReceiverInterface);

        // Server methods — alphabetical. (A CancellationToken on a non-streaming method is an
        // invalid, diagnostic-raising pattern, covered below; streaming methods are covered by
        // StreamingHubMethodTests.)
        Assert.Equal("SubscribeToOrder", contract.ServerMethods[0].Name);
        Assert.Single(contract.ServerMethods[0].Parameters);
        Assert.Equal("UnsubscribeFromOrder", contract.ServerMethods[1].Name);
        Assert.Single(contract.ServerMethods[1].Parameters);

        // Receiver methods (ReturnType always null for receiver-side).
        Assert.All(contract.ReceiverMethods, m => Assert.Null(m.ReturnType));
        Assert.Equal("DriverPing", contract.ReceiverMethods[0].Name);
        Assert.Equal(3, contract.ReceiverMethods[0].Parameters.Count);
        Assert.Equal("OrderStatusChanged", contract.ReceiverMethods[1].Name);
    }

    [Fact]
    public void Strips_Hub_Suffix_From_Name()
    {
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task X(); }
            public sealed class ChatHub : Hub<IClient>
            {
                public Task Send() => Task.CompletedTask;
            }
            """);

        Assert.Equal("Chat", contract.Name);
    }

    [Fact]
    public void Excludes_Methods_Inherited_From_Hub_Base_Class()
    {
        // The hub itself only declares Send(); OnConnectedAsync/Dispose etc. on Hub<T> must be skipped.
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Notify(string m); }
            public sealed class ChatHub : Hub<IClient>
            {
                public Task Send(string m) => Task.CompletedTask;
            }
            """);

        var only = Assert.Single(contract.ServerMethods);
        Assert.Equal("Send", only.Name);
    }

    [Fact]
    public void Hub_Without_Receiver_Interface_Has_Empty_ReceiverMethods()
    {
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public sealed class BareHub : Hub
            {
                public Task DoIt() => Task.CompletedTask;
            }
            """);

        Assert.Null(contract.ReceiverInterface);
        Assert.Empty(contract.ReceiverMethods);
        Assert.Single(contract.ServerMethods);
    }

    [Fact]
    public void Server_Method_Returning_Task_Of_T_Carries_TypeRef_For_T()
    {
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Tick(); }
            public sealed class TickHub : Hub<IClient>
            {
                public Task<int> CurrentCount() => Task.FromResult(0);
                public Task FireAndForget() => Task.CompletedTask;
            }
            """);

        var current = contract.ServerMethods.First(m => m.Name == "CurrentCount");
        Assert.NotNull(current.ReturnType);
        Assert.IsType<PrimitiveRef>(current.ReturnType);
        Assert.Equal(PrimitiveKind.Int32, ((PrimitiveRef)current.ReturnType).Kind);

        var fireAndForget = contract.ServerMethods.First(m => m.Name == "FireAndForget");
        Assert.Null(fireAndForget.ReturnType);
    }

    /// <summary>Code without nullable annotations says nothing about null and returns it like any other, as for a REST body (#246, #474).</summary>
    [Theory]
    [InlineData("disable", "Listed: True, Maybe: True, Number: False, Ref: True, Text: True")]
    [InlineData("enable", "Listed: False, Maybe: True, Number: False, Ref: False, Text: False")]
    public void A_Result_May_Be_Null_Where_Its_Type_Does_Not_Exclude_It(string annotations, string expected)
    {
        var contract = ExtractFirst($$"""
            #nullable {{annotations}}
            using System.Collections.Generic;
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Tick(); }
            public sealed record Note(string Text);
            public sealed class DeskHub : Hub<IClient>
            {
                public Task<Note> Ref() => Task.FromResult(new Note(""));
                public string Text() => "";
                public Task<int> Number() => Task.FromResult(0);
                public Task<int?> Maybe() => Task.FromResult<int?>(0);
                public Task<List<Note>> Listed() => Task.FromResult(new List<Note>());
            }
            """);

        Assert.Equal(expected, string.Join(", ", contract.ServerMethods.Select(m => $"{m.Name}: {m.IsReturnNullable}")));
    }

    // Hub lifecycle override filtering

    [Fact]
    public void HubExtractor_ExcludesLifecycleOverrides()
    {
        // Overrides of OnConnectedAsync / OnDisconnectedAsync must be stripped;
        // DoWork() is the only real server method. OnDisconnectedAsync(Exception?)
        // must NOT drag System.Exception into the type registry.
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using System;
            using System.Threading.Tasks;
            namespace Test;
            public sealed class WorkHub : Hub
            {
                public override Task OnConnectedAsync() => base.OnConnectedAsync();
                public override Task OnDisconnectedAsync(Exception? exception) => base.OnDisconnectedAsync(exception);
                public Task DoWork() => Task.CompletedTask;
            }
            """);
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Compilation errors:\n" + string.Join("\n", errors.Select(d => d.ToString())));

        var registry = new TypeRegistry();
        var discovery = Discovery.Run(compilation);
        var hub = Assert.Single(discovery.Hubs);
        var contract = HubExtractor.Extract(hub, registry, new FilterContext("typescript", null))!;

        // Exactly one server method — the real one.
        var only = Assert.Single(contract.ServerMethods);
        Assert.Equal("DoWork", only.Name);

        // Lifecycle overrides must be absent.
        Assert.DoesNotContain(contract.ServerMethods, m => m.Name is "OnConnectedAsync" or "OnDisconnectedAsync");

    }

    // A non-override OnConnectedAsync IS kept (proves the IsOverride gate)

    [Fact]
    public void NonOverride_OnConnectedAsync_IsKeptInServerMethods()
    {
        // A method named OnConnectedAsync that is NOT marked override must NOT be filtered,
        // even though Hub has a virtual OnConnectedAsync lifecycle method.
        // This proves the chain-walk (IsOverride && IsHubLifecycleOverride) gate.
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public sealed class BroadcastHub : Hub
            {
                // Hides Hub.OnConnectedAsync but is NOT an override.
                public new Task OnConnectedAsync() => Task.CompletedTask;
                public Task Broadcast(string message) => Task.CompletedTask;
            }
            """);

        // OnConnectedAsync (non-override) must appear alongside Broadcast.
        Assert.Equal(2, contract.ServerMethods.Count);
        Assert.Contains(contract.ServerMethods, m => m.Name == "OnConnectedAsync");
        Assert.Contains(contract.ServerMethods, m => m.Name == "Broadcast");
    }

    // A Hub<T> subclass (a common pattern, e.g. Hub<IChatClient>) has its OnConnectedAsync override filtered

    [Fact]
    public void HubOfT_Override_OnConnectedAsync_IsFiltered()
    {
        // OnConnectedAsync is declared on the non-generic Hub, so an override on a Hub<IReceiver>
        // subclass chains to "...SignalR.Hub" and is filtered via that arm. This characterizes the
        // common subclass pattern (e.g. ChatHub : Hub<IChatClient>); it does NOT exercise the
        // defensive "Hub<T>" arm (no virtual lifecycle method is declared on Hub<T> itself).
        var compilation = CompilationFixture.Build("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IReceiver { Task Notify(string m); }
            public sealed class WorkHub : Hub<IReceiver>
            {
                public override Task OnConnectedAsync() => base.OnConnectedAsync();
                public Task DoWork() => Task.CompletedTask;
            }
            """);
        var errors = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(errors.Count == 0,
            "Compilation errors:\n" + string.Join("\n", errors.Select(d => d.ToString())));

        var registry = new TypeRegistry();
        var discovery = Discovery.Run(compilation);
        var hub = Assert.Single(discovery.Hubs);
        var contract = HubExtractor.Extract(hub, registry, new FilterContext("typescript", null))!;

        // Exactly one server method — the lifecycle override must be absent.
        var only = Assert.Single(contract.ServerMethods);
        Assert.Equal("DoWork", only.Name);
        Assert.DoesNotContain(contract.ServerMethods, m => m.Name == "OnConnectedAsync");
    }

    // Method-level filter attributes — per-hub-method scoping.
    // A [ClientExclude] on a single hub server METHOD must omit only that method for the
    // targeted target, while the sibling method AND the hub stay included; a different
    // target keeps the excluded method.

    [Fact]
    public void Method_Level_ClientExclude_On_Hub_Method_Omits_Only_That_Method_For_Targeted_Target()
    {
        const string source = """
            using SignWeave;
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient { Task Notify(string m); }
            public sealed class ChatHub : Hub<IClient>
            {
                public Task Send(string m) => Task.CompletedTask;

                [ClientExclude(Targets = new[] { "vue" })]
                public Task AdminBroadcast(string m) => Task.CompletedTask;
            }
            """;

        // Target "vue": AdminBroadcast excluded; Send + the hub remain.
        var vue = ExtractForTarget(source, "vue");
        Assert.NotNull(vue);
        var only = Assert.Single(vue!.ServerMethods);
        Assert.Equal("Send", only.Name);
        Assert.DoesNotContain(vue.ServerMethods, m => m.Name == "AdminBroadcast");

        // A different target ("dotnet"): AdminBroadcast is kept.
        var dotnet = ExtractForTarget(source, "dotnet");
        Assert.NotNull(dotnet);
        Assert.Equal(2, dotnet!.ServerMethods.Count);
        Assert.Contains(dotnet.ServerMethods, m => m.Name == "AdminBroadcast");
        Assert.Contains(dotnet.ServerMethods, m => m.Name == "Send");
    }

    // #22 — CancellationToken on a NON-streaming hub method is an invalid, uncallable method:
    // SignalR only injects a CancellationToken for STREAMING hub methods; for request/response
    // methods it counts the parameter as a client wire argument, so the generated client (which
    // omits it) under-sends and the method cannot be invoked. Surface a build-time diagnostic.

    [Fact]
    public void NonStreaming_Hub_Method_With_CancellationToken_Emits_Diagnostic()
    {
        var result = Extract("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading;
            using System.Threading.Tasks;
            namespace Test;
            public sealed class ChatHub : Hub
            {
                public Task<int> GetCount(string room, CancellationToken ct) => Task.FromResult(0);
            }
            """);

        var warning = Assert.Single(result.Warnings, w => w.Contains("GetCount", StringComparison.Ordinal));
        var diagnostic = Assert.Single(result.Diagnostics, d => d.Code == "SW3001");
        Assert.Equal("ChatHub.GetCount", diagnostic.Subject);
        Assert.Contains("CancellationToken", warning, StringComparison.Ordinal);
        Assert.Contains("ConnectionAborted", warning, StringComparison.Ordinal);

        // The parameter is still stripped from the IR (it can never cross the wire) — the
        // diagnostic is what makes the otherwise-silent breakage visible.
        var hub = Assert.Single(result.Model.Hubs);
        var method = Assert.Single(hub.ServerMethods, m => m.Name == "GetCount");
        Assert.Single(method.Parameters);
    }

    [Fact]
    public void Extracts_Obsolete_On_Server_And_Receiver_Methods()
    {
        var contract = ExtractFirst("""
            using Microsoft.AspNetCore.SignalR;
            using System.Threading.Tasks;
            namespace Test;
            public interface IClient
            {
                [System.Obsolete("Use ItemChangedV2 instead.")]
                Task ItemChanged(string id);
                Task ItemChangedV2(string id);
            }
            public sealed class ChatHub : Hub<IClient>
            {
                [System.Obsolete("Use SendV2 instead.", true)]
                public Task Send(string message) => Task.CompletedTask;
                public Task SendV2(string message) => Task.CompletedTask;
            }
            """);

        var send = Assert.Single(contract.ServerMethods, m => m.Name == "Send");
        Assert.Equal("Use SendV2 instead.", send.Obsolete!.Message);
        Assert.True(send.Obsolete.IsError);
        Assert.Null(Assert.Single(contract.ServerMethods, m => m.Name == "SendV2").Obsolete);

        var receiver = Assert.Single(contract.ReceiverMethods, m => m.Name == "ItemChanged");
        Assert.Equal("Use ItemChangedV2 instead.", receiver.Obsolete!.Message);
        Assert.False(receiver.Obsolete.IsError);
        Assert.Null(Assert.Single(contract.ReceiverMethods, m => m.Name == "ItemChangedV2").Obsolete);
    }

    // ── helpers ──

    private static ExtractionResult Extract(string source)
    {
        var compilation = CompilationFixture.Build(source);
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    private static HubContract? ExtractForTarget(string source, string target)
    {
        var compilation = CompilationFixture.Build(source);
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var discovery = Discovery.Run(compilation);
        var hub = Assert.Single(discovery.Hubs);
        return HubExtractor.Extract(hub, new TypeRegistry(), new FilterContext(target, null));
    }

    private static HubContract ExtractFirst(string source)
    {
        var compilation = CompilationFixture.Build(source);
        var diagnostics = compilation.GetDiagnostics()
            .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
            .ToList();
        Assert.True(diagnostics.Count == 0,
            "Compilation errors:\n" + string.Join("\n", diagnostics.Select(d => d.ToString())));

        var discovery = Discovery.Run(compilation);
        var hub = Assert.Single(discovery.Hubs);

        return HubExtractor.Extract(hub, new TypeRegistry(), new FilterContext("typescript", null))!;
    }
}
