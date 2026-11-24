using SignWeave.Config;

namespace SignWeave.Tests.Shared;

/// <summary>Configurations for tests that are not about what a config does.</summary>
internal static class TestConfig
{
    /// <summary>
    /// <paramref name="config"/>, or an empty one, with the automatic 400 of
    /// <c>[ApiController]</c> (ADR 0035) switched off: <c>responses.invalidModelState: none</c>.
    /// For a test whose backend is about something else (what a client sends, which types are
    /// emitted) and whose operations are to keep the result their action declares. A value the
    /// config sets itself stays.
    /// </summary>
    public static SignWeaveConfig WithoutValidationArm(SignWeaveConfig? config = null)
    {
        config ??= new SignWeaveConfig();
        var responses = config.Responses ?? new ResponsesConfig();
        return config with { Responses = responses with { InvalidModelState = responses.InvalidModelState ?? "none" } };
    }
}
