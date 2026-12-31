using SignWeave.Core.IR;
using SignWeave.Generators.DotNet.Emitters;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Emitters;

public sealed class HubClientEmitterTests
{
    private static readonly GeneratorOptions DefaultOptions = new()
    {
        GeneratorVersion = "0.1.0-test",
        RootNamespace = "Test.Generated",
        EmitBanner = false,
    };

    private static Model BuildModel(params HubContract[] hubs) => new()
    {
        Header = new ModelHeader { GeneratorVersion = "0.1.0-test", SourceProjectName = "Test" },
        Types = [],
        Hubs = hubs,
        Rest = [],
        Serialization = new SerializationContext
        {
            Rest = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
            SignalR = new JsonContext { PropertyNaming = NamingConvention.CamelCase, DefaultEnumNaming = NamingConvention.CamelCase },
        },
    };

    [Fact]
    public void Emits_File_At_Hubs_Path()
    {
        var file = HubClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Equal("Hubs/HubClients.cs", file.RelativePath);
    }

    [Fact]
    public void Wraps_Output_In_Hubs_Subnamespace_With_Contracts_Using()
    {
        var file = HubClientEmitter.Emit(BuildModel(), DefaultOptions);
        Assert.Contains("namespace Test.Generated.Hubs;", file.Contents);
        Assert.Contains("using Test.Generated.Contracts;", file.Contents);
    }

