using SignWeave.Core.IR;
using SignWeave.Roslyn.Extraction;
using SignWeave.Roslyn.Tests.Fixtures;

namespace SignWeave.Roslyn.Tests.Extraction;

/// <summary>
/// #290: which dictionaries the extractor keeps as query parameters, query members and form
/// fields, and which it leaves out with a warning. How the clients send them, and what model
/// binding makes of it, is in <c>DictionaryRoundTripTests</c> and <c>DictionaryBindingTests</c>.
/// </summary>
public sealed class DictionaryExtractionTests
{
    private static ExtractionResult Extract(string actions)
    {
        var compilation = CompilationFixture.Build($$"""
            using System;
            using System.Collections.Generic;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Mvc.ModelBinding;
            namespace Test;
            public enum Color { Red, Green }
            public sealed class Item { public int X { get; set; } }
            public sealed class Filter
            {
                public Dictionary<string, int>? Counts { get; set; }
                public IDictionary<Color, List<string>> Groups { get; set; } = null!;
                public Dictionary<string, string> Fixed { get; } = new();
                public Dictionary<string, Item>? Items { get; set; }
                public IReadOnlyDictionary<string, string>? Frozen { get; set; }
            }
            public sealed class Tags : Dictionary<string, string> { }
            public sealed class Names : List<string> { }
            public sealed class Named { public int Id { get; set; } public Dictionary<string, Names>? ByKey { get; set; } public Inner? In { get; set; } }
            public sealed class Codes : List<string>, IParsable<Codes>
            {
                public static Codes Parse(string s, IFormatProvider? provider) => new();
                public static bool TryParse(string? s, IFormatProvider? provider, out Codes result) { result = new(); return true; }
            }
            public sealed class Pairs : Dictionary<string, string> { public static bool TryParse(string? s, out Pairs result) { result = new(); return true; } }
            public sealed class Coded
            {
                public int Id { get; set; }
                public Codes? One { get; set; }
                public Pairs? Two { get; set; }
                public List<Codes>? All { get; set; }
                public Pairs[]? Many { get; set; }
                public Dictionary<string, Codes>? ByKey { get; set; }
                public Dictionary<string, List<Codes>>? Lists { get; set; }
                public Dictionary<Codes, int>? Keys { get; set; }
                public Codes Fixed { get; } = new();
                public Codes[] FixedArray => [];
                public IReadOnlyDictionary<string, Codes>? Frozen { get; set; }
                public Uri? Link { get; set; }
            }
            public sealed class Order : List<Item> { }
            public sealed class Sized(int capacity) : List<int>(capacity);
            public sealed class Orders : Dictionary<string, Order> { }
            public sealed class Advised { public int Id { get; set; } public Names? Names { get; set; } public Sized Sized { get; set; } = new(10); public Order? Order { get; set; } public Tags? Tags { get; set; } public Orders? Orders { get; set; } }
            public sealed class Inner { public int X { get; set; } public IDictionary<string, Names?>? ByKey { get; set; } }
            public sealed class ItemBinder : IModelBinder
            {
                public System.Threading.Tasks.Task BindModelAsync(ModelBindingContext context) => System.Threading.Tasks.Task.CompletedTask;
            }
            public sealed class Upload
            {
                public Dictionary<string, string>? Labels { get; set; }
                public Dictionary<string, Item>? Items { get; set; }
            }
            [ApiController, Route("items")] public sealed class ItemsController : ControllerBase
            {
                {{actions}}
            }
            """);
        var errors = compilation.GetDiagnostics().Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));

        return SymbolExtractor.ExtractFromCompilation(compilation, new ExtractionOptions
        {
            GeneratorVersion = "0.1.0-test",
            SourceProjectName = "Test",
            Target = "typescript",
        });
    }

    private static string Describe(TypeRef type) => type switch
    {
        PrimitiveRef p => p.Kind.ToString(),
        NamedTypeRef n => n.Target.Value,
        ListTypeRef l => Describe(l.Element) + "[]",
        ArrayTypeRef a => Describe(a.Element) + "[]",
        MapTypeRef m => $"{{{Describe(m.Key)}:{Describe(m.Value)}{(m.ValueNullable ? "?" : "")}}}",
        _ => "?",
    };

    private static string[] Warnings(ExtractionResult result, string code)
        => [.. result.Diagnostics.Where(d => d.Code == code).Select(d => d.Message[..d.Message.IndexOf(", so it is", StringComparison.Ordinal)])];

    [Fact]
    public void A_Dictionary_Of_Values_Is_A_Query_Parameter_And_One_Of_Objects_Is_Left_Out()
    {
        var result = Extract("""
            [HttpGet] public int List(
                [FromQuery] Dictionary<string, string?>? map, [FromQuery(Name = "m")] IDictionary<Color, int[]> byColor,
                [FromQuery, BindRequired] Dictionary<Guid, string> needed,
                [FromQuery] Dictionary<string, Item>? items, [FromQuery] IReadOnlyDictionary<string, string>? frozen) => 1;
            """);
        var parameters = result.Model.Rest.Single().Operations.Single().Parameters;

        Assert.Equal(
            ["map {String:String?} refused=False", "byColor[m] {Test.Color:Int32[]} refused=False", "needed {Guid:String} refused=True"],
            parameters.Select(p => $"{p.Name}{(p.BinderName is { } key ? $"[{key}]" : "")} {Describe(p.Type)} refused={p.IsRefusedWithoutKey}"));
        Assert.Equal(
            [
                "'items' (Dictionary<string, Item>?) is a dictionary whose keys or values are objects, dictionaries or collections of objects, which a flat query can't carry",
                "'frozen' (IReadOnlyDictionary<string, string>?) is an IReadOnlyDictionary, which model binding never creates from a query",
            ],
            Warnings(result, "SW2007"));
    }

    [Fact]
    public void A_Dictionary_Member_Of_A_Query_Object_Is_Sent_Unless_The_Client_Cannot_Write_It()
    {
        var result = Extract("[HttpGet] public int List([FromQuery] Filter filter) => 1;");
        var members = result.Model.Rest.Single().Operations.Single().Parameters.Single().QueryMembers!;

        // A dictionary without a setter is filled in place; one that may not be null and has no
        // initializer is refused by the server without its key, and still sent as Groups= when empty.
        Assert.Equal(
            ["Counts {String:Int32} refused=False", "Groups {Test.Color:String[]} refused=True", "Fixed {String:String} refused=False"],
            members.Select(m => $"{m.Key} {Describe(m.Type)} refused={m.IsRefusedWithoutKey}"));
        Assert.Equal(
            [
                "'filter.Items' is a dictionary whose keys or values are objects, dictionaries or collections of objects, which a flat query can't carry",
                "'filter.Frozen' is an IReadOnlyDictionary, which model binding never creates from a query",
            ],
            Warnings(result, "SW2007"));

        // What the client cannot send is no part of the request type of a type that is only a query object.
        var filter = result.Model.Types.OfType<RecordType>().Single(t => t.Name == "Filter");
        Assert.Equal(["Counts", "Groups", "Fixed"], filter.Fields.Where(f => f.IsReadByServer).Select(f => f.Name));
    }

    /// <summary>
    /// #469: as a member the values would be the class, which the clients have no text for, and the
    /// run ended with an error. As a parameter and as a field of a form they are the collection.
    /// </summary>
    [Fact]
    public void A_Dictionary_Of_A_Collection_Class_Is_Left_Out_As_A_Member_And_Sent_Otherwise()
    {
        var result = Extract("""
            [HttpGet] public int List([FromQuery] Named named, [FromQuery] Dictionary<string, Names> map) => 1;
            [HttpPost] public int Send([FromForm] Named named, [FromForm] Dictionary<string, Names> map) => 1;
            """);
        var operations = result.Model.Rest.Single().Operations;
        var list = operations.Single(o => o.Name == "List");
        Assert.Equal(["Id", "In"], list.Parameters[0].QueryMembers!.Select(m => m.Key));
        Assert.Equal("In.X", Assert.Single(list.Parameters[0].QueryMembers![1].Members!).Key);
        Assert.Equal("{String:String[]}", Describe(list.Parameters[1].Type));

        var fields = operations.Single(o => o.Name == "Send").Form!.Fields;
        Assert.EndsWith(".X", Assert.Single(fields.Single(f => f.Members is not null).Members!).Key, StringComparison.Ordinal);
        Assert.Equal(["{String:String[]}", "{String:String[]}"], fields.Where(f => f.Type is MapTypeRef).Select(f => Describe(f.Type)));

        const string why = "is a dictionary whose values are of a collection class, which the client does not write as numbered pairs";
        Assert.Equal([$"'named.ByKey' {why}", $"'named.In.ByKey' {why}"], Warnings(result, "SW2007"));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2005" && d.Message.Contains(why, StringComparison.Ordinal));
    }

    /// <summary>
    /// #472: model binding reads such a class from one text, and the client's type has the collection,
    /// so the .NET client did not compile. As a parameter and as a field of a form it is a string.
    /// </summary>
    [Fact]
    public void A_Collection_Class_That_Parses_Itself_Is_Left_Out_As_A_Member_And_A_Text_Otherwise()
    {
        var result = Extract("""
            [HttpGet] public int List([FromQuery] Coded coded, [FromQuery] Codes text, [FromQuery] Dictionary<string, Codes> map) => 1;
            [HttpPost] public int Send([FromForm] Coded coded) => 1;
            """);
        var operations = result.Model.Rest.Single().Operations;
        var parameters = operations.Single(o => o.Name == "List").Parameters;
        Assert.Equal(["Id", "Link"], parameters[0].QueryMembers!.Select(m => m.Key));
        Assert.Equal(["String", "{String:String}"], parameters.Skip(1).Select(p => Describe(p.Type)));
        Assert.Equal(
            ((string[])["One", "Two", "All", "Many", "ByKey", "Lists", "Keys"])
                .Select(m => $"'coded.{m}' is or holds a collection class that parses itself from one text, while the client's type has the collection"),
            Warnings(result, "SW2007").Where(w => !w.Contains("Frozen", StringComparison.Ordinal)));
        Assert.Contains(result.Diagnostics, d => d.Code == "SW2007" && d.Message.Contains("'coded.Frozen' is an IReadOnlyDictionary", StringComparison.Ordinal)
            && d.Message.Contains("Declare it as Dictionary<K, V>", StringComparison.Ordinal));

        var fields = operations.Single(o => o.Name == "Send").Form!.Fields.ToDictionary(f => f.Name, f => Describe(f.Type));
        Assert.Equal("String", fields["one"]);
        Assert.Equal("String[]", fields["all"]);
        Assert.Equal("{String:String}", fields["byKey"]);
    }

    /// <summary>To declare the member as a list or a dictionary helps only where the client can write the elements.</summary>
    [Fact]
    public void The_Advice_For_A_Collection_Class_Is_One_That_Works()
    {
        var messages = Extract("[HttpGet] public int List([FromQuery] Advised advised) => 1;").Diagnostics
            .Where(d => d.Code == "SW2007").ToDictionary(d => d.Message.Split('\'')[1], d => d.Message);
        Assert.EndsWith("Declare it as List<T> or T[], which the client sends as a repeated key.", messages["advised.Names"], StringComparison.Ordinal);
        // Model binding fills the one the initializer creates, so "cannot create" is no reason.
        Assert.Contains("'advised.Sized' is a class derived from a collection, which the client does not write", messages["advised.Sized"], StringComparison.Ordinal);
        Assert.EndsWith("Declare it as Dictionary<K, V> or IDictionary<K, V>, which the client sends as numbered pairs.", messages["advised.Tags"], StringComparison.Ordinal);
        Assert.Contains("is a collection of objects or of collections", messages["advised.Order"], StringComparison.Ordinal);
        foreach (var member in (string[])["advised.Order", "advised.Orders"])
            Assert.EndsWith("Bind its values as members of their own, or post JSON.", messages[member], StringComparison.Ordinal);
    }

    [Fact]
    public void A_Framework_Enum_A_Derived_Dictionary_And_A_Binder_Of_Its_Own_Stay_Parameters()
    {
        var result = Extract("""
            [HttpGet] public int List(
                [FromQuery] DayOfWeek day, [FromQuery] List<DayOfWeek>? days, [FromQuery] Dictionary<string, DayOfWeek>? byName,
                [FromQuery] Tags? tags, [FromQuery] SortedDictionary<int, string>? sorted, [FromQuery] object? anything,
                [FromQuery, ModelBinder(typeof(ItemBinder))] Item item, [ModelBinder(typeof(ItemBinder))] Item other) => 1;
            """);
        var parameters = result.Model.Rest.Single().Operations.Single().Parameters;

        // A framework enum is sent as its text, as before #290; `object` is not, since model
        // binding gives the action an empty object whatever is sent. A class derived from a
        // dictionary and a SortedDictionary are dictionaries in the client. A binder of its own:
        // under [FromQuery] the object is sent as before, without a source the client takes a string.
        Assert.Equal(
            ["day", "days", "byName {String:Object}", "tags {String:String}", "sorted {Int32:String}", "item", "other String"],
            parameters.Select(p => p.Type is MapTypeRef or PrimitiveRef { Kind: PrimitiveKind.String } ? $"{p.Name} {Describe(p.Type)}" : p.Name));
        Assert.Equal(["'anything' (object?) has a type without a known text, which a flat query can't carry"], Warnings(result, "SW2007"));
    }

    [Fact]
    public void A_Type_Model_Binding_Does_Not_Read_From_One_Text_Is_Left_Out()
    {
        var result = Extract("""
            [HttpGet] public int List(
                [FromQuery] System.Text.Json.JsonElement json, [FromQuery] dynamic any, [FromQuery] System.Net.Mail.MailAddress? mail,
                [FromQuery] System.Text.StringBuilder? text, [FromQuery] List<System.Net.Mail.MailAddress>? mails, [FromQuery] int kept) => 1;
            """);

        Assert.Equal(["kept"], result.Model.Rest.Single().Operations.Single().Parameters.Select(p => p.Name));
        Assert.Equal(
            ["'any'", "'json'", "'mail'", "'mails'", "'text'"],
            result.Diagnostics.Where(d => d.Code == "SW2007").Select(d => d.Message[..(d.Message.IndexOf('\'', 1) + 1)]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_Dictionary_In_A_Form_Is_A_Field_And_One_Of_Objects_Is_Left_Out()
    {
        var result = Extract("""
            [HttpPost("one")] public int One([FromForm] Dictionary<string, string>? map, [FromForm] List<Item>? things) => 1;
            [HttpPost("two")] public int Two([FromForm] Upload upload) => 1;
            """);
        var forms = result.Model.Rest.Single().Operations.ToDictionary(o => o.Name, o => o.Form!.Fields);

        // A dictionary parameter is never null on the server: without its key model binding fills
        // it with the other fields. So its field takes no null, and an empty one is sent as map=.
        Assert.Equal(["map {String:String} required=False nullable=False"], forms["One"].Select(f => $"{f.Name} {Describe(f.Type)} required={f.IsRequired} nullable={f.IsNullable}"));
        Assert.Equal(["labels {String:String} required=False nullable=True"], forms["Two"].Select(f => $"{f.Name} {Describe(f.Type)} required={f.IsRequired} nullable={f.IsNullable}"));
        Assert.Equal(
            [
                "'things' is a collection of objects or of collections, which a flat form can't carry",
                "'Items' is a dictionary whose keys or values are objects, dictionaries or collections of objects, which a flat form can't carry",
            ],
            Warnings(result, "SW2005"));
    }
}
