using SignWeave.Tests.Backends;
using Xunit;

namespace SignWeave.Generators.DotNet.Tests.Integration;

/// <summary>
/// #242: what makes a missing value invalid for ASP.NET Core's model binding, whatever the C#
/// default of the parameter or member says, asked of a hosted <see cref="InlineBackends.Required"/>.
/// </summary>
public sealed class RequiredValueBindingTests
{
    [Theory]
    // [BindRequired]: the request has to carry the key. An empty value is a key.
    [InlineData("/api/r/bind", "400")]
    [InlineData("/api/r/bind?page=2", "200 [\"Bind 2\"]")]
    [InlineData("/api/r/bind-text", "400")]
    [InlineData("/api/r/bind-text?q=", "200 [\"BindText \"]")]
    // [Required] on a parameter: a value that was not bound is none, whatever the default and the type.
    [InlineData("/api/r/req-int", "400")]
    [InlineData("/api/r/req-nullable", "400")]
    [InlineData("/api/r/req-nullable?page=2", "200 [\"ReqNullable 2\"]")]
    [InlineData("/api/r/req-text", "400")]
    [InlineData("/api/r/req-text?q=", "400")]
    [InlineData("/api/r/req-text-nullable", "400")]
    // From a header and from an optional route segment alike.
    [InlineData("/api/r/header", "400")]
    [InlineData("/api/r/route", "400")]
    [InlineData("/api/r/route/3", "200 [\"Route 3\"]")]
    // Without either attribute the default is what the action gets, also under another validation attribute.
    [InlineData("/api/r/text", "200 [\"Text x\"]")]
    [InlineData("/api/r/int", "200 [\"Int 1\"]")]
    [InlineData("/api/r/range", "200 [\"Ranged 1\"]")]
    [InlineData("/api/r/range?page=9", "400")]
    public async Task A_Parameter_With_BindRequired_Or_Required_Is_Refused_Without_A_Value_Whatever_Its_Default(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        Assert.Equal(expected, await backend.GetAsync(url));
    }

    [Theory]
    [InlineData("", "200 [\"Filtered 5 t 6 7 8 y n p\"]")]
    // [BindRequired] on a member: refused without the key, whatever the initializer.
    [InlineData("Page", "400")]
    [InlineData("Tag", "400")]
    // [Required] on a member looks at the value the object has then: a value type always has
    // one, and an initializer supplies one.
    [InlineData("Size", "200 [\"Filtered 5 t 10 7 8 y n p\"]")]
    [InlineData("Depth", "200 [\"Filtered 5 t 6 7 2 y n p\"]")]
    [InlineData("Text", "200 [\"Filtered 5 t 6 7 8 x n p\"]")]
    // Without an initializer a nullable member is null, which [Required] refuses.
    [InlineData("Limit", "400")]
    [InlineData("Note", "400")]
    public async Task A_Member_Of_A_Query_Object_Without_Its_Key(string missing, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);
        string[] keys = ["Page=5", "Tag=t", "Size=6", "Limit=7", "Depth=8", "Text=y", "Note=n"];

