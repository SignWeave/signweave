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
        Assert.Null(unset.ResolveProblemDetailsOrder());

        var set = ConfigLoader.Parse("""
            responses:
              emptyErrorBody: problemDetails
              fallbackAuthorization: authenticated
              controllerAuthorization: policy
              invalidModelState: validation
              problemDetailsOrder: beforeControllers
            """);
        Assert.Equal(EmptyErrorBody.ProblemDetails, set.Responses!.ResolveEmptyErrorBody());
        Assert.Equal(RequiredAuthorization.Authenticated, set.Responses.ResolveFallbackAuthorization());
        Assert.Equal(RequiredAuthorization.Policy, set.Responses.ResolveControllerAuthorization());
        Assert.Equal(InvalidModelStateResponse.Validation, set.Responses.ResolveInvalidModelState());
        Assert.Equal(ProblemDetailsOrder.BeforeControllers, set.Responses.ResolveProblemDetailsOrder());
        Assert.Equal(ProblemDetailsOrder.AfterControllers, ConfigLoader.Parse("responses:\n  problemDetailsOrder: afterControllers").Responses!.ResolveProblemDetailsOrder());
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
    [InlineData("problemDetailsOrder: before", "responses.problemDetailsOrder", "beforeControllers, afterControllers")]
    [InlineData("problemDetailsOrder: true", "responses.problemDetailsOrder", "beforeControllers, afterControllers")]
    public void An_Unknown_Value_Fails_The_Load(string line, string key, string expected)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n  " + line));

        Assert.Contains(key, error.Message);
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void The_Problem_Discriminator_Names_A_Member_And_Its_Values()
    {
        var config = ConfigLoader.Parse("""
            responses:
              problemDiscriminator:
                property: "$type"
                problem: problem
                validation: [validation, httpValidation]
            """);

        var discriminator = config.Responses!.ProblemDiscriminator!;
        Assert.Equal("$type", discriminator.Property);
        Assert.Equal("problem", discriminator.Problem);
        Assert.Equal(["validation", "httpValidation"], discriminator.Validation);
        Assert.Empty(config.Diagnostics);
        Assert.Null(ConfigLoader.Parse("responses: {}").Responses!.ProblemDiscriminator);
    }

    [Theory]
    [InlineData("problem: problem\n    validation: [validation]", "needs a 'property'")]
    [InlineData("property: \"  \"\n    problem: problem\n    validation: [validation]", "needs a 'property'")]
    [InlineData("property: $type\n    validation: [validation]", "needs a 'problem'")]
    [InlineData("property: $type\n    problem: problem", "needs at least one value in 'validation'")]
    [InlineData("property: $type\n    problem: problem\n    validation: []", "needs at least one value in 'validation'")]
    [InlineData("property: $type\n    problem: problem\n    validation: [validation, \"\"]", "has an empty value")]
    [InlineData("property: $type\n    problem: problem\n    validation: [problem]", "'problem' is the value of 'problem' and of 'validation'")]
    [InlineData("property: $type\n    problem: problem\n    validation: [validation, validation]", "lists 'validation' twice")]
    public void A_Problem_Discriminator_That_Cannot_Tell_The_Problems_Apart_Fails_The_Load(string entry, string expected)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n  problemDiscriminator:\n    " + entry));

        Assert.Contains("responses.problemDiscriminator", error.Message);
        Assert.Contains(expected, error.Message);
    }

    [Theory]
    // Shapes the deserializer refuses without naming the key.
    [InlineData("  problemDiscriminator: $type", "responses.problemDiscriminator is a mapping")]
    [InlineData("  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: v", "responses.problemDiscriminator.validation is a list")]
    [InlineData("  problemDiscriminator:\n    property: $type\n    problem: [p, q]\n    validation: [v]", "responses.problemDiscriminator.problem is a single value")]
    [InlineData("  problemDiscriminator:\n    property: [a]\n    problem: p\n    validation: [v]", "responses.problemDiscriminator.property is a single value")]
    [InlineData("  problemDiscriminator:\n    property: $type\n    problem: p\n    validation: [[v]]", "responses.problemDiscriminator.validation is a list")]
    public void A_Problem_Discriminator_Of_Another_Shape_Fails_The_Load_With_The_Key(string entry, string expected)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n" + entry));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void An_Empty_Problem_Discriminator_Is_Absent()
        => Assert.Null(ConfigLoader.Parse("responses:\n  problemDiscriminator:\n").Responses?.ProblemDiscriminator);

    [Fact]
    public void An_Unknown_Key_Of_The_Problem_Discriminator_Is_Reported_With_Its_Path()
    {
        var config = ConfigLoader.Parse("responses:\n  problemDiscriminator:\n    property: $type\n    problem: problem\n    validation: [validation]\n    member: kind");

        var warning = Assert.Single(config.Diagnostics);
        Assert.Equal("SW5001", warning.Code);
        Assert.Equal("responses.problemDiscriminator.member", warning.Subject);
    }

    [Theory]
    [InlineData("", GlobalResponseScope.All)]
    [InlineData("\n      scope: all", GlobalResponseScope.All)]
    [InlineData("\n      scope: answered", GlobalResponseScope.Answered)]
    [InlineData("\n      scope: Answered", GlobalResponseScope.Answered)]
    [InlineData("\n      scope:", GlobalResponseScope.All)]
    public void The_Scope_Of_A_Global_Entry_Is_All_Unless_It_Says_Answered(string scope, GlobalResponseScope expected)
    {
        var config = ConfigLoader.Parse("responses:\n  global:\n    - type: MyApp.ErrorInfo\n      statuses: [400]" + scope);

        Assert.Equal(expected, config.Responses!.Global![0].ResolveScope(0));
        Assert.Empty(config.Diagnostics);
    }

    [Theory]
    [InlineData("scope: some", "Unrecognised responses.global[1].scope 'some'. Expected one of: all, answered.")]
    [InlineData("scope: 1", "Unrecognised responses.global[1].scope '1'")]
    [InlineData("scope: [answered]", "responses.global[1].scope is a single value: all or answered.")]
    [InlineData("scope:\n        answered: true", "responses.global[1].scope is a single value: all or answered.")]
    public void A_Scope_That_Is_No_Value_Of_The_Key_Fails_The_Load_With_The_Key(string scope, string expected)
    {
        var yaml = "responses:\n  global:\n    - type: MyApp.ErrorInfo\n      statuses: [500]\n    - type: MyApp.Problem\n      statuses: [400]\n      " + scope;

        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse(yaml));

        Assert.Contains(expected, error.Message);
    }

    [Theory]
    // Enum.TryParse would take a signed number or a list of names; only a name is a value.
    [InlineData("scope: \"-1\"", "Unrecognised responses.global[1].scope '-1'")]
    [InlineData("scope: \"+1\"", "Unrecognised responses.global[1].scope '+1'")]
    [InlineData("scope: \"all,answered\"", "Unrecognised responses.global[1].scope 'all,answered'")]
    [InlineData("scope: \"answered, all\"", "Unrecognised responses.global[1].scope 'answered, all'")]
    public void A_Scope_That_Is_A_Number_Or_A_List_Of_Names_Fails_The_Load(string scope, string expected)
        => A_Scope_That_Is_No_Value_Of_The_Key_Fails_The_Load_With_The_Key(scope, expected);

    [Theory]
    [InlineData("emptyErrorBody", "-1")]
    [InlineData("emptyErrorBody", "+1")]
    [InlineData("emptyErrorBody", "1")]
    [InlineData("emptyErrorBody", "none, problemDetails")]
    [InlineData("invalidModelState", "-2")]
    [InlineData("invalidModelState", "all,none")]
    [InlineData("fallbackAuthorization", "+0")]
    [InlineData("controllerAuthorization", "policy, authenticated")]
    [InlineData("problemDetailsOrder", "-1")]
    [InlineData("problemDetailsOrder", "+1")]
    [InlineData("problemDetailsOrder", "0")]
    [InlineData("problemDetailsOrder", "1")]
    [InlineData("problemDetailsOrder", "beforeControllers, afterControllers")]
    public void A_Responses_Value_That_Is_A_Number_Or_A_List_Of_Names_Fails_The_Load(string key, string value)
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse($"responses:\n  {key}: \"{value}\"\n"));

        Assert.Contains($"Unrecognised responses.{key} '{value}'", error.Message);
    }

    [Theory]
    [InlineData("emptyErrorBody: ProblemDetails")]
    [InlineData("emptyErrorBody: \" none \"")]
    [InlineData("invalidModelState: ALL")]
    [InlineData("problemDetailsOrder: BeforeControllers")]
    [InlineData("problemDetailsOrder: aftercontrollers")]
    public void A_Responses_Value_Is_Its_Name_Whatever_Its_Case(string entry)
        => Assert.NotNull(ConfigLoader.Parse("responses:\n  " + entry + "\n").Responses);

    [Fact]
    public void A_List_As_Problem_Details_Order_Fails_The_Load()
        => Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n  problemDetailsOrder: [beforeControllers]\n"));

    [Fact]
    public void The_Exact_Message_Of_A_Wrong_Problem_Details_Order_Names_The_Values()
    {
        var error = Assert.Throws<ConfigException>(() => ConfigLoader.Parse("responses:\n  problemDetailsOrder: first\n"));

        Assert.Contains("Unrecognised responses.problemDetailsOrder 'first'. Expected one of: beforeControllers, afterControllers.", error.Message);
    }

    [Fact]
    public void A_Misspelt_Problem_Details_Order_Key_Is_Reported_As_Unknown()
    {
        var config = ConfigLoader.Parse("responses:\n  problemDetailOrder: beforeControllers\n");

        Assert.Contains(config.Diagnostics, d => d.Code == "SW5001" && d.Subject == "responses.problemDetailOrder");
    }
}
