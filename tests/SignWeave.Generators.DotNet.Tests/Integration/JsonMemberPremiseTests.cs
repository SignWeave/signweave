using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #199 and #200, the premise of ADR 0033: which properties System.Text.Json reads from a
/// payload, which it writes, and when it leaves a key out. No generated client is involved: the
/// types are serialized with the real serializer, with the web defaults ASP.NET Core uses. What a
/// request shape and a response shape contain follows from what these tests show. What model
/// binding reads of a query object is shown by <see cref="QueryObjectBindingTests"/>.
/// </summary>
public sealed class JsonMemberPremiseTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    // ── What the serializer reads ──

    [Fact]
    public void A_Getter_Only_Value_Is_Written_And_Never_Read()
    {
        Assert.Equal("""{"page":1,"size":20,"offset":0}""", Write(new Paging()));

        var read = Read<Paging>("""{"page":3,"size":10,"offset":999}""");
        Assert.Equal(20, read.Offset);

        // Also an auto-property without a setter, which has a backing field.
        Assert.Equal(5, Read<GetterOnlyAuto>("""{"value":9}""").Value);
        Assert.Equal("""{"value":5}""", Write(new GetterOnlyAuto()));
    }

    [Fact]
    public void A_Getter_Only_Collection_Or_Object_Is_Written_And_Not_Read()
    {
        var read = Read<GetterOnlyContainers>("""{"tags":["a"],"counts":{"x":1},"inner":{"name":"n"}}""");

        Assert.Empty(read.Tags);
        Assert.Empty(read.Counts);
        Assert.Null(read.Inner.Name);
        Assert.Equal("""{"tags":[],"counts":{},"inner":{"name":null}}""", Write(new GetterOnlyContainers()));
    }

    [Fact]
    public void A_Getter_Only_Collection_Is_Read_When_The_Property_Or_The_Type_Asks_For_Populate()
    {
        Assert.Equal(["a"], Read<PopulatedProperty>("""{"tags":["a"],"other":["b"]}""").Tags);
        Assert.Empty(Read<PopulatedProperty>("""{"tags":["a"],"other":["b"]}""").Other);

        var read = Read<PopulatedType>("""{"tags":["a"],"inner":{"name":"n"}}""");
        Assert.Equal(["a"], read.Tags);
        Assert.Equal("n", read.Inner.Name);
    }

    [Fact]
    public void An_Init_Accessor_And_A_Required_Property_Are_Read()
    {
        Assert.Equal("n", Read<InitOnly>("""{"name":"n"}""").Name);
        Assert.Equal("n", Read<WithRequired>("""{"name":"n"}""").Name);
        Assert.Throws<JsonException>(() => Read<WithRequired>("{}"));
    }

    [Fact]
    public void A_Property_With_A_Non_Public_Setter_Is_Written_And_Not_Read_Unless_It_Has_JsonInclude()
    {
        Assert.Equal("initial", Read<NonPublicSetters>("""{"private":"p","internal":"i","protected":"q","included":"x"}""").Private);
        Assert.Equal("initial", Read<NonPublicSetters>("""{"internal":"i"}""").Internal);
        Assert.Equal("initial", Read<NonPublicSetters>("""{"protected":"q"}""").ProtectedValue);
        Assert.Equal("x", Read<NonPublicSetters>("""{"included":"x"}""").Included);
        Assert.Equal(
            """{"private":"initial","internal":"initial","protectedValue":"initial","included":"initial"}""",
            Write(new NonPublicSetters()));
    }

    [Fact]
    public void A_Property_With_A_Non_Public_Getter_Is_Read_And_Not_Written_Unless_It_Has_JsonInclude()
    {
        var read = Read<NonPublicGetters>("""{"hidden":"h","included":"i"}""");
        Assert.Equal("h", read.SeenHidden);
        Assert.Equal("i", read.SeenIncluded);
        Assert.Equal("""{"included":"i","seenHidden":"h","seenIncluded":"i"}""", Write(read));
    }

    [Fact]
    public void A_Set_Only_Property_Is_Read_And_Not_Written()
    {
        var read = Read<SetOnly>("""{"value":"v"}""");
        Assert.Equal("v", read.Seen);
        Assert.Equal("""{"seen":"v"}""", Write(read));
    }

    [Fact]
    public void A_Positional_Record_Reads_Its_Parameters_And_Not_Its_Getter_Only_Members()
    {
        var read = Read<Positional>("""{"name":"n","count":4,"twice":100}""");
        Assert.Equal(new Positional("n", 4), read);
        Assert.Equal(8, read.Twice);
        Assert.Equal("""{"name":"n","count":4,"twice":8}""", Write(read));

        // A parameter with a default may be absent; one without is filled with its type's default.
        Assert.Equal(new Positional("n"), Read<Positional>("""{"name":"n"}"""));
        Assert.Equal(new Positional(null!), Read<Positional>("{}"));
    }

    [Fact]
    public void A_Class_With_One_Constructor_Reads_A_Getter_Only_Property_Through_Its_Parameter()
    {
        var read = Read<Constructed>("""{"name":"n","other":7}""");
        Assert.Equal("n", read.Name);
        Assert.Equal(0, read.Other);
    }

    [Fact]
    public void A_Constructor_Without_Parameters_Wins_Unless_Another_Has_JsonConstructor()
    {
        // The parameterless constructor is used: Name has no setter, so it is not read.
        Assert.Null(Read<TwoConstructors>("""{"name":"n"}""").Name);
        Assert.Equal("n", Read<MarkedConstructor>("""{"name":"n"}""").Name);
    }

    [Fact]
    public void JsonIgnore_Without_A_Condition_Is_Neither_Read_Nor_Written()
    {
        Assert.Equal("initial", Read<Ignores>("""{"always":"x"}""").Always);
        Assert.DoesNotContain("always", Write(new Ignores()));
    }

    [Fact]
    public void A_Writing_Condition_Leaves_Reading_Alone()
    {
        var read = Read<Ignores>("""{"never":"a","whenNull":"b","whenDefault":3}""");
        Assert.Equal(("a", "b", 3), (read.Never, read.WhenNull, read.WhenDefault));
    }

    [Fact]
    public void WhenReading_Is_Written_And_Not_Read_And_WhenWriting_Is_Read_And_Not_Written()
    {
        var read = Read<Ignores>("""{"notRead":"x","notWritten":"y"}""");
        Assert.Equal("initial", read.NotRead);
        Assert.Equal("y", read.NotWritten);

        var written = Write(new Ignores());
        Assert.Contains("\"notRead\":\"initial\"", written);
        Assert.DoesNotContain("notWritten", written);
    }

    // ── When the serializer leaves a key out ──

    [Fact]
    public void Without_An_Ignore_Condition_Every_Key_Is_Written_A_Null_Included()
        => Assert.Equal("""{"name":"n","note":null,"count":0,"limit":null}""", Write(new Customer { Name = "n" }));

    [Fact]
    public void WhenWritingNull_Leaves_Out_A_Null_And_Nothing_Else()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

        Assert.Equal("""{"name":"n","count":0}""", JsonSerializer.Serialize(new Customer { Name = "n" }, options));
        Assert.Equal(
            """{"name":"n","note":"x","count":0,"limit":0}""",
            JsonSerializer.Serialize(new Customer { Name = "n", Note = "x", Limit = 0 }, options));
    }

    [Fact]
    public void WhenWritingDefault_Leaves_Out_A_Null_And_The_Default_Of_A_Value_Type()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault };

        Assert.Equal("""{"name":"n"}""", JsonSerializer.Serialize(new Customer { Name = "n" }, options));
        // A nullable value type is left out when null, not when it holds its type's default.
        Assert.Equal("""{"name":"n","count":2,"limit":0}""", JsonSerializer.Serialize(new Customer { Name = "n", Count = 2, Limit = 0 }, options));
    }

    [Fact]
    public void A_Condition_On_The_Property_Wins_Over_The_Options()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        Assert.Equal("""{"never":null,"notRead":"initial"}""", JsonSerializer.Serialize(new Ignores { Never = null, NotRead = "initial" }, options));
        // Any condition on the property switches the one of the options off, also WhenReading.
        Assert.Equal("""{"never":null,"notRead":null}""", JsonSerializer.Serialize(new Ignores { Never = null, NotRead = null }, options));

        // And without one in the options, the property's own condition leaves its key out.
        Assert.Equal("""{"never":null,"notRead":null}""", Write(new Ignores { Never = null, NotRead = null }));
        Assert.Equal(
            """{"never":null,"whenNull":"b","whenDefault":1,"notRead":null}""",
            Write(new Ignores { Never = null, WhenNull = "b", WhenDefault = 1, NotRead = null }));
    }

    [Fact]
    public void In_The_Options_Only_The_Two_Writing_Conditions_Have_An_Effect()
    {
        Assert.Throws<ArgumentException>(() => new JsonSerializerOptions { DefaultIgnoreCondition = JsonIgnoreCondition.Always });

        // WhenReading and WhenWriting are accepted there and change nothing.
        foreach (var condition in new[] { JsonIgnoreCondition.WhenReading, JsonIgnoreCondition.WhenWriting })
        {
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = condition };
            Assert.Equal("""{"name":null}""", JsonSerializer.Serialize(new Inner(), options));
            Assert.Equal("n", JsonSerializer.Deserialize<Inner>("""{"name":"n"}""", options)!.Name);
        }
    }

    [Fact]
    public void IgnoreReadOnlyProperties_Leaves_Out_Getter_Only_Members_But_Not_Collections()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { IgnoreReadOnlyProperties = true };

        Assert.Equal("""{"page":1,"size":20}""", JsonSerializer.Serialize(new Paging(), options));
        // A getter-only object goes, a getter-only collection stays.
        Assert.Equal("""{"tags":[],"counts":{}}""", JsonSerializer.Serialize(new GetterOnlyContainers(), options));
        // A property with a non-public setter is read-only to the serializer as well.
        Assert.Equal("""{"included":"initial"}""", JsonSerializer.Serialize(new NonPublicSetters(), options));
        // A positional record's members are not read-only: they have an init accessor.
        Assert.Equal("""{"name":"n","count":3}""", JsonSerializer.Serialize(new Positional("n"), options));
    }

    [Fact]
    public void ProblemDetails_Leaves_Out_Its_Null_Members_Under_Any_Options()
    {
        Assert.Equal("""{"status":404}""", Write(new ProblemDetails { Status = 404 }));
        Assert.Equal(
            """{"title":"t","errors":{}}""",
            Write(new ValidationProblemDetails { Title = "t" }));
    }

    private static string Write<T>(T value) => JsonSerializer.Serialize(value, Web);

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Web)!;

    public sealed class Paging
    {
        public int Page { get; set; } = 1;
        public int Size { get; set; } = 20;
        public int Offset => (Page - 1) * Size;
    }

    public sealed class GetterOnlyAuto
    {
        public int Value { get; } = 5;
    }

    public sealed class Inner
    {
        public string? Name { get; set; }
    }

    public sealed class GetterOnlyContainers
    {
        public List<string> Tags { get; } = [];
        public Dictionary<string, int> Counts { get; } = [];
        public Inner Inner { get; } = new();
    }

    public sealed class PopulatedProperty
    {
        [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
        public List<string> Tags { get; } = [];

        public List<string> Other { get; } = [];
    }

    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public sealed class PopulatedType
    {
        public List<string> Tags { get; } = [];
        public Inner Inner { get; } = new();
    }

    public sealed class InitOnly
    {
        public string? Name { get; init; }
    }

    public sealed class WithRequired
    {
        public required string Name { get; set; }
    }

    public class NonPublicSetters
    {
        public string? Private { get; private set; } = "initial";
        public string? Internal { get; internal set; } = "initial";
        public string? ProtectedValue { get; protected set; } = "initial";

        [JsonInclude]
        public string? Included { get; private set; } = "initial";
    }

    public sealed class NonPublicGetters
    {
        private string? _hidden;
        private string? _included;

        public string? Hidden { private get => _hidden; set => _hidden = value; }

        [JsonInclude]
        public string? Included { private get => _included; set => _included = value; }

        public string? SeenHidden => Hidden;
        public string? SeenIncluded => Included;
    }

    public sealed class SetOnly
    {
        private string? _value;

        public string? Value { set => _value = value; }
        public string? Seen => _value;
    }

    public sealed record Positional(string Name, int Count = 3)
    {
        public int Twice => Count * 2;
    }

    public sealed class Constructed(string name)
    {
        public string Name { get; } = name;
        public int Other { get; }
    }

    public sealed class TwoConstructors
    {
        public TwoConstructors()
        {
        }

        public TwoConstructors(string name) => Name = name;

        public string? Name { get; }
    }

    public sealed class MarkedConstructor
    {
        public MarkedConstructor()
        {
        }

        [JsonConstructor]
        public MarkedConstructor(string name) => Name = name;

        public string? Name { get; }
    }

    public sealed class Ignores
    {
        [JsonIgnore]
        public string? Always { get; set; } = "initial";

        [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
        public string? Never { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? WhenNull { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int WhenDefault { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenReading)]
        public string? NotRead { get; set; } = "initial";

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
        public string? NotWritten { get; set; }
    }

    public sealed class Customer
    {
        public required string Name { get; init; }
        public string? Note { get; set; }
        public int Count { get; set; }
        public int? Limit { get; set; }
    }
}
