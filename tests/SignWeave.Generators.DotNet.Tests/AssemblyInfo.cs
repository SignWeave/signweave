// The hub-lifecycle DisposeAsync integration test (Integration/GeneratedHubLifecycleTests.cs)
// subscribes to the process-global TaskScheduler.UnobservedTaskException event to assert no
// in-flight task fault escapes unobserved. That handler is global, so with xUnit's default
// cross-collection parallelization a *different* test running in parallel could have its own
// unobserved exception captured by this handler and fail this test spuriously. Serialize the
// assembly so no other test runs while that handler is subscribed. (Copilot review, PR #23.)
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
