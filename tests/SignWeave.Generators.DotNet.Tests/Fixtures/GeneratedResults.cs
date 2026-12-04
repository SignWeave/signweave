using System.Reflection;
using System.Runtime.ExceptionServices;

namespace SignWeave.Generators.DotNet.Tests.Fixtures;

/// <summary>
/// Takes apart the result a generated REST method returns (#297), for tests that call the
/// methods by reflection and are about something else than the result's shape: what was sent,
/// how a value is read.
/// </summary>
internal static class GeneratedResults
{
    /// <summary>
    /// What a caller gets from <c>EnsureSuccess()</c> where the operation declares one arm: the
    /// value of that arm, or null where it has no body. An arm that is not the success throws its
    /// <c>ApiException</c>. A result of an operation with several arms is returned as it is, for
    /// the test to look into.
    /// </summary>
    public static object? OfOneArm(object? result) => OfOneArm(result, out _);

    /// <inheritdoc cref="OfOneArm(object?)"/>
    /// <param name="result">What the method returned.</param>
    /// <param name="hasValue">False where the success arm has no body.</param>
    public static object? OfOneArm(object? result, out bool hasValue)
    {
        hasValue = true;
        if (result?.GetType().DeclaringType is not { IsAbstract: true } union
            || union.GetMethod("EnsureSuccess", Type.EmptyTypes) is not { } ensureSuccess
            || union.GetNestedTypes().Count(t => t.Name != "Unexpected" && t.IsSubclassOf(union)) != 1)
        {
            return result;
        }

        hasValue = ensureSuccess.ReturnType != typeof(void);
        try
        {
            return ensureSuccess.Invoke(result, null);
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(e.InnerException).Throw();
            throw;
        }
    }

    /// <summary>The value of an awaited <c>Task&lt;T&gt;</c>.</summary>
    public static object? ResultOf(Task task) => task.GetType().GetProperty("Result")!.GetValue(task);
}
