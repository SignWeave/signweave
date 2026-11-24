using Xunit;

namespace SignWeave.Config.Tests;

/// <summary>
/// The <c>responses</c> block of signweave.yaml (ADR 0032): what the backend answers app-wide,
/// for backends where SignWeave cannot detect it in the source.
/// </summary>
public sealed class ResponsesConfigTests
{
    [Fact]
    public void Global_Declares_A_Type_By_Its_Full_Name_And_The_Statuses_It_Is_Written_For()
    {
        var config = ConfigLoader.Parse("""
            responses:
              global:
                - type: MyApp.ErrorInfo
                  statuses: [400, 404, 500]
                - type: MyApp.AuthError
                  statuses: [401, 403]
            """);

        var global = config.Responses!.Global!;
        Assert.Equal(["MyApp.ErrorInfo", "MyApp.AuthError"], global.Select(g => g.Type));
        Assert.Equal([400, 404, 500], global[0].Statuses);
        Assert.Empty(config.Diagnostics);
    }

    [Fact]
    public void Without_The_Key_Nothing_Is_Declared_And_An_Empty_List_Declares_None()
    {
        Assert.Null(ConfigLoader.Parse("targets: []").Responses);
        Assert.Null(ConfigLoader.Parse("responses: {}").Responses!.Global);
        Assert.Empty(ConfigLoader.Parse("responses:\n  global: []").Responses!.Global!);
    }

    [Theory]
    [InlineData("- statuses: [400]", "needs a 'type'")]
    [InlineData("- type: MyApp.ErrorInfo", "needs at least one status")]
    [InlineData("- type: MyApp.ErrorInfo\n    statuses: []", "needs at least one status")]
    [InlineData("- type: MyApp.ErrorInfo\n    statuses: [99]", "99 is not an HTTP status")]
    [InlineData("- type: MyApp.ErrorInfo\n    statuses: [600]", "600 is not an HTTP status")]
    [InlineData("- type: MyApp.ErrorInfo\n    statuses: [400, 400]", "status 400 is declared twice")]
    [InlineData("- type: MyApp.ErrorInfo\n    statuses: [400]\n  - type: MyApp.Other\n    statuses: [400]", "status 400 is declared twice")]
    public void An_Entry_That_Declares_Nothing_Usable_Fails_The_Load(string entries, string expected)
    {
        var yaml = "responses:\n  global:\n  " + entries;

        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));

        Assert.Contains("responses.global", error.Message);
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void A_Status_That_Is_No_Error_Status_Has_No_Effect_And_Is_Reported()
    {
        // A global arm is an error arm (ADR 0032): 4xx and 5xx.
        var config = ConfigLoader.Parse("""
            responses:
              global:
                - type: MyApp.ErrorInfo
                  statuses: [202, 400, 302]
            """);

        var warning = Assert.Single(config.Diagnostics);
        Assert.Equal("SW5002", warning.Code);
        Assert.Equal("responses.global[0].statuses", warning.Subject);
        Assert.Contains("202, 302", warning.Message);
        Assert.Contains("400 to 599", warning.Message);
    }

    [Fact]
    public void An_Unknown_Key_Is_Reported_With_Its_Path()
    {
        var config = ConfigLoader.Parse("""
            responses:
              globl: []
              global:
                - type: MyApp.ErrorInfo
                  statuses: [400]
                  statusses: [404]
            """);

        Assert.Contains(config.Diagnostics, d => d.Code == "SW5001" && d.Subject == "responses.globl" && d.Message.Contains("'global'"));
        Assert.Contains(config.Diagnostics, d => d.Code == "SW5001" && d.Subject == "responses.global[0].statusses" && d.Message.Contains("'statuses'"));
    }

    [Fact]
    public void The_App_Wide_Settings_Are_Unset_Until_A_Key_Declares_Them()
    {
        var unset = ConfigLoader.Parse("responses: {}").Responses!;
        Assert.Null(unset.ResolveEmptyErrorBody());
        Assert.Null(unset.ResolveFallbackAuthorization());
        Assert.Null(unset.ResolveControllerAuthorization());
        Assert.Null(unset.ResolveInvalidModelState());

        var set = ConfigLoader.Parse("""
            responses:
              emptyErrorBody: problemDetails
              fallbackAuthorization: authenticated
              controllerAuthorization: policy
              invalidModelState: validation
            """);
        Assert.Equal(EmptyErrorBody.ProblemDetails, set.Responses!.ResolveEmptyErrorBody());
        Assert.Equal(RequiredAuthorization.Authenticated, set.Responses.ResolveFallbackAuthorization());
        Assert.Equal(RequiredAuthorization.Policy, set.Responses.ResolveControllerAuthorization());
        Assert.Equal(InvalidModelStateResponse.Validation, set.Responses.ResolveInvalidModelState());
        Assert.Empty(set.Diagnostics);

        var none = ConfigLoader.Parse("responses:\n  emptyErrorBody: none\n  fallbackAuthorization: None\n  invalidModelState: none").Responses!;
        Assert.Equal(InvalidModelStateResponse.None, none.ResolveInvalidModelState());
        Assert.Equal(InvalidModelStateResponse.All, ConfigLoader.Parse("responses:\n  invalidModelState: all").Responses!.ResolveInvalidModelState());
        Assert.Equal(EmptyErrorBody.None, none.ResolveEmptyErrorBody());
        Assert.Equal(RequiredAuthorization.None, none.ResolveFallbackAuthorization());
    }

    [Theory]
    [InlineData("emptyErrorBody: text", "responses.emptyErrorBody", "problemDetails, none")]
    [InlineData("fallbackAuthorization: true", "responses.fallbackAuthorization", "none, authenticated, policy")]
    [InlineData("controllerAuthorization: admin", "responses.controllerAuthorization", "none, authenticated, policy")]
    [InlineData("invalidModelState: validationProblemDetails", "responses.invalidModelState", "validation, all, none")]
    public void An_Unknown_Value_Fails_The_Load(string line, string key, string expected)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n  " + line));

        Assert.Contains(key, error.Message);
        Assert.Contains(expected, error.Message);
    }
}
