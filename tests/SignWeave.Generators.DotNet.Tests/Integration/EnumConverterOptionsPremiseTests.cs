using System.Text.Json;
using System.Text.Json.Serialization;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #233, the premise: what the real System.Text.Json writes when the options have the generic
/// <c>JsonStringEnumConverter&lt;T&gt;</c>, alone, next to the converter for every enum, and
/// next to converters on a property and on the enum. No generated client is involved.
/// </summary>
public sealed class EnumConverterOptionsPremiseTests
{
    public enum Priority
    {
        VeryLow,
        High,
    }

    public enum Colour
    {
        DarkRed,
        Green,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<Shade>))]
    public enum Shade
    {
        PaleBlue,
    }

    public sealed record Holder(Priority Priority, Colour Colour);

    public sealed record Mixed(
        Priority Plain,
        [property: JsonConverter(typeof(JsonStringEnumConverter))] Priority AsWritten,
        [property: JsonConverter(typeof(JsonNumberEnumConverter<Priority>))] Priority AsNumber,
        Shade Shade);

    private static string Write(object value, params JsonConverter[] converters)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        foreach (var converter in converters)
            options.Converters.Add(converter);
        return JsonSerializer.Serialize(value, options);
    }

    private static readonly Holder Value = new(Priority.VeryLow, Colour.DarkRed);

    [Fact]
    public void The_Generic_Converter_Makes_Its_Enum_A_String_And_No_Other()
    {
        Assert.Equal("""{"priority":0,"colour":0}""", Write(Value));
        Assert.Equal("""{"priority":"VeryLow","colour":0}""", Write(Value, new JsonStringEnumConverter<Priority>()));
        Assert.Equal("""{"priority":"veryLow","colour":0}""", Write(Value, new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase)));
        Assert.Equal("""{"priority":"very_low","colour":0}""", Write(Value, new JsonStringEnumConverter<Priority>(namingPolicy: JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false)));
    }

    [Fact]
    public void Each_Enum_Has_The_Policy_Of_Its_Own_Converter()
    {
        Assert.Equal(
            """{"priority":"veryLow","colour":"DARK_RED"}""",
            Write(Value, new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase), new JsonStringEnumConverter<Colour>(JsonNamingPolicy.SnakeCaseUpper)));
    }

    [Fact]
    public void Of_Several_Converters_For_One_Enum_The_First_Added_Decides()
    {
        // Two generic ones.
        Assert.Equal(
            """{"priority":"veryLow","colour":0}""",
            Write(Value, new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase), new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)));
        // The generic one before the converter for every enum: its own policy for its enum.
        Assert.Equal(
            """{"priority":"very_low","colour":"darkRed"}""",
            Write(Value, new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));
        // Behind it, it is never asked.
        Assert.Equal(
            """{"priority":"veryLow","colour":"darkRed"}""",
            Write(Value, new JsonStringEnumConverter(JsonNamingPolicy.CamelCase), new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower)));
    }

    [Fact]
    public void A_Converter_On_A_Property_Wins_Over_It_And_It_Wins_Over_One_On_The_Enum()
    {
        var value = new Mixed(Priority.VeryLow, Priority.VeryLow, Priority.VeryLow, Shade.PaleBlue);

        Assert.Equal(
            """{"plain":"very_low","asWritten":"VeryLow","asNumber":0,"shade":"pale_blue"}""",
            Write(value, new JsonStringEnumConverter<Priority>(JsonNamingPolicy.SnakeCaseLower), new JsonStringEnumConverter<Shade>(JsonNamingPolicy.SnakeCaseLower)));
        // Without a converter in the options the one on the enum writes the names as written.
        Assert.Equal("""{"plain":0,"asWritten":"VeryLow","asNumber":0,"shade":"PaleBlue"}""", Write(value));
    }

    [Fact]
    public void It_Reads_What_It_Writes()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter<Priority>(JsonNamingPolicy.CamelCase));

        Assert.Equal(new Holder(Priority.VeryLow, Colour.Green), JsonSerializer.Deserialize<Holder>("""{"priority":"veryLow","colour":1}""", options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<Holder>("""{"priority":"veryLow","colour":"Green"}""", options));
    }

    [Fact]
    public void A_Source_Generation_Context_With_UseStringEnumConverter_Writes_Strings_As_A_Resolver_Of_Other_Options()
    {
        // The options of a backend with the context as their resolver, as an AOT template sets them up.
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.TypeInfoResolverChain.Insert(0, StringEnumContext.Default);

        Assert.Equal("""{"priority":"VeryLow","colour":"DarkRed"}""", JsonSerializer.Serialize(Value, options));
        // A context without the setting writes numbers.
        var plain = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        plain.TypeInfoResolverChain.Insert(0, PlainEnumContext.Default);
        Assert.Equal("""{"priority":0,"colour":0}""", JsonSerializer.Serialize(Value, plain));
    }
}

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(EnumConverterOptionsPremiseTests.Holder))]
internal sealed partial class StringEnumContext : JsonSerializerContext;

[JsonSerializable(typeof(EnumConverterOptionsPremiseTests.Holder))]
internal sealed partial class PlainEnumContext : JsonSerializerContext;