    [Fact]
    public void Emits_Interface_With_Server_And_Receiver_Methods()
    {
        var hub = new HubContract
        {
            Name = "OrderTracking",
            RoutePath = "/hubs/order-tracking",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "SubscribeToOrder",
                    Parameters = [new HubParameter { Name = "orderId", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true }],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "OrderStatusChanged",
                    Parameters =
                    [
                        new HubParameter { Name = "orderId", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true },
                        new HubParameter { Name = "newStatus", Type = new NamedTypeRef { Target = new TypeId("Test.OrderStatus") }, IsRequired = true },
                        new HubParameter { Name = "at", Type = new PrimitiveRef(PrimitiveKind.DateTimeOffset), IsRequired = true },
                    ],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public interface IOrderTrackingHubClient", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task SubscribeToOrderAsync(string orderId, global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("global::System.IDisposable OnOrderStatusChanged(global::System.Action<string, OrderStatus, global::System.DateTimeOffset> handler);", file.Contents);
    }

    [Fact]
    public void Emits_Class_That_Wraps_HubConnection_And_Calls_InvokeAsync()
    {
        var hub = new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "DoPing",
                    Parameters = [],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public sealed class PingHubClient : IPingHubClient", file.Contents);
        Assert.Contains("private readonly global::Microsoft.AspNetCore.SignalR.Client.HubConnection _connection;", file.Contents);
        Assert.Contains("await _connection.InvokeAsync(\"DoPing\", ct).ConfigureAwait(false);", file.Contents);
    }

    [Fact]
    public void A_Hub_Method_Named_With_The_Async_Suffix_Has_It_Once()
    {
        // #228: the same rule as for a REST operation. The hub is still invoked under its C# name.
        var hub = new HubContract
        {
            Name = "Rooms",
            RoutePath = "/hubs/rooms",
            ServerMethods =
            [
                new HubMethod { Name = "JoinAsync", Parameters = [], ReturnType = null, Filter = FilterMetadata.Empty },
                new HubMethod { Name = "Leave", Parameters = [], ReturnType = null, Filter = FilterMetadata.Empty },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("global::System.Threading.Tasks.Task JoinAsync(global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("public async global::System.Threading.Tasks.Task JoinAsync(", file.Contents);
        Assert.Contains("public async global::System.Threading.Tasks.Task LeaveAsync(", file.Contents);
        Assert.Contains("await _connection.InvokeAsync(\"JoinAsync\", ct).ConfigureAwait(false);", file.Contents);
        Assert.DoesNotContain("AsyncAsync", file.Contents);
    }

    [Fact]
    public void Emits_Typed_InvokeAsync_When_Server_Method_Has_Return_Type()
    {
        var hub = new HubContract
        {
            Name = "Counter",
            RoutePath = "/hubs/counter",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "Get",
                    Parameters = [],
                    ReturnType = new PrimitiveRef(PrimitiveKind.Int32),
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("global::System.Threading.Tasks.Task<int> GetAsync(", file.Contents);
        Assert.Contains("return await _connection.InvokeAsync<int>(\"Get\", ct).ConfigureAwait(false);", file.Contents);
    }

    [Fact]
    public void Emits_Receiver_Method_That_Returns_IDisposable_From_Connection_On()
    {
        var hub = new HubContract
        {
            Name = "Chat",
            RoutePath = "/hubs/chat",
            ServerMethods = [],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "Message",
                    Parameters = [new HubParameter { Name = "text", Type = new PrimitiveRef(PrimitiveKind.String), IsRequired = true }],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.Contains("public global::System.IDisposable OnMessage(global::System.Action<string> handler)", file.Contents);
        Assert.Contains("var underlying = _connection.On<string>(\"Message\", handler);", file.Contents);
    }

    [Fact]
    public void Hub_Client_Does_Not_Expose_Public_HubConnection_Property()
    {
        var hub = new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        Assert.DoesNotContain("public global::Microsoft.AspNetCore.SignalR.Client.HubConnection Connection", file.Contents);
        Assert.DoesNotContain("Connection => _connection", file.Contents);
    }

    [Fact]
    public void Hub_Client_Exposes_State_And_ConnectionId_Properties()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        Assert.Contains("public global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState State => _connection.State;", file.Contents);
        Assert.Contains("public string? ConnectionId => _connection.ConnectionId;", file.Contents);
    }

    [Fact]
    public void Hub_Client_Exposes_StartAsync_StopAsync_RestartAsync_All_Idempotent()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        Assert.Contains("public global::System.Threading.Tasks.Task StartAsync(global::System.Threading.CancellationToken ct = default)", file.Contents);
        Assert.Contains("public async global::System.Threading.Tasks.Task StopAsync(global::System.Threading.CancellationToken ct = default)", file.Contents);
        Assert.Contains("public async global::System.Threading.Tasks.Task RestartAsync(global::System.Threading.CancellationToken ct = default)", file.Contents);
        // EnsureStartedAsync wired up
        Assert.Contains("private async global::System.Threading.Tasks.Task EnsureStartedAsync(global::System.Threading.CancellationToken ct)", file.Contents);
        Assert.Contains("private readonly global::System.Threading.SemaphoreSlim _connectGate", file.Contents);
    }

    [Fact]
    public void Hub_Client_Exposes_OnReconnecting_OnReconnected_OnClosed_Returning_IDisposable()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        Assert.Contains("public global::System.IDisposable OnReconnecting(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler)", file.Contents);
        Assert.Contains("public global::System.IDisposable OnReconnected(global::System.Func<string?, global::System.Threading.Tasks.Task> handler)", file.Contents);
        Assert.Contains("public global::System.IDisposable OnClosed(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler)", file.Contents);
    }

    [Fact]
    public void Hub_Client_Implements_IAsyncDisposable()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        Assert.Contains(": IPingHubClient, global::System.IAsyncDisposable", file.Contents);
        Assert.Contains("public async global::System.Threading.Tasks.ValueTask DisposeAsync()", file.Contents);
    }

    [Fact]
    public void Hub_Interface_Includes_Lifecycle_Members()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        Assert.Contains("public interface IPingHubClient : global::System.IAsyncDisposable", file.Contents);
        Assert.Contains("global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState State { get; }", file.Contents);
        Assert.Contains("string? ConnectionId { get; }", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task StartAsync(global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task StopAsync(global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("global::System.Threading.Tasks.Task RestartAsync(global::System.Threading.CancellationToken ct = default);", file.Contents);
        Assert.Contains("global::System.IDisposable OnReconnecting(global::System.Func<global::System.Exception?, global::System.Threading.Tasks.Task> handler);", file.Contents);
    }

    [Fact]
    public void Hub_Server_Methods_Use_EnsureStartedAsync_Before_Invoke()
    {
        var hub = new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "DoPing",
                    Parameters = [],
                    ReturnType = null,
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        // Method body now opens with EnsureStartedAsync; expression-bodied form is gone.
        Assert.Contains("await EnsureStartedAsync(ct).ConfigureAwait(false);", file.Contents);
        Assert.Contains("await _connection.InvokeAsync(\"DoPing\", ct).ConfigureAwait(false);", file.Contents);
        // Old expression-bodied syntax must NOT appear.
        Assert.DoesNotContain("=> _connection.InvokeAsync(\"DoPing\", ct);", file.Contents);
    }

    [Fact]
    public void HandlerSubscription_Helper_Is_Emitted_Once_Per_File()
    {
        var file = HubClientEmitter.Emit(BuildModel(
            new HubContract { Name = "A", RoutePath = "/a", ServerMethods = [], ReceiverMethods = [], Filter = FilterMetadata.Empty },
            new HubContract { Name = "B", RoutePath = "/b", ServerMethods = [], ReceiverMethods = [], Filter = FilterMetadata.Empty }
        ), DefaultOptions);

        // Exactly one declaration of the helper.
        var occurrences = System.Text.RegularExpressions.Regex.Matches(file.Contents, "internal sealed class HandlerSubscription").Count;
        Assert.Equal(1, occurrences);
    }

    [Fact]
    public void EnsureStartedAsync_Code_Shape_Has_Double_Checked_State_Inside_SemaphoreGate()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // Assert the canonical double-checked pattern is present:
        // 1. fast-path check before lock
        Assert.Contains("if (_connection.State == global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Connected) return;", file.Contents);
        // 2. await on the gate
        Assert.Contains("await _connectGate.WaitAsync(ct).ConfigureAwait(false);", file.Contents);
        // 3. inner check before StartAsync
        Assert.Contains("if (_connection.State == global::Microsoft.AspNetCore.SignalR.Client.HubConnectionState.Disconnected)", file.Contents);
        // 4. release in finally, defensive against disposed gate
        Assert.Contains("finally { try { _connectGate.Release(); } catch (global::System.ObjectDisposedException) { } }", file.Contents);
    }

    [Fact]
    public void Hub_Client_Has_Disposed_Flag_And_ObjectDisposedException_Guards()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // Atomic flag: an int-backed field so DisposeAsync can guard via Interlocked.Exchange.
        Assert.Contains("private int _disposed;", file.Contents);
        Assert.Contains("if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);", file.Contents);
        // The old non-atomic bool shape must be gone.
        Assert.DoesNotContain("private bool _disposed;", file.Contents);
        Assert.DoesNotContain("if (_disposed) throw", file.Contents);
    }

    [Fact]
    public void Hub_Client_DisposeAsync_Drains_Gate_Before_Disposing_Connection_And_Gate()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // DisposeAsync must atomically claim the disposed flag and early-return if a concurrent
        // caller already claimed it (no non-atomic check/set race), drain the gate (no ct),
        // stop+dispose the connection inside the gate, then dispose the gate after releasing —
        // this prevents tearing the gate down underneath an in-flight WaitAsync.
        Assert.Contains("if (global::System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;", file.Contents);
        // The old non-atomic check-then-set pair must be gone.
        Assert.DoesNotContain("if (_disposed) return;", file.Contents);
        Assert.DoesNotContain("_disposed = true;", file.Contents);
        Assert.Contains("await _connectGate.WaitAsync().ConfigureAwait(false);", file.Contents);
        Assert.Contains("await _connection.DisposeAsync().ConfigureAwait(false);", file.Contents);
        Assert.Contains("_connectGate.Dispose();", file.Contents);
    }

    [Fact]
    public void Hub_Client_Starts_The_Connection_In_One_Place_With_A_Linked_Source_It_Disposes()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // Every start is one DisposeAsync ends (#410), and none leaves its source registered with
        // the client's or the caller's token.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(file.Contents, @"_connection\.StartAsync\("));
        Assert.Contains("using var start = global::System.Threading.CancellationTokenSource.CreateLinkedTokenSource(ct, _disposing.Token);", file.Contents);
        Assert.Contains("await _connection.StartAsync(start.Token).ConfigureAwait(false);", file.Contents);

        // The start is ended before the gate it holds is waited for; the client's own source goes last.
        var cancel = file.Contents.IndexOf("_disposing.Cancel();", System.StringComparison.Ordinal);
        var drain = file.Contents.IndexOf("await _connectGate.WaitAsync().ConfigureAwait(false);", System.StringComparison.Ordinal);
        var dispose = file.Contents.IndexOf("_disposing.Dispose();", System.StringComparison.Ordinal);
        Assert.True(cancel >= 0 && cancel < drain && drain < dispose, $"{cancel}, {drain}, {dispose}");
    }

    [Fact]
    public void Hub_Client_RestartAsync_Holds_Gate_Around_Stop_And_Start()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // Slice out the RestartAsync method body to assert ordering within the method.
        var restartIndex = file.Contents.IndexOf("public async global::System.Threading.Tasks.Task RestartAsync(", System.StringComparison.Ordinal);
        Assert.True(restartIndex >= 0, "RestartAsync method not emitted");
        var nextMethodIndex = file.Contents.IndexOf("    public ", restartIndex + 1, System.StringComparison.Ordinal);
        if (nextMethodIndex < 0)
            nextMethodIndex = file.Contents.Length;
        var restartBody = file.Contents.Substring(restartIndex, nextMethodIndex - restartIndex);

        // RestartAsync must (a) acquire the gate, (b) call _connection.StopAsync(ct) directly
        // (not via the wrapper, which would re-enter the gate), (c) start the connection through
        // StartConnection, which does not take the gate and which DisposeAsync ends (#410), all
        // while holding the gate, (d) release the gate in finally with ODE catch.
        Assert.Contains("await _connectGate.WaitAsync(ct).ConfigureAwait(false);", restartBody);
        Assert.Contains("await _connection.StopAsync(ct).ConfigureAwait(false);", restartBody);
        Assert.Contains("await StartConnection(ct).ConfigureAwait(false);", restartBody);
        Assert.Contains("finally { try { _connectGate.Release(); } catch (global::System.ObjectDisposedException) { } }", restartBody);
    }

