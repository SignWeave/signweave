using System.Diagnostics;
using System.Reflection;

namespace SignWeave.Cli.Tests.EndToEnd;

/// <summary>
/// The commands <see cref="DotNetProcessTests"/> runs, as the entry point of this assembly:
/// <c>dotnet SignWeave.Cli.Tests.dll fail</c>. They start in a fraction of a second, where a
/// project of their own would have to be built first.
/// </summary>
internal static class TestCommands
{
    public const string Fail = "fail";

    /// <summary>Starts <see cref="Wait"/> and waits for it, as a build that hangs mostly waits for a process it started.</summary>
    public const string WaitForChild = "wait-for-child";

    private const string Wait = "wait";

    public static int Main(string[] args)
    {
        switch (args)
        {
            case [Fail]:
                Console.Out.WriteLine("written to stdout");
                Console.Error.WriteLine("written to stderr");
                return 3;

            case [WaitForChild]:
                using (var child = Process.Start(Environment.ProcessPath!, [Assembly.GetExecutingAssembly().Location, Wait]))
                    child.WaitForExit();
                return 0;

            case [Wait]:
                Console.Out.WriteLine("waiting");
                // Longer than the longest limit of the test and the wait for the output after it, and
                // not forever: when nobody stops it, it also holds the output of the test run.
                Thread.Sleep(TimeSpan.FromMinutes(2));
                return 0;

            default:
                return 1;
        }
    }
}
