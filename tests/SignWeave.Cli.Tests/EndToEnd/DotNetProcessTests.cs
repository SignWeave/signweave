using SignWeave.Tests.Shared;
using Xunit;
using Xunit.Sdk;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>#427: a <c>dotnet</c> command that hangs or fails in a test fails it with what the command printed.</summary>
public sealed class DotNetProcessTests
{
    [Fact]
    public async Task A_Command_That_Does_Not_End_Is_Stopped_With_What_It_Started_And_Its_Output_Is_Shown()
    {
        // On a busy machine the limit can pass before the command has printed anything: then it
        // gets twice the time.
        for (var limit = TimeSpan.FromSeconds(2); ; limit *= 2)
        {
            var failure = await Assert.ThrowsAsync<FailException>(() => DotNetProcess.RunAsync(Command(TestCommands.WaitForChild), limit));

            Assert.Contains($"{TestCommands.WaitForChild} did not finish within {limit}", failure.Message, StringComparison.Ordinal);
            // What it did before that says whether it waited or was only slow.
            Assert.Contains(DotNetProcess.Watched, failure.Message, StringComparison.Ordinal);
            Assert.Contains(", the command itself: ", failure.Message, StringComparison.Ordinal);
            // The child holds the output as long as it runs, so it was stopped as well.
            Assert.DoesNotContain(DotNetProcess.StillHeld, failure.Message, StringComparison.Ordinal);
            if (failure.Message.Contains("waiting", StringComparison.Ordinal))
                return;
            Assert.True(limit < TimeSpan.FromMinutes(1), failure.Message);
        }
    }

    [Fact]
    public async Task A_Command_That_Fails_Shows_Its_Exit_Code_And_Both_Streams()
    {
        var result = await DotNetProcess.RunAsync(Command(TestCommands.Fail));
        Assert.Equal(new DotNetResult(3, "written to stdout" + Environment.NewLine, "written to stderr" + Environment.NewLine), result);

        var failure = await Assert.ThrowsAsync<TrueException>(() => DotNetProcess.SucceedAsync(Command(TestCommands.Fail)));
        Assert.Contains($"{TestCommands.Fail} failed with exit code 3", failure.Message, StringComparison.Ordinal);
        Assert.Contains("written to stdout", failure.Message, StringComparison.Ordinal);
        Assert.Contains("written to stderr", failure.Message, StringComparison.Ordinal);
    }

    private static string Command(string name) => $"\"{typeof(TestCommands).Assembly.Location}\" {name}";
}
