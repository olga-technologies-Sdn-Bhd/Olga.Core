namespace Olga.Core.Contracts;

public sealed record LoginChallenge(string Ticket, string Nonce, string State, string? GoogleAudience = null, bool AppleEnabled = false);
public sealed record LoginProof(string Ticket, string Provider, string? Value = null, string? VerificationToken = null, string? AuthorizationCode = null);
public sealed record LoginResolution(string Status, string? DisplayName, DateTimeOffset ExpiresAt);
public sealed record LoginConfirmation(string Ticket, string? DisplayName = null, bool AcceptedTerms = false);
