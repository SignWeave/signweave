using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #67: a value of a variant passed for a polymorphic parameter of a hub method. The JSON hub
/// protocol of the .NET client of SignalR writes each argument with its runtime type, so a
/// <c>Cat</c> passed for an <c>Animal</c> arrives without its discriminator, and the hub cannot
/// bind the abstract parameter. The generated client passes such an argument so that its declared
/// type decides.
/// </summary>
public sealed class PolymorphicArgumentRoundTripTests
{
    private static readonly Lazy<InlineHubClient> Client = new(() => InlineHubClient.Generate(HubBackends.FlatPolymorphism));

    /// <summary>
    /// The premise, as SignalR.Client 8 (the version the generated project references) writes an
    /// argument: <c>JsonSerializer.Serialize(writer, argument, argument.GetType(), options)</c>.
    /// A <c>Cat</c> has no discriminator then; the generated wrapper, written the same way, has.
    /// (The client of version 10, which this test project runs, writes an argument as an object,
    /// with the discriminator of its nearest polymorphic type.)
    /// </summary>
    [Fact]
    public void Written_With_Its_Runtime_Type_A_Variant_Has_No_Discriminator_And_The_Wrapper_Has()
    {
        var options = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        var cat = Activator.CreateInstance(Client.Value.Type("Cat"), "tom", 9)!;
        var wrapper = Activator.CreateInstance(Client.Value.Type("DeclaredArgument`1").MakeGenericType(Client.Value.Type("Animal")), cat)!;

        Assert.Equal("""{"lives":9,"name":"tom"}""", System.Text.Json.JsonSerializer.Serialize(cat, cat.GetType(), options));
        Assert.Equal("""{"$type":"cat","lives":9,"name":"tom"}""", System.Text.Json.JsonSerializer.Serialize(wrapper, wrapper.GetType(), options));
    }

    [Fact]
    public void A_Polymorphic_Argument_Is_Passed_In_The_Wrapper_And_Others_As_They_Are()
    {
        Assert.Contains("new DeclaredArgument<Animal>(animal), others, ct)", Client.Value.HubClients, StringComparison.Ordinal);
    }

    [Fact(Timeout = 30_000)]
    public async Task The_Facade_Passes_A_Variant_For_A_Polymorphic_Parameter()
    {
        await using var backend = await InlineBackend.HostAsync(HubBackends.FlatPolymorphism, listen: true);
        await using var facade = Client.Value.Connect(backend);
        var zoo = InlineHubClient.Hub(facade, "Zoo");

        var cat = Activator.CreateInstance(Client.Value.Type("Cat"), "tom", 9)!;
        Assert.Equal("Cat { Name = tom, Lives = 9 }", $"{await zoo.EchoAnimalAsync((dynamic)cat)}");

        var dog = Activator.CreateInstance(Client.Value.Type("Dog"), "rex", true)!;
        var others = Array.CreateInstance(Client.Value.Type("Animal"), 1);
        others.SetValue(cat, 0);
        Assert.Equal("Dog { Name = rex, Barks = True } + 1", await zoo.DescribeAsync((dynamic)dog, (dynamic)others));
    }
}