    [Fact]
    public void Hub_Client_StopAsync_Throws_ObjectDisposedException_After_Dispose()
    {
        var file = HubClientEmitter.Emit(BuildModel(new HubContract
        {
            Name = "Ping",
            RoutePath = "/hubs/ping",
            ServerMethods = [],
            ReceiverMethods = [],
            Filter = FilterMetadata.Empty,
        }), DefaultOptions);

        // Slice out the StopAsync method body so the assertion is scoped to it
        // (the same _disposed-throw substring is also emitted by EnsureStartedAsync,
        // RestartAsync; this test specifically locks down StopAsync's guard).
        var stopIndex = file.Contents.IndexOf("public async global::System.Threading.Tasks.Task StopAsync(", System.StringComparison.Ordinal);
        Assert.True(stopIndex >= 0, "StopAsync method not emitted");
        var nextMethodIndex = file.Contents.IndexOf("    public ", stopIndex + 1, System.StringComparison.Ordinal);
        if (nextMethodIndex < 0)
            nextMethodIndex = file.Contents.Length;
        var stopBody = file.Contents.Substring(stopIndex, nextMethodIndex - stopIndex);

        Assert.Contains("if (_disposed != 0) throw new global::System.ObjectDisposedException(GetType().FullName);", stopBody);
    }

