namespace SignWeave.Tests.Shared;

/// <summary>
/// Checks how a generated hub wrapper (Vue composable, React hook) builds its SignalR
/// connection (#68).
/// </summary>
internal static class HubConnectionChain
{
    /// <summary>
    /// The connection is built with automatic reconnect. Without it SignalR never raises
    /// <c>onreconnecting</c> or <c>onreconnected</c>, which the wrapper registers handlers for: a
    /// dropped connection goes straight to <c>onclose</c> and stays closed.
    /// </summary>
    public static void AssertReconnectsAutomatically(string wrapper)
    {
        var builder = Only(wrapper, "new HubConnectionBuilder()");
        var url = Only(wrapper, ".withUrl(");
        var reconnect = Only(wrapper, ".withAutomaticReconnect()");
        var build = Only(wrapper, ".build()");
        Xunit.Assert.True(
            builder < url && url < reconnect && reconnect < build,
            "The connection has to be built as new HubConnectionBuilder().withUrl(…).withAutomaticReconnect() … .build().");

        // The handlers that only automatic reconnect makes reachable.
        Xunit.Assert.True(build < Only(wrapper, ".onreconnecting("));
        Xunit.Assert.True(build < Only(wrapper, ".onreconnected("));
    }

    /// <summary>The position of a text that has to occur exactly once.</summary>
    private static int Only(string wrapper, string text)
    {
        var first = wrapper.IndexOf(text, StringComparison.Ordinal);
        Xunit.Assert.True(first >= 0, $"The wrapper does not contain \"{text}\".");
        Xunit.Assert.True(wrapper.IndexOf(text, first + text.Length, StringComparison.Ordinal) < 0, $"The wrapper contains \"{text}\" more than once.");
        return first;
    }
}