        Assert.Equal(expected, await backend.GetAsync("/api/r/filter?" + string.Join("&", keys.Where(k => !k.StartsWith(missing + "=", StringComparison.Ordinal)))));
    }

    [Theory]
    // A record is created through its constructor, and the parameter is asked, not the property.
    [InlineData("/api/r/rec?A=5&B=6&C=7&D=8", "200 [\"Recorded 5 6 7 8\"]")]
    [InlineData("/api/r/rec?B=6&C=7&D=8", "400")]
    [InlineData("/api/r/rec?A=5&C=7&D=8", "200 [\"Recorded 5 2 7 8\"]")]
    [InlineData("/api/r/rec?A=5&B=6&D=8", "200 [\"Recorded 5 6 3 8\"]")]
    // [Required] on a constructor parameter with a default: the default is the value.
    [InlineData("/api/r/rec?A=5&B=6&C=7", "200 [\"Recorded 5 6 7 4\"]")]
    // [BindRequired] on the class is on every member, except one that says otherwise.
    [InlineData("/api/r/whole?A=5", "200 [\"Wholly 5 2\"]")]
    [InlineData("/api/r/whole", "400")]
    [InlineData("/api/r/whole?A=5&B=6", "200 [\"Wholly 5 2\"]")]
    public async Task A_Record_And_A_Class_With_BindRequired(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        Assert.Equal(expected, await backend.GetAsync(url));
    }

    [Theory]
    // [BindRequired] on the class is on the properties the binder sets, not on the parameters of
    // a record's constructor.
    [InlineData("/api/r/rec-cls?Extra=7", "200 [\"RecClass 1 2 7\"]")]
    [InlineData("/api/r/rec-cls?A=5&B=6", "400")]
    // It counts for the type that is bound: inherited members included, and from a base class down.
    [InlineData("/api/r/derived-q?B=5", "400")]
    [InlineData("/api/r/derived-q?A=5&B=6", "200 [\"DerivedRequired 5 6\"]")]
    [InlineData("/api/r/base-q", "200 [\"BaseOfDerived 1\"]")]
    [InlineData("/api/r/derived-b?A=5", "400")]
    [InlineData("/api/r/derived-b?B=5", "400")]
    [InlineData("/api/r/derived-b?A=5&B=6", "200 [\"DerivedOfRequired 5 6\"]")]
    // [BindNever]: on a constructor parameter, and on the class unless the member says otherwise.
    [InlineData("/api/r/rec-never?A=5&B=6", "200 [\"RecNever 1 6\"]")]
    [InlineData("/api/r/never?A=5&B=6", "200 [\"NeverBound 1 6\"]")]
    [InlineData("/api/r/never?A=5", "400")]
    // A nested object that gets no key is not created, and asks for nothing.
    [InlineData("/api/r/outer", "200 [\"Nested  1\"]")]
    [InlineData("/api/r/outer?Inner.A=3", "200 [\"Nested 3 1\"]")]
    public async Task BindRequired_And_BindNever_On_A_Class(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        Assert.Equal(expected, await backend.GetAsync(url));
    }

    [Theory]
    // The input formatter does not read model binding attributes: [BindRequired] means nothing
    // in a JSON body. [Required] is validated there as everywhere.
    [InlineData("{\"b\":2}", "200 [\"Posted 1 2\"]")]
    [InlineData("{\"a\":3,\"b\":2}", "200 [\"Posted 3 2\"]")]
    [InlineData("{\"a\":3}", "400")]
    public async Task BindRequired_Means_Nothing_In_A_Json_Body(string json, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        Assert.Equal(expected, await backend.SendAsync("POST", "/api/r/body", json));
    }

    [Theory]
    [InlineData("Count=2;Title=t;Copies=3", "200 [\"Form 2 t 3\"]")]
    [InlineData("Title=t;Copies=3", "400 ")]
    [InlineData("Count=2;Copies=3", "400 ")]
    [InlineData("Count=2;Title=t", "200 [\"Form 2 t 1\"]")]
    public async Task A_Member_Of_A_Form_Is_Required_Alike(string parts, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);
        using var form = new MultipartFormDataContent();
        foreach (var part in parts.Split(';'))
            form.Add(new StringContent(part.Split('=')[1]), part.Split('=')[0]);

        using var response = await backend.Http.PostAsync("/api/r/form", form);

        Assert.Equal(expected, $"{(int)response.StatusCode} {(response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync() : "")}");
    }

    [Theory]
    // Without [ApiController] the action runs, with an invalid model state and the default.
    [InlineData("/plain/r/bind", "200 [\"Bind 1 False\"]")]
    [InlineData("/plain/r/req-nullable", "200 [\"ReqNullable 1 False\"]")]
    [InlineData("/plain/r/filter", "200 [\"Filtered 1 False\"]")]
    [InlineData("/plain/r/filter?Page=3&Tag=t&Limit=1&Note=n", "200 [\"Filtered 3 True\"]")]
    public async Task A_Plain_Controller_Runs_The_Action_With_An_Invalid_Model_State(string url, string expected)
    {
        await using var backend = await InlineBackend.HostAsync(InlineBackends.Required);

        Assert.Equal(expected, await backend.GetAsync(url));
    }
}
