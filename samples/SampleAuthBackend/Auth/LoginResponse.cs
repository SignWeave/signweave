namespace SampleAuthBackend.Auth;

public sealed record LoginResponse(string Token, DateTimeOffset ExpiresAt);
