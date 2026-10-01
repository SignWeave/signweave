using System.Collections.Concurrent;
using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>
/// A shared YamlDotNet deserializer threw "Exception during deserialization" when several threads
/// parsed at once on first use (parallel test classes hit it). ConfigLoader must be safe to call concurrently.
/// </summary>
public sealed class ConfigLoaderConcurrencyTests
{
    [Fact]
    public void Parse_Is_Safe_Under_Concurrent_Cold_Start()
    {
        string[] yamls =
        [
            "targets:\n  - name: dotnet\n    options:\n      rootNamespace: Good.Name\n",
            "serialization:\n  rest:\n    enumNaming: asWritten\n",
            "routeOptions:\n  lowercaseUrls: true\n",
            "targets:\n  - name: vue\n    exclude: [\"A.**\"]\n",
        ];
        var errors = new ConcurrentBag<string>();
        Parallel.For(0, 256, new ParallelOptions { MaxDegreeOfParallelism = 32 }, i =>
        {
            try
            {
                ConfigLoader.Parse(yamls[i % yamls.Length]);
            }
            catch (Exception e)
            {
                errors.Add(e.ToString());
            }
        });
        Assert.True(errors.IsEmpty, errors.Count + " errors:\n" + string.Join("\n----\n", errors.Take(2)));
    }
}
