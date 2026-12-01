using Xunit;

namespace SignWeave.Generators.DotNet.Tests;

/// <summary>
/// The test classes that must not run while any other test runs. xUnit runs a collection that
/// disables parallelization after all others, on its own (#279); every other class is a
/// collection of its own and runs in parallel.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>
/// The hub-lifecycle DisposeAsync test (<c>Integration/GeneratedHubLifecycleTests.cs</c>)
/// subscribes to the process-global <c>TaskScheduler.UnobservedTaskException</c> event to assert
/// that no in-flight task fault escapes unobserved. A test running at the same time could have
/// its own unobserved exception captured by that handler and fail this test spuriously
/// (Copilot review, PR #23).
/// </item>
/// <item>
/// The tests that wait a fixed time for a hub event that is expected to arrive
/// (<c>HubStreamPayloadPremiseTests</c>, <c>NestedPolymorphismPremiseTests</c>) keep the
/// quiet machine they had while the whole assembly ran serially.
/// </item>
/// </list>
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AloneCollection
{
    public const string Name = "Alone";
}