    [Fact]
    public void Emits_Obsolete_Attribute_On_Server_And_Receiver_Methods()
    {
        var hub = new HubContract
        {
            Name = "Chat",
            RoutePath = "/hubs/chat",
            ServerMethods =
            [
                new HubMethod
                {
                    Name = "Send",
                    Parameters = [new HubParameter { Name = "message", Type = new PrimitiveRef(PrimitiveKind.String) }],
                    Obsolete = new Obsolescence { Message = "Use SendV2 instead.", IsError = true },
                    Filter = FilterMetadata.Empty,
                },
            ],
            ReceiverMethods =
            [
                new HubMethod
                {
                    Name = "ItemChanged",
                    Parameters = [new HubParameter { Name = "id", Type = new PrimitiveRef(PrimitiveKind.String) }],
                    Obsolete = new Obsolescence { Message = "Use ItemChangedV2 instead." },
                    Filter = FilterMetadata.Empty,
                },
            ],
            Filter = FilterMetadata.Empty,
        };

        var file = HubClientEmitter.Emit(BuildModel(hub), DefaultOptions);

        // Interface member + class implementation each — for both directions.
        Assert.Equal(2, file.Contents.Split("[global::System.Obsolete(\"Use SendV2 instead.\", true)]").Length - 1);
        Assert.Equal(2, file.Contents.Split("[global::System.Obsolete(\"Use ItemChangedV2 instead.\")]").Length - 1);
    }
}
